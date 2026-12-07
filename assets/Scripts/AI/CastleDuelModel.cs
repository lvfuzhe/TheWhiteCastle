using System;
using System.Numerics;
using System.Threading;

namespace WhiteCastle
{
    [Serializable]
    internal sealed class CastleDuelModel
    {
        public int version=0, inputs=0, hidden=0, outputs=0;
        public float[] firstWeights=Array.Empty<float>(), firstBias=Array.Empty<float>();
        public float[] lastWeights=Array.Empty<float>(), lastBias=Array.Empty<float>();
        CastleDuelModel expanded;

        internal void Validate(int expectedOutputs)
        {
            bool legacy = version == 1 && outputs == expectedOutputs;
            bool winModel = version == 2 && expectedOutputs == 1 && outputs == 2;
            if ((!legacy && !winModel) || inputs != CastleDuelFeatures.Count && inputs != CastleDuelFeatures.LegacyCount ||
                hidden < 1 || hidden > 256 || !Valid(firstWeights,inputs*hidden) || !Valid(firstBias,hidden) ||
                !Valid(lastWeights,hidden*outputs) || !Valid(lastBias,outputs))
                throw new InvalidOperationException("Invalid White Castle model weights.");
        }

        static bool Valid(float[] values,int count) => values != null && values.Length == count &&
            Array.TrueForAll(values,value => !float.IsNaN(value) && !float.IsInfinity(value));

        internal CastleDuelModel WithCurrentFeatures()
        {
            if (inputs == CastleDuelFeatures.Count) return this;
            var cached = Volatile.Read(ref expanded);
            if (cached != null) return cached;

            // A legacy score weight applied to the sum. Copy it to both score inputs.
            var model = (CastleDuelModel)MemberwiseClone();
            model.inputs = CastleDuelFeatures.Count;
            model.firstWeights = new float[model.inputs*hidden];
            for (int unit = 0; unit < hidden; unit++)
            {
                int source = unit*inputs, target = unit*model.inputs;
                Array.Copy(firstWeights,source,model.firstWeights,target,inputs);
                for (int offset = 0; offset < 2; offset++)
                    model.firstWeights[target+CastleDuelFeatures.LegacyCount+offset] =
                        firstWeights[source+CastleDuelFeatures.ScoreIndex(offset)];
            }
            return Interlocked.CompareExchange(ref expanded,model,null) ?? model;
        }

        internal void Predict(float[] features,float[] activations,float[] result)
        {
            for (int i=0; i<hidden; i++)
                activations[i]=Math.Max(0, Dot(firstWeights,i*inputs,features,inputs)+firstBias[i]);
            for (int i=0; i<outputs; i++)
                result[i]=Dot(lastWeights,i*hidden,activations,hidden)+lastBias[i];
        }

        static float Dot(float[] weights,int start,float[] values,int count)
        {
            int i=0;
            float sum=0;
            if (Vector.IsHardwareAccelerated)
            {
                var partial=Vector<float>.Zero;
                int width=Vector<float>.Count;
                for (; i<=count-width; i+=width)
                    partial+=new Vector<float>(weights,start+i)*new Vector<float>(values,i);
                sum=Vector.Dot(partial,Vector<float>.One);
            }
            for (; i<count; i++) sum+=weights[start+i]*values[i];
            return sum;
        }
    }

    internal sealed class CastleDuelPolicy
    {
        readonly float[] features = new float[CastleDuelFeatures.Count], activations = new float[256];
        readonly float[] logits = new float[CastleMove.PlacementActionCount];
        readonly Score score = new Score();

        internal void Predict(CastleSimulation simulation, CastleDuelModel model, bool includeHidden)
        {
            simulation.WriteDuelFeatures(simulation.PlayerToMove, features, score, includeHidden);
            model.Predict(features, activations, logits);
        }

        internal double this[int index] => logits[index];
    }

    internal sealed class CastleDuelValue
    {
        readonly CastleDuelModel model;
        readonly float[] features=new float[CastleDuelFeatures.Count], activations=new float[256], estimate=new float[2];
        readonly double[] utilities=new double[2];
        readonly Score score=new Score();

        internal CastleDuelValue(CastleDuelModel model) => this.model=model;
        internal bool SupportsLaterHands => model?.version == 2;

