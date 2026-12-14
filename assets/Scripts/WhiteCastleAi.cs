using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;

namespace WhiteCastle
{
    public sealed partial class WhiteCastleApp
    {
        readonly SeatControl[] seatControls = new SeatControl[4];
        readonly Dictionary<string,CastleSearch> aiSearches = new Dictionary<string,CastleSearch>();
        Task<List<CastleMove>> aiTask;
        List<CastleMove> aiPlan;
        int aiPlanIndex;
        CancellationTokenSource aiCancellation;
        Rules aiGame;
        int aiFrame, aiSeat;
        Phase aiPhase;
        bool aiPaused;
        int? aiSmokeIterations;

        void AddSeatControls(int seat,float center)
        {
            var labels = new[] { "玩家", "强", "弱" };
            var buttons = new Button[labels.Length];
            for (int i = 0; i < buttons.Length; i++)
            {
                SeatControl control = (SeatControl)i;
                buttons[i] = Button(home,labels[i],new Vector2(center+(i-1)*74,-60),new Vector2(68,34),
                    () =>
                    {
                        seatControls[seat]=control;
                        for(int index=0;index<buttons.Length;index++) MarkSeatControl(buttons[index],index==(int)control);
                    });
                MarkSeatControl(buttons[i],control==seatControls[seat]);
            }
        }

        void MarkSeatControl(Button button,bool selected) =>
            button.targetGraphic.color=selected?new Color(.45f,.31f,.14f):panel;

        void CancelAi()
        {
            aiCancellation?.Cancel();
            aiPlan=null;
        }

        void UpdateAi()
        {
            bool canMove = !aiPaused && Game != null && Recording != null && table.gameObject.activeSelf &&
                !IsReplay && overlay.childCount == 0 && Game.State.phase != Phase.Finished &&
                Game.Current.control != SeatControl.Human;
            bool samePosition = canMove && ReferenceEquals(aiGame,Game) &&
                aiFrame == Recording.frames.Count && aiSeat == Game.State.active && aiPhase == Game.State.phase;
            if (!samePosition) CancelAi();
            if (aiTask != null)
            {
                if (!aiTask.IsCompleted) return;
                var completed = aiTask;
                bool play = samePosition && !aiCancellation.IsCancellationRequested;
                aiTask=null; aiCancellation.Dispose(); aiCancellation=null;
                if (completed.IsFaulted) Debug.LogWarning("AI 搜索失败："+completed.Exception.GetBaseException().Message);
                if (play)
                {
                    aiPlan = completed.Status == TaskStatus.RanToCompletion ? completed.Result : null;
                    aiPlanIndex = 0;
                    if (aiPlan == null || aiPlan.Count == 0)
                        aiPlan = new List<CastleMove>();
                }
            }
            if (!canMove || motion.IsBusy) return;
            if (aiPlan != null)
            {
                var choices = Game.Choices();
                bool hasMove = aiPlanIndex < aiPlan.Count;
                string id = hasMove ? aiPlan[aiPlanIndex++].Id :
                    (choices.FirstOrDefault(choice => !choice.id.StartsWith("trade:")) ?? choices.FirstOrDefault())?.id;
                if (aiPlanIndex >= aiPlan.Count) aiPlan = null;
                if (id != null && choices.Any(choice => choice.id == id))
                {
                    CommitChoice(id,true);
                    if (Recording.frames.Count == aiFrame + 1)
                    {
                        aiFrame++;
                        aiPhase=Game.State.phase;
                    }
                    else aiPlan = null;
                    return;
                }
                aiPlan = null;
            }
            var state = Game.State;
            string key = AiPreset.Key(Game.Current.control,state.players.Length);
            string engineKey = key + "-" + state.players.Length;
            if (!aiSearches.TryGetValue(engineKey,out var search))
            {
                var preset=JsonUtility.FromJson<AiPreset>(Resources.Load<TextAsset>("AI/"+key).text);
                preset.Validate(key);
                if (preset.duelSearchMilliseconds>0)
                {
                    preset.LoadDuelModels(ReadDuelModel("policy"),ReadDuelModel("value"));
                    if (preset.duelHand13Policy) preset.LoadHand13Policy(ReadDuelModel("hand13-policy"));
                }
                else if (preset.publicDuelPolicy)
                    preset.LoadDuelPolicy(ReadDuelModel("policy"));
                search=CastleSearch.ForGame(preset,state.players.Length);
                aiSearches.Add(engineKey,search);
            }
            search.Capture(state);
            aiGame=Game; aiFrame=Recording.frames.Count; aiSeat=state.active; aiPhase=state.phase;
            int seed=unchecked(Recording.openingSeed ^ (aiFrame*1640531527 + aiSeat*7919));
            aiCancellation=new CancellationTokenSource();
            var token=aiCancellation.Token;
            var iterations=aiSmokeIterations;
            aiTask=Task.Run(() =>
            {
                var plan = new List<CastleMove>();
                search.PlanTurn(seed,plan,token,iterations:iterations);
                return plan;
            },token);
        }

