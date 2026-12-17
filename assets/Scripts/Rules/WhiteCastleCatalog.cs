using System;
using System.Collections.Generic;
using System.Linq;

namespace WhiteCastle
{
    // IDs and artwork follow the archived BGA base-game CSS (260825-0951).
    public static class Catalog
    {
        public const string TimeTrackName = "时间流逝轨";
        public const string CrossCheckpoint = "跨过检查点";
        public static Effect Gain(Resource r, int n = 1) { return new Effect("gain", n, (int)r); }
        public static Effect Do(string kind) { return new Effect(kind); }
        public static Effect All(params Effect[] effects) { return new Effect("all", 1, 0, effects); }
        public static Effect Pay(Resource r, int n, Effect benefit)
        { return new Effect("pay", n, (int)r, benefit); }
        public static string ResourceName(Resource r)
        { return new[] { "粮食", "铁", "珍珠", "钱币", "大名印", "家族分", TimeTrackName, "任意资源" }[(int)r]; }
        public static readonly string[] Colors = { "red", "black", "white" };
        public static readonly string[] ColorNames = { "红", "黑", "白" };
        public static readonly string[] PlayerColors = { "blue", "red", "green", "yellow" };
        public static readonly Dictionary<int, Card> Cards = MakeCards();

        static Dictionary<int, Card> MakeCards()
        {
            var result = new Dictionary<int, Card>();
            Action<int, string, int, Effect, Effect[]> add = (id, family, dark, back, rows) =>
                result.Add(id, new Card { id = id, family = family, darkRow = dark, back = back, rows = rows });
            var C = Do("courtier"); var G = Do("gardener"); var W = Do("warrior");
            var L = Do("lantern"); var D = Do("domain"); var Well = Do("well");
            var PS = Pay(Resource.Seal, 1, C); var PG = Pay(Resource.Seal, 1, G); var PW = Pay(Resource.Seal, 1, W);
            var rows = new[] {
                new[] { PS, All(Gain(Resource.Seal), Gain(Resource.Point)), All(Gain(Resource.Food), L) },
                new[] { PS, Gain(Resource.Influence), Gain(Resource.Iron,2) },
                new[] { PS, L, Gain(Resource.Point,2) },
                new[] { PW, All(Gain(Resource.Coin),Well), L },
                new[] { PW, All(Gain(Resource.Food),Gain(Resource.Pearl)), All(Gain(Resource.Iron),L) },
                new[] { All(Gain(Resource.Iron),L), PG, Gain(Resource.Any,2) },
                new[] { Gain(Resource.Influence), PG, Gain(Resource.Food,2) },
                new[] { All(Gain(Resource.Coin),Well), PG, Gain(Resource.Influence) },
                new[] { All(Gain(Resource.Coin),Well), PS, Gain(Resource.Food,2) },
                new[] { All(Gain(Resource.Seal),Gain(Resource.Any)), PS, All(Gain(Resource.Iron),Gain(Resource.Food)) },
                new[] { Gain(Resource.Any,2), All(Gain(Resource.Pearl),L), PW },
                new[] { Gain(Resource.Pearl,2), All(Gain(Resource.Seal),Gain(Resource.Point)), PG },
                new[] { Gain(Resource.Iron,2), L, PG },
                new[] { Gain(Resource.Point,2), All(Gain(Resource.Seal),Gain(Resource.Any)), PW },
                new[] { Gain(Resource.Influence), Gain(Resource.Pearl,2), PW }
            };
            for (int i=0;i<rows.Length;i++) add(101+i,"steward",i<5?0:i<10?1:2,Gain(Resource.Coin),rows[i]);
            var diplomats = new[] {
                new[] { C, Gain(Resource.Any,3) }, new[] { C, Gain(Resource.Influence,2) },
                new[] { C, All(Gain(Resource.Point,2),Well) }, new[] { C, All(Gain(Resource.Seal),L) },
                new[] { W, Gain(Resource.Any,3) }, new[] { W, Gain(Resource.Influence,2) },
                new[] { Gain(Resource.Influence,2),G }, new[] { All(Gain(Resource.Point,2),Well),G },
                new[] { All(Gain(Resource.Point,2),Well),W }, new[] { All(Gain(Resource.Coin,2),L),W },
                new[] { All(Gain(Resource.Influence),L),G }, new[] { Gain(Resource.Any,3),G }
            };
            for (int i=0;i<diplomats.Length;i++) add(201+i,"diplomat",i<6?0:1,Gain(Resource.Point),diplomats[i]);
            for(int i=0;i<3;i++) add(301+i,"starting-action",-1,Gain(Resource.Influence),new[] { i==0?C:i==1?W:G });
            // Resource-card fronts also show a bonus lantern card on #1, #4 and #7.
            return result;
        }