        internal double Evaluate(Rules rules,CastleHeuristics heuristics,int seat)
        {
            if (model==null)
            {
                heuristics.Evaluate(utilities);
                return utilities[seat];
            }
            int active=rules.State.active;
            CastleDuelFeatures.Write(rules,active,features,score);
            model.Predict(features,activations,estimate);
            double value = SupportsLaterHands ? Math.Tanh(estimate[0]*.5) : Math.Max(-1,Math.Min(1,estimate[0]));
            return value*(active==seat ? 1 : -1);
        }
    }

    internal static class CastleDuelFeatures
    {
        internal const int LegacyCount = 201;
        internal const int Count = LegacyCount+2;
        const int PlayerFeatureCount = 32;

        internal static int ScoreIndex(int offset) => LegacyCount-1-(1-offset)*PlayerFeatureCount;

        internal static void Write(Rules rules,int seat,float[] features,Score score,bool includeHidden=true)
        {
            var state=rules.State;
            int index=0;
            features[index++]=(state.round-1)*.5f;
            features[index++]=state.turn/6f;
            features[index++]=state.active==seat ? 1 : -1;
            features[index++]=state.daimyo/9f;
            features[index++]=Math.Sign(state.players[seat].influenceStamp-state.players[1-seat].influenceStamp);
            for (int color=0; color<3; color++)
            {
                int end=index+3;
                foreach (var die in state.bridge)
                    if (die.color==color) features[index++]=die.value/6f;
                while (index<end) features[index++]=0;
            }
            for (int color=0; color<3; color++) features[index++]=state.SingleBridgeDieOnRight(color) ? 1 : 0;
            for (int i=0; i<18; i++) features[index++]=includeHidden && i<state.upcomingDice.Count ? state.upcomingDice[i]/6f : 0;
            foreach (int card in state.rooms) features[index++]=Card(card);
            foreach (int color in state.roomColors) features[index++]=color/3f;
            foreach (int bonus in state.well) features[index++]=bonus/7f;
            foreach (int garden in state.gardens) features[index++]=garden/10f;
            foreach (int yard in state.yards) features[index++]=yard/15f;
            foreach (int owner in state.favorOwners) features[index++]=owner<0 ? 0 : owner==seat ? 1 : -1;
            for (int i=0; i<15; i++) features[index++]=includeHidden && i<state.stewardDeck.Count ? Card(state.stewardDeck[i]) : 0;
            for (int i=0; i<12; i++) features[index++]=includeHidden && i<state.diplomatDeck.Count ? Card(state.diplomatDeck[i]) : 0;
            for (int i=0; i<14; i++)
            {
                int spaceIndex=i<8 || seat==0 ? i : i<11 ? i+3 : i-3;
                var space=state.spaces[spaceIndex];
                features[index++]=space.value/6f;
                features[index++]=space.dice.Count/6f;
                features[index++]=space.dice.Count==0 ? 0 : space.dice[space.dice.Count-1].value/6f;
            }
            for (int offset=0; offset<2; offset++)
            {
                int playerIndex=seat ^ offset;
                var player=state.players[playerIndex];
                for (int resource=0; resource<=(int)Resource.Point; resource++)
                    features[index++]=player.resources[resource]/(resource==5 ? 35f : resource>=3 ? 20f : 7f);
                features[index++]=player.Get(Resource.Influence)/(float)Rules.LastInfluenceSpace;
                foreach (int room in player.courtiers) features[index++]=(room+1)/7f;
                foreach (int garden in player.gardeners) features[index++]=(garden+1)/6f;
                foreach (int yard in player.warriors) features[index++]=(yard+1)/4f;
                features[index++]=Card(player.actionCard);
                features[index++]=player.startingResource/9f;
                Array.Clear(features,index,7);
                foreach (var effect in player.lantern)
                    if (effect.kind=="gain" && effect.arg>=0 && effect.arg<7) features[index+effect.arg]+=effect.amount/6f;
                index+=7;
                rules.ScorePlayer(playerIndex,score);
                features[index++]=(score.total-score.influence)/50f;
                features[LegacyCount+offset]=score.influence/50f;
            }
        }

        static float Card(int card) => card>=200 ? .5f+(card-200)/30f : card>=100 ? (card-100)/35f : card/16f;
    }
}