        static CastleDuelModel ReadDuelModel(string kind) =>
            JsonUtility.FromJson<CastleDuelModel>(Resources.Load<TextAsset>("AI/duel-"+kind).text);

        IEnumerator SmokeAiSeats()
        {
            playerCount=3;
            ShowHome();
            var switches=home.GetComponentsInChildren<Button>()
                .Where(button => button.name=="Button_强" || button.name=="Button_弱").ToArray();
            if (switches.Length != 6) throw new Exception("AI seat switches missing.");
            switches[0].onClick.Invoke();
            switches[3].onClick.Invoke();
            int seed=1;
            while (Rules.NewGame(3,seed).State.order[0] != 2) seed++;
            StartGame(3,seed);
            var game=Game;
            if (game.State.players[0].control != SeatControl.Strong ||
                game.State.players[1].control != SeatControl.Weak ||
                game.State.players[2].control != SeatControl.Human)
                throw new Exception("AI controls did not reach the saved state.");
            Choose(game.Choices()[0].id);
            if (Recording.frames.Count != 1) throw new Exception("Human input moved an AI seat.");
            yield return null;
            ShowSettings();
            int before=Recording.frames.Count;
            yield return new WaitForSecondsRealtime(.5f);
            if (Recording.frames.Count != before) throw new Exception("AI played through settings.");
            CloseOverlay();
            float timeout=Time.realtimeSinceStartup+40;
            while (game.Current.control != SeatControl.Human && Time.realtimeSinceStartup < timeout) yield return null;
            if (game.Current.control != SeatControl.Human || Recording.frames.Count < 3)
                throw new Exception("AI failed to hand over to a human.");
            SaveProgress();
            var saved=History.Autosave();
            if (saved.frames[0].state.players[1].control != SeatControl.Weak)
                throw new Exception("AI control did not survive save/load.");

            seatControls[0]=SeatControl.Weak;
            seatControls[1]=SeatControl.Human;
            aiSmokeIterations=128;
            seed=1;
            while (Rules.NewGame(2,seed).State.order[0] != 0) seed++;
            StartGame(2,seed);
            timeout=Time.realtimeSinceStartup+40;
            while (Game.State.turn == 0 && Time.realtimeSinceStartup < timeout)
            {
                if (Game.State.phase == Phase.Draft && Game.Current.control == SeatControl.Human && !motion.IsBusy)
                    Choose(Game.Choices().First(choice => !choice.id.StartsWith("trade:")).id);
                yield return null;
            }
            if (Game.State.phase != Phase.Playing || Game.State.turn != 1 || Game.Current.control != SeatControl.Human)
                throw new Exception("The two-player weak AI did not finish its first placement.");
            Debug.Log("WHITE_CASTLE_AI_SEATS_OK");
            Application.Quit(0);
        }
    }
}