        public static readonly int[] GardenCost = { 5,4,4,4,3,1,1,2,2,3 };
        public static readonly int[] GardenPoints = { 9,7,7,7,5,1,1,3,3,5 };
        public static Effect Garden(int id)
        {
            return new[] {
                Pay(Resource.Coin,4,Do("tile-any")), Pay(Resource.Coin,3,Do("gardener")),
                Pay(Resource.Coin,3,Do("courtier")), Pay(Resource.Coin,3,Do("warrior")),
                Pay(Resource.Coin,4,Do("domain")), Gain(Resource.Any,2),
                Gain(Resource.Coin,3), Gain(Resource.Seal,2), Do("tile-light"), Do("well")
            }[id-1].Copy();
        }
        internal const int FiveCoinYard = 13;
        public static Effect Yard(int tile)
        {
            bool back = tile >= 8; int id = tile%8;
            return (back ? new[] { Gain(Resource.Pearl,3),Gain(Resource.Influence,2),Gain(Resource.Food,3),Do("well"),
                Gain(Resource.Seal,2),Gain(Resource.Coin,5),Do("tile-light"),Gain(Resource.Point,2) } :
                new[] { Do("courtier"),Do("warrior"),Do("gardener"),Do("tile-red"),Do("tile-white"),
                    Do("tile-black"),Do("tile-any"),Do("domain") })[id].Copy();
        }
        public static Effect[] Favors(int id)
        {
            return new[] {
                new[]{Do("lantern"),Gain(Resource.Iron,2),Gain(Resource.Seal,2)},
                new[]{Do("lantern"),Gain(Resource.Food,2),Gain(Resource.Point,2)},
                new[]{Do("well"),Gain(Resource.Food,2),Gain(Resource.Influence,2)},
                new[]{Do("well"),Gain(Resource.Point,2),Gain(Resource.Seal,2)},
                new[]{Do("tile-light"),Gain(Resource.Pearl,2),Gain(Resource.Point,2)},
                new[]{Do("tile-light"),Gain(Resource.Influence,2),Gain(Resource.Seal,2)},
                new[]{Do("lantern"),Gain(Resource.Influence,2),Gain(Resource.Coin,3)},
                new[]{Do("tile-light"),Gain(Resource.Iron,2),Gain(Resource.Coin,3)},
                new[]{Do("well"),Gain(Resource.Pearl,2),Gain(Resource.Coin,3)}
            }[id-1].Select(x=>x.Copy()).ToArray();
        }
        public static Effect Starting(int id)
        {
            return new[] {
                All(Gain(Resource.Food,2),Gain(Resource.Iron),Gain(Resource.Coin,2),Gain(Resource.Seal)),
                All(Gain(Resource.Any,2),Gain(Resource.Coin,4),Gain(Resource.Seal,2)),
                All(Gain(Resource.Iron,2),Gain(Resource.Pearl),Gain(Resource.Coin,5),Gain(Resource.Seal)),
                All(Gain(Resource.Pearl,2),Gain(Resource.Iron),Gain(Resource.Coin,4)),
                All(Gain(Resource.Any,3),Gain(Resource.Coin,4),Gain(Resource.Seal)),
                All(Gain(Resource.Food),Gain(Resource.Iron,2),Gain(Resource.Pearl),Gain(Resource.Coin,3),Gain(Resource.Seal)),
                All(Gain(Resource.Any),Gain(Resource.Coin,2),Gain(Resource.Seal,2)),
                All(Gain(Resource.Food,2),Gain(Resource.Iron,2),Gain(Resource.Pearl),Gain(Resource.Coin,4),Gain(Resource.Seal)),
                All(Gain(Resource.Food,4),Gain(Resource.Iron,2),Gain(Resource.Coin,3),Gain(Resource.Seal,2))
            }[id-1].Copy();
        }
        internal static List<Effect> StartingLantern(int id)
        {
            var effects = new List<Effect> { Gain(id <= 3 ? Resource.Pearl : id <= 6 ? Resource.Iron : Resource.Food) };
            if (id == 1) effects.Add(Gain(Resource.Coin));
            if (id == 4) effects.Add(Gain(Resource.Seal));
            if (id == 7) effects.Add(Gain(Resource.Point));
            return effects;
        }
        public static string Describe(Effect e)
        {
            switch(e.kind)
            {
                case "gain": return ResourceName((Resource)e.arg)+" +"+e.amount;
                case "card-row": return Describe(e.children[0]);
                case "card-actions": return "选择卡牌行动";
                case "all": return string.Join("，",e.children.Select(Describe).ToArray());
                case "pay": return "支付 "+e.amount+ResourceName((Resource)e.arg)+" → "+Describe(e.children[0]);
                case "courtier": return "家臣行动"; case "audience": return "请求觐见";
                case "climb": return "晋升家臣"; case "gardener": return "园丁行动"; case "warrior": return "武士行动";
                case "lantern": return "灯笼收益"; case "well": return "水井收益";
                case "domain": case "tile-color": return "个人领地行动";
                case "tile-any": return "城堡任意骰子板块";
                case "tile-light": return "城堡任意白底行动";
                case "tile-red": return "红色骰子板块"; case "tile-black": return "黑色骰子板块";
                case "tile-white": return "白色骰子板块"; case "favor": return "选择大名恩惠";
                case "light": return "选择新卡的白底行动"; case "influence": return "沿"+TimeTrackName+"前进";
                case "garden-repeat": return "再次结算花园 "+(e.arg+1);
                default: return "选择收益顺序";
            }
        }
        public static string GardenAsset(int id) { return "Bga/cards/base/garden/"+id.ToString("00")+"-front"; }
        public static string DaimyoAsset(int id) { return "Bga/cards/base/daimyo/"+id.ToString("00")+"-front"; }
        public static string YardAsset(int id) { return "Bga/components/base/yard-tiles/"+(id%8+1).ToString("00")+(id>=8?"-back":"-front"); }
    }
}
