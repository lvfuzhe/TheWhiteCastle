using WhiteCastle;
using WhiteCastle.Web;
using System.Text.Json;

int assertions=0;
void Check(bool value,string label) { assertions++;if(!value) throw new Exception(label); }
void Drain(Rules r)
{
    for(int i=0;r.State.tasks.Count>0 && i<200;i++)
    {
        var choices=r.Choices();var choice=choices.FirstOrDefault(x=>x.id=="skip" || x.id=="stop")??choices.First(x=>!x.id.StartsWith("trade"));
        r.Apply(choice.id);
    }
    Check(r.State.tasks.Count==0,"effect queue settles");
}
Rules Ready(int count=2,int seed=42)
{
    var r=Rules.NewGame(count,seed);
    for(int i=0;r.State.phase==Phase.Draft && i<200;i++)
    {
        if(r.State.tasks.Count>0) Drain(r);
        else r.Apply(r.Choices().First(x=>x.id=="confirm" || x.id.StartsWith("draft:")).id);
    }
    Check(r.State.phase==Phase.Playing,"draft finishes");return r;
}
{
    var rules=Ready(4,911);rules.Current.resources[(int)Resource.Seal]=5;
    var states=new List<State>{rules.State.Copy()};
    Check(UndoPolicy.StepTarget(states)==-1 && UndoPolicy.TurnTarget(states)==-1,"initial frame cannot be undone");
    foreach(string id in new[]{"trade:3","trade:3"}) {rules.Apply(id);states.Add(rules.State.Copy());}
    Check(UndoPolicy.StepTarget(states)==1 && UndoPolicy.TurnTarget(states)==0,"personal undo takes one safe step; settings undo takes all current-turn steps");
    rules.Apply(rules.Choices().First(c=>c.id.StartsWith("place:") && c.target==5).id);states.Add(rules.State.Copy());
    while(rules.State.tasks.Count>0) {rules.Apply(rules.Choices().First(c=>c.id=="skip" || c.id=="stop").id);states.Add(rules.State.Copy());}
    int oldTurnEnd=states.Count-1;rules.Apply("confirm");states.Add(rules.State.Copy());
    Check(UndoPolicy.StepTarget(states)==-1,"personal undo cannot cross an explicit turn confirmation");
    Check(UndoPolicy.TurnTarget(states)==0,"settings at fresh handoff removes all prior-turn actions and confirmation");
    rules.Current.resources[(int)Resource.Seal]=2;rules.Apply("trade:3");states.Add(rules.State.Copy());
    Check(UndoPolicy.StepTarget(states)==oldTurnEnd+1 && UndoPolicy.TurnTarget(states)==oldTurnEnd+1,"new player can undo only their own current steps");
    var json=JsonSerializer.Serialize(states,new JsonSerializerOptions{IncludeFields=true});
    var loaded=JsonSerializer.Deserialize<List<State>>(json,new JsonSerializerOptions{IncludeFields=true});
    Check(UndoPolicy.StepTarget(loaded)==UndoPolicy.StepTarget(states) && UndoPolicy.TurnTarget(loaded)==UndoPolicy.TurnTarget(states),"undo boundaries survive JSON history reload");
}
foreach(bool emptyDeck in new[]{false,true})
{
    var rules=Ready(4,912);rules.Current.resources[(int)Resource.Pearl]=7;rules.Current.resources[(int)Resource.Seal]=3;
    rules.Current.courtiers[0]=0;rules.State.tasks.Add(Catalog.Do("courtier"));
    rules.State.rooms[0]=102;
    rules.Current.resources[(int)Resource.Influence]=5;
    if(emptyDeck) rules.State.stewardDeck.Clear();
    var states=new List<State>{rules.State.Copy()};rules.Apply("climb:0:1");states.Add(rules.State.Copy());
    Check(rules.State.rooms[0]==(emptyDeck?102:0) && rules.State.stewardDeck.Count==states[0].stewardDeck.Count,
        "the room is empty while the light action is pending, or unchanged with an empty deck");
    Check(UndoPolicy.StepTarget(states)==0 && !rules.Choices().Any(c=>c.id=="skip"),"the public swap can be undone and the light action is mandatory");
    rules.Apply("light:1");states.Add(rules.State.Copy());
    Check(rules.State.rooms[0]==(emptyDeck?102:0) && rules.Choices().Any(c=>c.id=="cross"),
        "the room still waits when the light action reaches a paid crossing");
    rules=new Rules(rules.State,resume:true);
    rules.Apply("cross");states.Add(rules.State.Copy());
    Check(UndoPolicy.RevealsInformation(states[2],states[3])!=emptyDeck,"only the finished light action reveals the replacement");
    Check((UndoPolicy.StepTarget(states)==-1)!=emptyDeck,"personal undo stops on an actual reveal");
    Check(UndoPolicy.TurnTarget(states)==0,"settings whole-turn reset can restore a turn containing a card refill");
    if(!emptyDeck)
    {
        rules.Apply("trade:3");states.Add(rules.State.Copy());
        Check(UndoPolicy.StepTarget(states)==3,"safe action after a reveal can be undone to the revealed position");
        states.RemoveAt(states.Count-1);Check(UndoPolicy.StepTarget(states)==-1,"repeated personal undo cannot cross the reveal barrier");
    }
}
{
    var rules=Rules.NewGame(3,913);var states=new List<State>{rules.State.Copy()};
    rules.Apply(rules.Choices().First(c=>c.id.StartsWith("draft:")).id);states.Add(rules.State.Copy());
    Check(UndoPolicy.StepTarget(states)==0,"known starting card fronts and backs do not reveal hidden information");
    Drain(rules);states.Add(rules.State.Copy());rules.Apply("confirm");states.Add(rules.State.Copy());
    Check(UndoPolicy.StepTarget(states)==-1 && UndoPolicy.TurnTarget(states)==0,"starting-player confirmation is a turn boundary for both undo modes");
}
{
    var rules=Ready(2,914);rules.State.phase=Phase.RoundEnd;rules.State.placed=true;rules.State.tasks.Clear();rules.State.roundGardeners.Clear();
    var before=rules.State.Copy();rules.Apply("confirm");
    Check(!UndoPolicy.SameTurn(before,rules.State) && UndoPolicy.RevealsInformation(before,rules.State),"new-round roll is both a turn boundary and a fresh information barrier");
    Check(UndoPolicy.StepTarget(new[]{before,rules.State})==-1,"personal undo cannot undo new round dice");
    rules=Ready(2,915);rules.State.round=3;rules.State.upcomingDice.Clear();rules.State.turn=5;rules.State.placed=true;
    before=rules.State.Copy();rules.Apply("confirm");
    Check(rules.State.phase==Phase.Finished && UndoPolicy.StepTarget(new[]{before,rules.State})==-1 && UndoPolicy.TurnTarget(new[]{before,rules.State})==0,"finished turn can be reset only through whole-turn settings undo");
}
Rules CastleRows(int[] colors,int card=102,int seals=2)
{
    var rules=Ready(4,712);rules.Current.resources=new[]{0,0,0,30,seals,0,0};rules.State.rooms[0]=card;
    Array.Copy(colors,rules.State.roomColors,3);
    var die=rules.Ends().Last(d=>d.color==0);rules.Apply("place:"+die.id+":0");return rules;
}
{
    var rules = new Rules(Ready().State, resume: false, simplifyActions: true, combineCardRewards: true);
    var state = rules.State;
    rules.Current.resources[(int)Resource.Seal] = 3;
    state.rooms = new[] { 102, 109, 110, 202, 206 };
    Array.Fill(state.roomColors, (int)DieColor.Red);
    var choices = new List<Choice>();

    state.tasks.Add(Catalog.Do("tile-red"));
    rules.FillChoices(choices);
    Check(choices.Any(choice => choice.id == "tile:1:1"), "manual tile selection offers equivalent paid rows");
    rules.FillChoices(choices, collapseEquivalentCardChoices: true);
    Check(choices.Any(choice => choice.id == "tile:0:0") &&
          choices.All(choice => choice.id != "tile:1:1" && choice.id != "tile:2:1") &&
          choices.Any(choice => choice.id == "tile:3:0"),
        "red tiles retain one paid courtier row and the separate free courtier row");

    state.tasks[0] = Catalog.Do("tile-light");
    rules.FillChoices(choices, collapseEquivalentCardChoices: true);
    Check(choices.Any(choice => choice.id == "tile:3:1") &&
          choices.All(choice => choice.id != "tile:4:1" && choice.id != "tile:0:0") &&
          choices.Any(choice => choice.id == "skip"),
        "white scrolls retain one equivalent light row and preserve skip");

    state.tasks[0] = new Effect("order", children: new[] { Catalog.Do("tile-red"), Catalog.Do("tile-red") });
    rules.FillChoices(choices, collapseEquivalentCardChoices: true);
    Check(choices.Any(choice => choice.id == "effect-tile:0:0:0") &&
          choices.Any(choice => choice.id == "effect-tile:1:0:0") &&
          choices.All(choice => choice.id != "effect-tile:0:1:1" && choice.id != "effect-tile:1:1:1"),
        "each independent tile reward keeps its own representative");
}
foreach(bool reverse in new[]{false,true})
{
    var rules=CastleRows(new[]{1,0,0});int player=rules.State.active;
    Check(rules.Current.Get(Resource.Iron)==0 && rules.Current.Get(Resource.Influence)==0,"matched card rows wait for explicit selection after placement");
    Check(rules.Choices().Where(c=>c.id.StartsWith("card-row:")).Select(c=>c.id).SequenceEqual(new[]{"card-row:1","card-row:2"}),"two matching rows retain their printed row IDs");
    Check(!rules.Choices().Any(c=>c.id=="confirm"),"pending matched rows prevent confirmation");
    rules.Apply(reverse?"card-row:2":"card-row:1");
    Check(rules.Choices().Count(c=>c.id.StartsWith("card-row:"))==1,"executing one row leaves the other as a single pending action");
    Check(rules.State.active==player,"card-row selection does not advance the player");
    rules.Apply(reverse?"card-row:1":"card-row:2");
    Check(rules.Current.Get(Resource.Iron)==2 && rules.Current.Get(Resource.Influence)==1,"both matching rows execute exactly once in either order");
    Check(rules.Choices().Any(c=>c.id=="confirm"),"only completed matched rows expose confirmation");
    try {rules.Apply("card-row:1");throw new Exception("completed row executed twice");}
    catch(InvalidOperationException) {Check(true,"completed card row cannot execute again");}
}
foreach (bool analysis in new[] { false, true })
{
    var initial = Ready(4).State;
    var rules = analysis ? new Rules(initial, resume:false, simplifyActions:true, combineCardRewards:true,
        simplifyCourtierActions:true, collapseEquivalentCourtierChoices:true) : new Rules(initial);
    var state = rules.State;
    var player = rules.Current;
    int seat = state.active;
    var die = rules.Ends().First(die => !rules.IsLow(die));
    state.spaces[0].value = die.value;
    state.rooms[0] = 108; // Coin plus well, and the gardener action.
    state.roomColors[0] = state.roomColors[1] = die.color;
    state.roomColors[2] = (die.color + 1) % 3;
    state.well = new[] { 0, 2 }; // One coin and one food, plus the well's seal.
    state.gardens[0] = 4; // Pay three coins to take a warrior action.
    state.yards[2] = 0; // Courtier action.
    state.yards[3] = 13; // Five coins.
    state.daimyo = 1; // Favor slot 2 awards two seals.
    player.resources = new[] { 4, 5, 2, 3, 1, 0, 0 };
    player.courtiers[0] = 4;
    player.lantern = new List<Effect> { Catalog.Gain(Resource.Coin) };

    rules.Apply($"place:{die.id}:0");
    if (analysis)
    {
        Check(rules.Choices().Single().id == "card-row:0", "analysis takes the fixed coin and well before the gardener");
        rules.Apply("card-row:0");
    }
    else Check(rules.Choices().Where(choice => choice.id.StartsWith("card-row:")).Select(choice => choice.id)
        .SequenceEqual(new[] { "card-row:0", "card-row:1" }), "live play offers both matching rows");
    rules.Apply("card-row:1");
    rules.Apply("garden:0");
    rules.Apply("pay");
    if (analysis)
    {
        Check(rules.Choices().Select(c => c.id).SequenceEqual(new[] { "yard:0", "yard:1", "yard:3", "skip" }),
            "analysis keeps both cheaper yards and only the coins-first five-iron deployment");
        rules.Apply("yard:3");
        Check(player.Get(Resource.Coin) == 7 && rules.Choices().Single().id == "yard:2",
            "five coins arrive before the other mandatory tile");
    }
    rules.Apply("yard:2");
    Check(player.gardeners[0] == 0 && player.warriors[0] == 2 &&
        player.resources.Take(5).SequenceEqual(analysis ? new[] { 1, 0, 2, 7, 1 } : new[] { 0, 0, 2, 0, 0 }) &&
        rules.Choices().All(choice => choice.id is not ("card-row:0" or "yard:3" or "confirm")),
        "the gardener and five-iron warrior settle once before the courtier action");

    rules.Apply("climb:0:6:2");
    Check(player.courtiers[0] == 6 && player.Get(Resource.Pearl) == 0 && player.Get(Resource.Coin) == (analysis ? 8 : 1) &&
        player.Get(Resource.Seal) == (analysis ? 3 : 2) && state.DaimyoFavorCourtiers()[2] == seat * 5,
        "the climb grants exactly one lantern reward and assigns the selected favor to the promoted courtier");
    rules.Apply("skip");
    if (!analysis)
    {
        rules.Apply("yard:3");
        Check(rules.Choices().Where(choice => !choice.id.StartsWith("trade:")).Single().id == "card-row:0",
            "the second matched row remains after the five-iron rewards settle");
        rules.Apply("card-row:0");
    }
    Check(state.active == seat && rules.Choices().Any(choice => choice.id == "confirm") &&
        player.resources.Take(5).SequenceEqual(new[] { 1, 0, 0, 8, 3 }) &&
        player.warriors.Count(yard => yard >= 0) == 1,
        "the well and second yard reward settle once before the turn can be confirmed");
}
{
    var rules=CastleRows(new[]{1,2,0});
    Check(rules.Current.Get(Resource.Iron)==0,"single card-row reward does not execute automatically");
    var options=new JsonSerializerOptions{IncludeFields=true};
    var json=JsonSerializer.Serialize(rules.State,options);
    rules=new Rules(JsonSerializer.Deserialize<State>(json,options)!);
    Check(rules.Choices().Count(c=>c.id.StartsWith("card-row:"))==1,"single pending row survives JSON save/load");
    rules.Apply("card-row:2");Check(rules.Current.Get(Resource.Iron)==2,"single explicit row grants its actual reward");
}
{
    var rules=CastleRows(new[]{0,0,1},101,0);
    Check(rules.Choices().Where(c=>c.id.StartsWith("card-row:")).Select(c=>c.id).SequenceEqual(new[]{"card-row:1"}),"unaffordable payment row does not count as executable");
    rules.Apply("card-row:1");
    Check(rules.Current.Get(Resource.Seal)==1 && rules.Choices().Any(c=>c.id=="card-row:0"),"earlier reward can unlock the remaining payment row");
    rules.Apply("card-row:0");
    Check(rules.Current.Get(Resource.Seal)==0 && rules.State.tasks[0].kind=="courtier","selecting a payment row pays once and starts its member action");
    rules.Current.resources[(int)Resource.Pearl]=2;
    var options=new JsonSerializerOptions{IncludeFields=true};
    rules=new Rules(JsonSerializer.Deserialize<State>(JsonSerializer.Serialize(rules.State,options),options)!);
    Check(rules.Choices().Any(c=>c.id=="audience") && rules.Choices().Any(c=>c.id=="skip"),
        "a paid member action can still be skipped after save/load");
    rules.Apply("audience");
    Check(rules.Choices().Any(c=>c.id=="climb:0:1") && rules.Choices().Any(c=>c.id=="skip"),
        "after entering the gate, the player can climb or skip the remaining step");
    rules.Apply("skip");
    Check(rules.Current.Get(Resource.Point)==1 && rules.Choices().Any(c=>c.id=="confirm"),"paid row and other reward both settle before confirmation");
}
{
    var rules=CastleRows(new[]{0,1,2},101,0);
    Check(rules.Choices().Any(c=>c.id=="skip") && !rules.Choices().Any(c=>c.id.StartsWith("card-row:")),"unaffordable sole row can be skipped");
    rules.Apply("skip");Check(rules.Choices().Any(c=>c.id=="confirm"),"skipping an unavailable card does not block the turn");
}

foreach(int count in new[]{2,3,4})
{
    var r=Rules.NewGame(count,301+count);
    for(int pick=0;pick<count;pick++)
    {
        int player=r.State.active,index=r.State.draftIndex;
        Check(!r.Choices().Any(c=>c.id=="confirm"),"draft cannot be confirmed before selecting a pair");
        r.Apply(r.Choices().First(c=>c.id.StartsWith("draft:")).id);
        Check(!r.Choices().Any(c=>c.id.StartsWith("draft:")),"chosen draft pair locks further selection until confirmation");
        if(r.State.tasks.Count>0) Check(!r.Choices().Any(c=>c.id=="confirm"),"draft confirmation waits for pending rewards");
        Drain(r);
        Check(r.State.active==player && r.State.draftIndex==index && r.State.phase==Phase.Draft,"draft rewards never advance the player automatically");
        r.Current.resources[(int)Resource.Seal]=2;
        r.Apply("trade:3");
        Check(r.State.active==player && r.State.draftIndex==index,"free exchange preserves the pending draft confirmation");
        var restored=new Rules(r.State);
        Check(restored.Choices().Any(c=>c.id=="confirm"),"draft awaiting confirmation survives a snapshot restore");
        r.Apply("confirm");
        Check(r.State.draftIndex==index+1,"only confirm advances the draft");
    }
    Check(r.State.phase==Phase.Playing && r.State.turn==0,"draft confirmations do not consume playing turns");
}
{
    var draft=Rules.NewGame(2,42).State;
    draft.draftResources=new[]{2,0,6};
    draft.draftActions=new[]{303,0,301};
    draft.active=draft.order[0];
    draft.draftIndex=1;
    var r=new Rules(draft);
    Check(r.Choices().Where(choice=>choice.id.StartsWith("draft:")).Select(choice=>choice.id).SequenceEqual(
        new[]{"draft:0","draft:2"}),"draft offers each remaining pair once");
    r.Apply("draft:2");
    Check(r.Current.startingResource==6 && r.Current.actionCard==301,"draft grants both cards from the selected slot");
    Drain(r);r.Apply("confirm");
    Check(r.State.phase==Phase.Playing && r.State.active==r.State.order[0],
        "draft ends with the first scheduled placement");
}
{
    var r=Ready();var s=r.State;int player=s.active,other=(player+1)%2;
    s.phase=Phase.RoundEnd;s.placed=true;s.tasks.Add(new Effect("gain",1,(int)Resource.Any));
    s.roundGardeners.Add(other*5);s.players[other].gardeners[0]=0;
    r.Current.resources[0]=0;r.Apply("resource:0");
    Check(s.active==player && s.phase==Phase.RoundEnd,"round-end reward selection waits for player confirmation");
    Check(r.Choices().Any(c=>c.id=="confirm"),"settled round-end batch exposes confirmation");
    r.Apply("confirm");Drain(r);
    Check(s.active==other && s.phase==Phase.RoundEnd,"confirm hands round-end rewards to the next gardener owner");
    Check(r.Choices().Any(c=>c.id=="confirm"),"final gardener owner must confirm before the next round");
    r.Apply("confirm");
    Check(s.phase==Phase.Playing && s.round==2 && s.turn==0,"final round-end confirmation starts the new round");
}

foreach(int count in new[]{2,3,4})
{
    var r=Ready(count);
    Check(r.State.bridge.Count==3*(count+1),"dice setup");
    Check(r.State.players.All(p=>p.actionCard>=301),"starting cards");
    Check(r.State.players.All(p=>p.lantern.Count>=1),"starting lantern");
    Check(r.State.order.Select(i=>r.State.players[i].influenceStamp).SequenceEqual(Enumerable.Range(1,count).Reverse()),
        "initial influence stack agrees with the first round order");
    Check(!r.Choices().Any(x=>x.id=="confirm"),"cannot confirm before placing a die");
    Check(r.State.roomColors.Length==13,"thirteen castle die tiles");
    if(count==2)
        Check(!r.State.rooms.Concat(r.State.stewardDeck).Concat(r.State.diplomatDeck).Intersect(new[]{101,103,106,108,111,114,201,209,212}).Any(),"two-player diamond cards removed");
    Check(r.State.yards[0]>=8 && r.State.yards[1]<8 && r.State.yards[2]<8 && r.State.yards[3]>=8,"yard sides follow board");
    var copy=r.State.Copy();copy.players[0].resources[0]=7;copy.bridge[0].value=6;
    Check(r.State.players[0].resources[0]!=7,"deep player snapshot");
    var serialOptions=new JsonSerializerOptions{IncludeFields=true};
    var json=JsonSerializer.Serialize(r.State,serialOptions);
    var roundtrip=JsonSerializer.Deserialize<State>(json,serialOptions);Rules.Validate(roundtrip);
    Check(json==JsonSerializer.Serialize(roundtrip,serialOptions),"JSON round trip");
    var pre=JsonSerializer.Serialize(r.State,serialOptions);
    try { r.Apply("place:999:1");throw new Exception("illegal accepted"); } catch(InvalidOperationException) { }
    Check(pre==JsonSerializer.Serialize(r.State,serialOptions),"illegal action is atomic");
}
foreach(int count in new[]{2,3,4})
{
    var starters = new HashSet<int>();
    var options = new JsonSerializerOptions { IncludeFields = true };
    for (int seed=1; seed<=300; seed++)
    {
        var opening = Rules.NewGame(count,seed).State;
        int first = opening.order[0];
        starters.Add(first);
        Check(opening.order.SequenceEqual(Enumerable.Range(0,count).Select(i=>(first+i)%count)),
            "opening order advances clockwise from its random starting seat");
        Check(opening.active == opening.order.Last(), "reverse draft starts with the last seat");
        if (seed <= 5)
            Check(JsonSerializer.Serialize(opening,options)==JsonSerializer.Serialize(Rules.NewGame(count,seed).State,options),
                "same seed fixes starting order, room decks, tiles, draft, gardens and all future dice");
    }
    Check(starters.Count==count,"every clockwise starting seat is reachable for "+count+" players");
}
foreach (bool takeLeftFirst in new[] { false, true })
{
    var r=Ready(2);
    var dice=r.State.bridge.Where(d=>d.color==0).OrderBy(d=>d.value).ThenBy(d=>d.id).ToArray();
    r.State.spaces[7].dice.Add(dice[1]);r.State.bridge.Remove(dice[1]);
    dice[0].value=dice[2].value=3;
    r.Apply("place:"+(takeLeftFirst?dice[0]:dice[2]).id+":7");Drain(r);r.Apply("confirm");
    var options=new JsonSerializerOptions { IncludeFields=true };
    r=new Rules(JsonSerializer.Deserialize<State>(JsonSerializer.Serialize(r.State,options),options));
    r.Current.lantern=new List<Effect>{ Catalog.Gain(Resource.Point) };
    int points=r.Current.Get(Resource.Point);
    var survivor=r.Ends().Single(d=>d.color==0);
    Check(r.State.SingleBridgeDieOnRight(0)==takeLeftFirst && r.IsLow(survivor)!=takeLeftFirst,
        "the lone die keeps its original end across a save, even when both faces match");
    r.Apply("place:"+survivor.id+":7");
    Check(r.Current.Get(Resource.Point)==points+(takeLeftFirst?0:1),"only a lone die on the left earns lantern rewards");
}

for(int seed=1;seed<=300;seed++)
{
    var s=Rules.NewGame(4,seed).State;
    Check(!s.draftResources.Contains(4) && s.draftResources.Distinct().Count()==5,"five unique starting resources without the retired seal decree card");
    Check(new[]{s.roomColors[0],s.roomColors[3],s.roomColors[6]}.Distinct().Count()==3,"diamond slots one of each color");
    for(int room=0;room<5;room++)
    {int start=room<3?room*3:9+(room-3)*2;Check(s.roomColors.Skip(start).Take(room<3?3:2).Distinct().Count()>=2,"room has at least two colors");}
    for(int color=0;color<3;color++) Check(s.roomColors.Count(x=>x==color)<=5,"five physical die tiles of each color");
}
{
    var r=Ready(3);var s=r.State;var p=r.Current;p.resources[3]=30;
    var die=r.Ends().First();var domain=s.spaces[8+s.active*3+die.color];
    domain.dice.Add(die);s.bridge.Remove(die);
    var next=r.Ends().FirstOrDefault(x=>x.color==die.color);
    Check(next!=null && !r.CanPlace(next,domain),"personal domains never stack, including three players");
    var well=s.spaces[7];var stacked=s.bridge.First();well.dice.Add(stacked);s.bridge.Remove(stacked);p.resources[3]=0;
    Check(r.Ends().All(d=>r.CanPlace(d,well) && r.Difference(d,well)==d.value-1),"well always one regardless of pile");
    s.roomColors[0]=1;s.roomColors[1]=1;s.roomColors[2]=2;
    var red=r.Ends().FirstOrDefault(x=>x.color==0);
    if(red!=null) Check(!r.CanPlace(red,s.spaces[0]),"castle color absent forbids placement");
}
{
    var r=Ready();var p=r.Current;var s=r.State;p.resources[2]=7;p.courtiers[0]=0;s.stewardDeck.Clear();
    int own=p.actionCard,room=s.rooms[0],lantern=p.lantern.Count;
    s.tasks.Add(Catalog.Do("courtier"));r.Apply("climb:0:1");
    Check(p.actionCard==own && s.rooms[0]==room && p.lantern.Count==lantern,"empty deck gives room light action without exchanging cards");
    Check(s.tasks[0].kind=="light" && s.tasks[0].arg==room,"empty deck targets visited card");Drain(r);
}
{
    var r=Ready();var s=r.State;int active=s.active;var p=r.Current;
    p.resources[3]=0;p.resources[4]=2;
    r.Apply("trade:3");Check(p.resources[3]==1 && p.resources[4]==1,"seal to coin");
    Check(!r.Choices().Any(x=>x.id=="trade:0"),"resource needs two seals");
    p.resources[4]=2;p.resources[0]=7;
    Check(!r.Choices().Any(x=>x.id=="trade:0"),"resource cap");
    p.resources[4]=4;
    s.tasks.Add(Catalog.Gain(Resource.Seal,4));s.tasks.Add(Catalog.Gain(Resource.Iron,20));s.tasks.Add(Catalog.Gain(Resource.Influence,11));
    // Applying an exchange pumps forced rewards until the season checkpoint.
    r.Apply("trade:1");
    Check(p.Get(Resource.Seal)==2 && r.Choices().Any(c=>c.id=="claim-seals"),"overflow waits for a seal claim");
    r.Apply("claim-seals");Check(p.Get(Resource.Iron)==7 && p.Get(Resource.Seal)==5,"gain caps resource");
    Check(p.Get(Resource.Influence)==5,"season stops before checkpoint");
    Check(r.Choices().Any(c=>c.id=="cross"),"paying to cross has an explicit choice");
    r.Apply("cross");Check(p.Get(Resource.Influence)==10 && p.Get(Resource.Seal)==4,"cross season, pay once, then pause");
    r.Apply("stop");Check(p.Get(Resource.Influence)==10 && p.Get(Resource.Seal)==4,"decline remaining influence without paying");
}
foreach (int seals in new[] { 2, 3, 4, 5 })
{
    var game = Ready();
    game.State.placed = true;
    game.Current.resources = new[] { 0, 0, 2, 0, seals, 0, 0 };
    game.Current.courtiers[0] = 4;
    game.Current.lantern.Clear();
    game.State.daimyo = 1;
    game.State.tasks.Add(Catalog.Gain(Resource.Seal, 2));
    var direct = PositionEditor.Open(game.State);
    game.State.tasks[0] = Catalog.All(Catalog.Gain(Resource.Seal), Catalog.Gain(Resource.Seal));
    var grouped = PositionEditor.Open(game.State);
    game.State.tasks[0] = Catalog.Do("climb");
    var favor = PositionEditor.Open(game.State);
    Check(favor.Choices().Count(c => c.target == 6) == 3, "automatic gains leave all Daimyo favors selectable");
    favor.Apply("climb:0:6:2");
    Check(favor.State.DaimyoFavorCourtiers()[2] == game.State.active * 5, "claim the selected favor only once");
    foreach (var web in new[] { direct, grouped, favor })
    {
        int overflow = Math.Max(0, seals + 2 - 5);
        if (overflow > 0)
        {
            var choices = web.Choices();
            Check(web.Current.Get(Resource.Seal) == seals && choices.Count == 4 &&
                choices.All(c => c.id.StartsWith("trade-claim:")), "defer the whole reward until the overflow exchange");
            web.Apply(choices.Single(c => c.exchange.Coins == overflow).id);
        }
        Check(web.Current.Get(Resource.Seal) == Math.Min(5, seals + 2) && web.Current.Get(Resource.Coin) == overflow &&
            web.Choices().Single().id == "confirm", "direct, grouped and favor seals share exact-fit and overflow behavior");
    }
}
foreach (int seals in new[] { 0, 5 })
{
    var game = Ready();
    game.State.placed = true;
    game.Current.resources = new[] { 0, 0, 0, 0, seals, 0, 5 };
    game.State.tasks.Add(Catalog.All(Catalog.Gain(Resource.Influence), Catalog.Gain(Resource.Seal)));
    var web = PositionEditor.Open(game.State);
    Check(web.Current.Get(Resource.Seal) == (seals == 0 ? 1 : 5) && web.Choices().Any(c => c.id == "cross"),
        "a seal that fits can pay for a crossing, while overflow waits");
    web.Apply("cross");
    Check(web.Current.Get(Resource.Seal) == seals && web.Current.Get(Resource.Influence) == 6 &&
        web.Choices().Single().id == "confirm", "recheck seal capacity after the crossing without a second claim");
}
foreach (int seals in new[] { 3, 4, 5 })
{
    var rules = Ready();
    rules.State.placed = true;
    rules.State.yards[0] = 11; // Well.
    rules.State.well = new[] { 0, 4 };
    rules.Current.resources = new[] { 0, 4, 0, 0, seals, 0, 0 };
    rules.State.tasks.Add(Catalog.Do("warrior"));
    rules.Apply("yard:0");
    Check(rules.Current.Get(Resource.Iron) == 4 && rules.Current.Get(Resource.Coin) == 1, "fixed well rewards settle on deployment");
    Check(rules.Choices().Any(c => c.id == "claim-seals") == (seals == 5), "seal button only appears when the reward would overflow");
    if (seals == 5)
    {
        var restored = new Rules(rules.State, resume: true);
        restored.Apply("claim-seals");
        Check(restored.Current.Get(Resource.Seal) == 5 && restored.Choices().Any(c => c.id == "confirm"), "claim at capacity discards the excess and settles");
        rules.Apply("trade:3");
    }
    Check(rules.Current.Get(Resource.Seal) == Math.Min(5, seals + 1) && rules.Choices().Any(c => c.id == "confirm"),
        "seals that fit, including after an exchange, are claimed automatically");
}
{
    var rules = Ready();
    var player = rules.Current;
    player.resources = new[] { 0, 0, 0, 0, 5, 0, 4 };
    rules.State.placed = true;
    rules.State.tasks.Add(Catalog.All(Catalog.Gain(Resource.Seal), Catalog.Gain(Resource.Coin, 2), Catalog.Gain(Resource.Influence, 2)));
    rules = new Rules(rules.State, resume: true);
    Check(rules.Current.Get(Resource.Coin) == 2 && rules.Current.Get(Resource.Influence) == 5 &&
        rules.Current.Get(Resource.Seal) == 5 && rules.Choices().Any(c => c.id == "cross"),
        "grouped rewards advance the heron and pause before charging for the checkpoint");
    rules.Apply("cross");
    Check(rules.Current.Get(Resource.Influence) == 6 && rules.Current.Get(Resource.Seal) == 5 && rules.Choices().Any(c => c.id == "confirm"),
        "the crossing opens space for the pending seal");
}
{
    var rules = Ready();
    rules.State.rooms[0] = 101;
    rules.State.gardens[0] = 1; // Pay four coins to activate a castle row of any color.
    rules.State.placed = true;
    rules.State.tasks.Add(Catalog.Do("gardener"));
    rules.Current.resources = new[] { 7, 0, 0, 4, 1, 0, 0 };
    rules.Apply("garden:0");
    Check(rules.Choices().Any(c => c.id == "tile:0:0") && !rules.Choices().Any(c => c.id == "pay"),
        "the garden still offers the castle row directly before paying");
    rules.Apply("tile:0:0");
    Check(rules.Current.Get(Resource.Coin) == 0 && rules.Current.Get(Resource.Seal) == 0 &&
        rules.Choices().Any(c => c.id == "skip"), "one selection pays both costs and the action can still be skipped");
    rules.Apply("skip");
    Check(rules.Choices().Any(c => c.id == "confirm") && rules.Current.Get(Resource.Seal) == 0,
        "skipping advances the turn to confirmation without refunding the action cost");
}
{
    var r=Ready();var p=r.Current;var s=r.State;p.resources[3]=30;p.resources[2]=7;
    s.tasks.Add(Catalog.Do("courtier"));r.Apply("audience");
    Check(p.courtiers[0]==0,"audience enters gate");
    Check(!r.Choices().Any(x=>x.id=="audience"),"audience once per courtier action");
    int old=p.actionCard;int incoming=s.rooms[0];r.Apply("climb:0:1");
    Check(p.courtiers[0]==1 && p.resources[2]==5,"social climbing cost and floor");
    Check(p.actionCard==incoming && p.lanternCards.Contains(old),"card swap and lantern flip");
    Drain(r);
    p.resources[2]=7;s.tasks.Add(Catalog.Do("courtier"));r.Apply("climb:0:6:0");
    Check(p.courtiers[0]==6 && p.resources[2]==2,"two-floor climb");Drain(r);
}
foreach (var (pearls, coins, seals, rooms) in new[] { (5,2,0,5), (4,2,1,3), (4,2,2,5), (4,1,2,3), (1,2,0,0) })
{
    var game = Ready();
    game.Current.resources = new[] { 0, 0, pearls, coins, seals, 0, 0 };
    game.Current.courtiers[0] = 1;
    game.State.tasks.Add(Catalog.Do("courtier"));
    var web = PositionEditor.Open(game.State);
    web.Apply("audience");
    var actions = PositionEditor.View(web, 0, null).Actions;
    Check(actions.Select(a => a.Id).SequenceEqual(Enumerable.Range(1, rooms).Select(room => $"climb:1:{room}").Append("skip")),
        $"after entering, only the new gate courtier can reach all affordable rooms ({pearls} pearls, {coins} coins, {seals} seals)");
    if (rooms != 5) continue;
    foreach (int room in new[] { 4, 5 })
    {
        var branch = PositionEditor.Open(web.State);
        branch.Apply($"climb:1:{room}");
        Check(branch.Current.courtiers[0] == 1 && branch.Current.courtiers[1] == room &&
            branch.Current.Get(Resource.Pearl) == 0 && branch.Current.Get(Resource.Coin) == 0 &&
            branch.Current.Get(Resource.Seal) == 0 && branch.Current.actionCard == game.State.rooms[room-1] &&
            branch.State.tasks[0].kind == "light", $"web climb to room {room} pays once and takes the destination card");
    }
}
{
    var r = Ready();
    var s = r.State;
    int player = s.active, opponent = 1 - player;
    s.daimyo = 1;
    r.Current.resources = new[] { 0, 0, 7, 0, 1, 0, 5 };
    r.Current.lantern = new List<Effect> { Catalog.Gain(Resource.Coin), Catalog.Gain(Resource.Influence) };
    r.Current.courtiers[0] = r.Current.courtiers[1] = r.Current.courtiers[2] = 4;
    s.players[opponent].courtiers[0] = 6;
    s.favorOwners[1] = opponent; // An old save only has the owner in this slot.
    s.tasks.Add(Catalog.Do("climb"));
    r.Apply("climb:0:6:2");
    Check(r.Choices().Any(c=>c.id=="cross") && !r.Choices().Any(c=>c.id.StartsWith("favor:")) &&
        s.favorOwners.SequenceEqual(new[]{-1,opponent,-1}),"lantern crossing is resolved before an open favor is claimed");
    r.Apply("cross");
    Check(r.Current.Get(Resource.Pearl) == 5 && r.Current.Get(Resource.Coin) == 1 && r.Current.Get(Resource.Seal) == 2 &&
        s.tasks.Count == 0 && s.DaimyoFavorCourtiers().SequenceEqual(new[] { -1, opponent * 5, player * 5 }),
        "one climb pays once and grants both the lantern and selected favor while assigning the exact piece");

    s.tasks.Add(Catalog.Do("climb"));
    r.Apply("climb:1:6:0");
    s.tasks.Add(Catalog.Do("climb"));
    Check(r.Choices().Where(c => c.id.StartsWith("climb:")).Select(c => c.id).SequenceEqual(new[] { "climb:2:6" }),
        "a full card still allows a climb without a favor");
    r.Apply("climb:2:6");
    Check(r.Current.Get(Resource.Pearl) == 1 && r.Current.Get(Resource.Coin) == 4 && r.Current.Get(Resource.Seal) == 2 &&
        s.tasks.Count == 0 && s.DaimyoCourtiers().Except(s.DaimyoFavorCourtiers()).SequenceEqual(new[] { player * 5 + 2 }),
        "a full card grants the lantern and queues exactly one piece without changing its three favors");
    var options = new JsonSerializerOptions { IncludeFields = true };
    var restored = new Rules(JsonSerializer.Deserialize<State>(JsonSerializer.Serialize(s, options), options));
    Check(restored.State.DaimyoCourtiers().SequenceEqual(s.DaimyoCourtiers()) &&
        restored.State.DaimyoFavorCourtiers().SequenceEqual(s.DaimyoFavorCourtiers()), "top placements survive save and reload");
}
foreach (int daimyo in new[] {5,6,8})
{
    var r=Ready();r.State.daimyo=daimyo;
    r.Current.courtiers[0]=4;r.Current.resources[(int)Resource.Pearl]=2;
    r.State.tasks.Add(Catalog.Do("climb"));
    r.Apply("climb:0:6:0");
    var scrolls=r.Choices().Where(c=>c.id.StartsWith("tile:")).ToArray();
    Check(scrolls.Length==8 && scrolls.All(c=>int.Parse(c.id.Split(':')[2])!=Catalog.Cards[r.State.rooms[c.target]].darkRow) &&
        !r.Choices().Any(c=>c.id.StartsWith("domain:")),"Daimyo white scroll selects one light row in the castle");
}
{
    var r=Ready();var p=r.Current;var s=r.State;p.resources[0]=7;s.tasks.Add(Catalog.Do("gardener"));
    r.Apply("garden:0");Drain(r);p.resources[0]=7;s.tasks.Add(Catalog.Do("gardener"));
    Check(!r.Choices().Any(x=>x.id=="garden:0"),"one gardener per clan per garden");Drain(r);
    s.tasks.Add(Catalog.Do("domain"));r.Apply("domain:0");Drain(r);s.tasks.Add(Catalog.Do("domain"));
    Check(!r.Choices().Any(x=>x.id=="domain:0"),"indirect domain at most once per turn");Drain(r);
}
{
    var game = Ready();
    game.State.placed = true;
    game.State.tasks.Add(Catalog.Do("warrior"));
    game.Current.resources = new[] { 0, 4, 0, 0, 2, 0, 0 };
    game.State.yards = new[] { 13, 1, 0, 14 };
    var web = PositionEditor.Open(game.State);
    Check(web.Choices().Count(c => c.target == 2) == 2,
        "five coins at the one-iron yard leave both five-iron orders available");
    game.State.yards = new[] { 9, 1, 0, 13 };
    web = PositionEditor.Open(game.State);
    var deployment = web.Choices().Single(c => c.target == 2);
    Check(deployment.id == "yard:3" && deployment.exchange.Iron == 1,
        "the coins-first deployment keeps the exact iron exchange");
    web.Apply(deployment.id);
    web.Apply(web.Choices().Single().id);
    Check(web.Current.Get(Resource.Coin) == 5 && web.Current.Get(Resource.Seal) == 0 &&
        web.Current.Get(Resource.Iron) == 0 && web.Current.warriors.Count(y => y == 2) == 1 &&
        web.Choices().Any(c => c.id == "audience"), "five coins can immediately fund the other tile's audience");
    game.Current.resources[(int)Resource.Seal] = 1;
    Check(PositionEditor.Open(game.State).Choices().All(c => c.target != 2),
        "the coin reward cannot pay for an unaffordable five-iron placement");
}
{
    var game = Ready();
    game.State.placed = true;
    game.State.tasks.Add(Catalog.Do("warrior"));
    game.State.well = new[] { 4, 4 };
    game.Current.resources = new[] { 0, 7, 0, 0, 0, 0, 0 };
    for (int action = 0; action < 8; action++)
    for (int reward = 8; reward < 16; reward++)
    {
        game.State.yards = new[] { 13, 1, action, reward };
        var web = PositionEditor.Open(game.State);
        bool both = reward == 14 || action == 7 && reward is not (13 or 15);
        Check(web.Choices().Where(c => c.target == 2).Select(c => c.id).SequenceEqual(
            both ? new[] { "yard:2", "yard:3" } : new[] { "yard:3" }),
            $"five-iron orders for action {action} and reward {reward}, including iron freed for the well");
        if (action == 7 && !both)
        {
            web.Apply("yard:3");
            web.Apply(web.Choices().Single().id);
            Check(web.Current.Get(Resource.Coin) == (reward == 13 ? 5 : 0) &&
                web.Current.Get(Resource.Point) == (reward == 15 ? 2 : 0) &&
                web.Choices().Count(c => c.id.StartsWith("domain:")) == 3,
                "coins or points settle exactly once before all domain choices");
        }
    }
    game.State.yards[2] = 0;
    foreach (var (reward, resource, fits, overflows) in new[] {
        (8, Resource.Pearl, 4, 5), (10, Resource.Food, 4, 5), (12, Resource.Seal, 3, 4),
        (9, Resource.Influence, 3, 4), (9, Resource.Influence, 18, 19) })
    {
        game.State.yards[3] = reward;
        game.Current.resources[(int)resource] = fits;
        Check(PositionEditor.Open(game.State).Choices().Single(c => c.target == 2).id == "yard:3",
            $"five-iron reward {reward} fits exactly");
        game.Current.resources[(int)resource] = overflows;
        Check(PositionEditor.Open(game.State).Choices().Count(c => c.target == 2) == 2,
            $"five-iron reward {reward} overflows or reaches a paid crossing");
        game.Current.resources[(int)resource] = 0;
    }
    game.State.yards[3] = 11;
    game.State.well = new[] { 0, 1 };
    Check(PositionEditor.Open(game.State).Choices().Count(c => c.target == 2) == 2,
        "a well with a resource choice keeps both orders");
    game.State.yards[3] = 12;
    game.Current.resources[(int)Resource.Iron] = 4;
    game.Current.resources[(int)Resource.Seal] = 5;
    var funded = PositionEditor.Open(game.State);
    funded.Apply(funded.Choices().Single(c => c.target == 2).id);
    Check(funded.Current.Get(Resource.Seal) == 5 && funded.Choices().Single().id == "yard:2",
        "buying the last iron frees room for the two seals before the other yard action");
}
{
    var game = Ready();
    game.State.placed = true;
    game.Current.resources = new[] { 0, 0, 0, 0, 1, 0, 0 };
    game.State.tasks.Add(new Effect("card-actions", 105, 0,
        new Effect("card-row", 0, 105, Catalog.Cards[105].rows[0]),
        new Effect("card-row", 2, 105, Catalog.Cards[105].rows[2])));
    game.Current.lantern = new List<Effect> { Catalog.Gain(Resource.Iron), Catalog.Gain(Resource.Point) };
    game.Current.resources[(int)Resource.Iron] = 5;
    var web = PositionEditor.Open(game.State);
    Check(web.Choices().Single().id == "card-row:2", "fixed iron and lantern fit before the paid warrior row");
    web.Apply("card-row:2");
    Check(web.Current.Get(Resource.Iron) == 7 && web.Current.Get(Resource.Point) == 1 &&
        web.Choices().Select(c => c.id).SequenceEqual(new[] { "card-row:0", "skip" }),
        "taking the fixed row preserves the decision to pay for the other action");
    game.Current.resources[(int)Resource.Iron] = 6;
    Check(PositionEditor.Open(game.State).Choices().Count == 2, "the entire lantern must fit together with the row");
    game.Current.lantern = new List<Effect> { Catalog.Gain(Resource.Any) };
    Check(PositionEditor.Open(game.State).Choices().Count == 2, "flexible lantern income keeps both orders");
    game.Current.lantern = new List<Effect> { Catalog.Gain(Resource.Influence) };
    game.Current.resources[(int)Resource.Influence] = 5;
    Check(PositionEditor.Open(game.State).Choices().Count == 2, "a lantern crossing keeps both orders");
}
foreach(bool actionFirst in new[]{true,false})
{
    var r=Ready();var s=r.State;var p=r.Current;
    s.placed=true;s.yards[2]=2;s.yards[3]=13; // Gardener action and five coins.
    p.resources[(int)Resource.Food]=7;p.resources[(int)Resource.Iron]=4;
    int coins=p.Get(Resource.Coin);
    const string actionTile="yard:2",coinTile="yard:3";
    s.tasks.Add(Catalog.Do("warrior"));
    Check(!r.Choices().Any(c=>c.id==actionTile || c.id==coinTile),"both five-iron tiles require five iron");
    p.resources[(int)Resource.Iron]=5;
    Check(r.Choices().Count(c=>c.id==actionTile || c.id==coinTile)==2,"either five-iron tile can be selected first");

    r.Apply(actionFirst?actionTile:coinTile);
    Check(p.warriors.Count(i=>i==2)==1 && p.Get(Resource.Iron)==0,"first tile deploys one warrior for five iron");
    if(actionFirst)
    {
        Check(p.Get(Resource.Coin)==coins && r.Choices().Any(c=>c.id=="garden:0"),"action tile opens its own gardener action");
        Check(!r.Choices().Any(c=>c.id==coinTile || c.id=="confirm"),"remaining tile waits for the first action to settle");
        r.Apply("skip");
    }
    else Check(p.Get(Resource.Coin)==coins+5,"coin tile pays its reward immediately when chosen first");

    var options=new JsonSerializerOptions{IncludeFields=true};
    r=new Rules(JsonSerializer.Deserialize<State>(JsonSerializer.Serialize(s,options),options)!);
    string remaining=actionFirst?coinTile:actionTile;
    Check(r.Choices().Where(c=>!c.id.StartsWith("trade:")).Select(c=>c.id).SequenceEqual(new[]{remaining}),
        "only the remaining tile is available after restoring the game");
    r.Apply(remaining);
    if(!actionFirst)
    {
        Check(r.Choices().Any(c=>c.id=="garden:0"),"action tile still opens the gardener action after the coin tile");
        r.Apply("skip");
    }
    p=r.Current;
    Check(p.warriors.Count(i=>i>=0)==1 && p.Get(Resource.Iron)==0 && p.Get(Resource.Coin)==coins+5,
        "both tiles settle with one payment and one deployment");
    Check(r.Choices().Any(c=>c.id=="confirm"),"can confirm after resolving both tiles");
}
{
    // Compare all 16 base-game faces with their printed icons in sprite order.
    var printed = new[] { "courtier", "warrior", "gardener", "tile-red", "tile-white", "tile-black", "tile-any", "domain",
        "Pearl:3", "Influence:2", "Food:3", "well", "Seal:2", "Coin:5", "tile-light", "Point:2" };
    for (int face = 0; face < printed.Length; face++)
    {
        var reward = Catalog.Yard(face);
        string actual = reward.kind == "gain" ? $"{(Resource)reward.arg}:{reward.amount}" : reward.kind;
        Check(actual == printed[face], $"yard face {face} resolves the effect on its artwork");
    }
    Check(Catalog.Garden(5).children[0].kind == "domain", "the same three-color Domain icon on a garden grants a Domain action");
}
foreach (int gardenId in new[] { 7, 8 })
{
    var r = Ready();
    var s = r.State;
    int gardener = s.active;
    s.gardens[1] = gardenId;
    s.placed = true;
    s.tasks.Add(Catalog.Do("gardener"));
    r.Current.resources = new[] { 7, 0, 0, 4, 1, 0, 0 };
    int coins = gardenId == 7 ? 3 : 0;
    int seals = gardenId == 8 ? 2 : 0;
    r.Apply("garden:1");
    Check(r.Current.Get(Resource.Coin) == 4 + coins && r.Current.Get(Resource.Seal) == 1 + seals,
        $"garden {gardenId} grants the printed reward on placement");

    s.turn = 3 * s.players.Length - 1;
    Check(s.bridge.Any(die => die.color == 0), "garden test has a die left on the red bridge");
    r.Apply("confirm");
    Check(s.phase == Phase.RoundEnd && s.active == gardener &&
        r.Current.Get(Resource.Coin) == 4 + coins && r.Current.Get(Resource.Seal) == 1 + seals &&
        r.Choices().Any(c => c.id == "round-garden:1") && !r.Choices().Any(c => c.id == "confirm"),
        $"the single garden {gardenId} waits for the player to activate it");
    r = new Rules(s, resume: true);
    r.Apply("round-garden:1");
    Check(r.Choices().Any(c => c.id == "confirm") &&
        r.Current.Get(Resource.Coin) == 4 + 2 * coins && r.Current.Get(Resource.Seal) == 1 + 2 * seals,
        $"garden {gardenId} grants the printed reward only after activation, including after loading");
}
foreach (bool paidFirst in new[] { false, true })
{
    var r=Ready();var s=r.State;
    s.phase=Phase.RoundEnd;s.placed=true;
    r.Current.resources=new[]{0,0,2,4,5,0,5};
    r.Current.gardeners[0]=0;r.Current.gardeners[1]=1;
    r.Current.courtiers[0]=0;
    s.rooms[0]=102;s.gardens[0]=3;s.gardens[1]=8;
    s.roundGardeners.AddRange(new[]{s.active*5,s.active*5+1});
    r.Apply("confirm");
    Check(r.Choices().Any(c=>c.id=="pay-effect:0") && r.Choices().Any(c=>c.id=="round-garden:1"),
        "both gardens are selectable before settling either reward");
    if (paidFirst) r.Apply("pay-effect:0");
    else { r.Apply("round-garden:1");r.Apply("claim-seals");r.Apply("pay-effect:0"); }
    r.Apply("climb:0:1");r.Apply("light:1");r.Apply("cross");r.Apply("skip");
    if (paidFirst) { r.Apply("round-garden:1");r.Apply("claim-seals"); }
    Check(r.Current.Get(Resource.Seal)==(paidFirst?5:4) && r.Current.Get(Resource.Influence)==6 &&
        r.Choices().Any(c=>c.id=="confirm"),"the chosen round-end order determines whether the incoming seals fit");
}
foreach (bool fromGarden in new[] { false, true })
{
    var r = Ready();
    r.State.rooms = new[] { 101, 102, 103, 201, 207 };
    r.Current.resources[(int)Resource.Iron] = 1;
    r.State.placed = true;
    if (fromGarden)
    {
        r.State.gardens[1] = 9;
        r.Current.resources[(int)Resource.Food] = 2;
        r.Current.resources[(int)Resource.Iron] = 0;
        r.State.tasks.Add(Catalog.Do("gardener"));
        r.Apply("garden:1");
    }
    else
    {
        r.State.yards[0] = 14;
        r.State.tasks.Add(Catalog.Do("warrior"));
        r.Apply("yard:0");
    }
    var scrollChoices = r.Choices().Where(c => c.id != "skip" && !c.id.StartsWith("trade:")).Select(c => c.id).ToArray();
    Check(scrollChoices.SequenceEqual(new[] { "tile:0:1", "tile:0:2", "tile:1:1", "tile:1:2", "tile:2:1", "tile:2:2", "tile:3:1", "tile:4:0" }),
        "white scroll selects exactly one light row across the five castle cards");
    r.Apply("tile:1:2");
    Check(r.Current.Get(Resource.Iron) == 2 && r.Choices().Any(c => c.id == "confirm"), "clicking the scroll's castle row resolves that reward once");
}
{
    var r = Ready();
    int player = r.State.active;
    r.State.placed = true;
    r.Current.resources = new[] { 2, 3, 2, 4, 4, 0, 0 };
    r.State.yards[1] = 11; // Costs three iron and opens the well.
    r.State.well = new[] { 0, 4 };
    r.State.tasks.Add(Catalog.Do("warrior"));
    var changes = r.Apply("yard:1");
    Check(changes.Where(change => change.resource == Resource.Iron).SequenceEqual(new[] { (player, Resource.Iron, -3), (player, Resource.Iron, 1) }),
        "iron spent entering the yard and iron from the well are separate ordered movements");
    Check(r.Apply("trade:0").SequenceEqual(new[] { (player, Resource.Seal, -2), (player, Resource.Food, 1) }),
        "an exchange reports outgoing seals and incoming food");
}
{
    var r = Ready(3);
    int player = r.State.active;
    int blackSpace = 8 + player * 3 + 1;
    r.State.yards[1] = 7; // The three-iron yard grants a Personal Domain icon.
    r.Current.actionCard = 302; // The black column grants another warrior action.
    r.Current.resources = new[] { 0, 6, 0, 20, 0, 0, 0 };
    var die = r.Ends().Last(d => d.color == 1);
    r.Apply($"place:{die.id}:{blackSpace}");
    r.Apply("yard:1");
    Check(r.Choices().Where(c => c.id.StartsWith("domain:")).Select(c => c.id).SequenceEqual(new[] { "domain:0", "domain:1", "domain:2" }),
        "the first icon reward offers all three columns, including the one that received the die");
    r.Apply("domain:1");
    Check(r.Current.Get(Resource.Iron) == 5, "the same column grants its printed resource again");
    r.Apply("yard:1");
    var options = new JsonSerializerOptions { IncludeFields = true };
    r = new Rules(JsonSerializer.Deserialize<State>(JsonSerializer.Serialize(r.State, options), options));
    Check(r.Choices().Select(c => c.id).SequenceEqual(new[] { "domain:0", "domain:2", "skip" }),
        "a chained icon still offers the other columns after resuming a save");
    r.Apply("domain:2");
    Check(r.Current.Get(Resource.Pearl) == 3, "the second icon grants the white column's printed pearls for two deployed warriors");
    Drain(r);
    r.Apply("confirm");
    r.State.tasks.Add(Catalog.Do("domain"));
    Check(r.State.active != player && r.Choices().Count(c => c.id.StartsWith("domain:")) == 3,
        "the next player gets a fresh icon reward");
}
{
    var r = Ready();
    r.Current.actionCard = 106; // The black column offers a gardener action for one seal.
    r.Current.resources = new[] { 7, 3, 0, 20, 1, 0, 0 };
    r.State.yards[1] = 7;
    r.State.gardens[4] = 5; // Pay four coins for a Personal Domain icon.
    var die = r.Ends().Last(d => d.color == 1);
    r.Apply($"place:{die.id}:6");
    r.Apply("principal:warrior");
    r.Apply("yard:1");
    r.Apply("domain:1");
    r.Apply("pay");
    r.Apply("garden:4");
    int coins = r.Current.Get(Resource.Coin);
    r.Apply("pay");
    Check(r.Current.Get(Resource.Coin) == coins - 4 &&
        r.Choices().Select(c => c.id).SequenceEqual(new[] { "domain:0", "domain:2", "skip" }),
        "the paid garden and the training yard share the same per-column limits");
    r.Apply("domain:0");
    Drain(r);
    r.State.tasks.Add(Catalog.Do("tile-color"));
    Check(r.Choices().Where(c => c.id.StartsWith("domain:")).Select(c => c.id).SequenceEqual(new[] { "domain:2" }),
        "a third icon can select the last unused column");
    r.Apply("domain:2");
    Drain(r);
    r.State.tasks.Add(Catalog.Pay(Resource.Coin, 4, Catalog.Do("domain")));
    Check(r.Choices().Select(c => c.id).SequenceEqual(new[] { "skip" }),
        "the payment is unavailable after all three columns have granted their icon reward");
    coins = r.Current.Get(Resource.Coin);
    r.Apply("skip");
    Check(r.Current.Get(Resource.Coin) == coins, "skipping the unavailable reward spends no coins");
    r.State.tasks.Add(new Effect("order", 1, 0, Catalog.Do("tile-color"), Catalog.Do("well")));
    Check(r.Choices().Select(c => c.id).SequenceEqual(new[] { "skip-effect:0", "effect:1" }),
        "the legacy name for a spent icon reward does not block other ordered effects");
}
{
    var r = Ready(3);
    int player = r.State.active;
    r.State.rooms[0] = 113;
    r.State.roomColors[0] = r.State.roomColors[2] = 0;
    r.State.roomColors[1] = 1;
    r.State.gardens[0] = 1; // Activates a castle row of any color.
    r.Current.resources = new[] { 7, 0, 0, 20, 1, 0, 0 };
    var die = r.Ends().Last(d => d.color == 0);
    r.Apply($"place:{die.id}:0");
    r.Apply("card-row:0");
    Check(r.Current.Get(Resource.Iron) == 2, "the first castle activation grants its printed reward");
    r.Apply("card-row:2");
    r.Apply("garden:0");
    r.Apply("tile:0:0");
    Check(r.Current.Get(Resource.Iron) == 4 && r.State.active == player && r.Choices().Any(c => c.id == "confirm"),
        "a linked effect can activate the same castle row again before the turn ends");
}
foreach (int color in new[] { 0, 1, 2 })
for (int deployed = 0; deployed <= 5; deployed++)
{
    var rules = Ready();
    var player = rules.Current;
    player.actionCard = 301;
    player.resources = new[] { 0, 0, 0, 20, 0, 0, 0 };
    player.lantern = new List<Effect> { Catalog.Gain(Resource.Point) };
    for (int i = 0; i < deployed; i++)
    {
        if (color == 0) player.courtiers[i] = 0;
        else if (color == 1) player.gardeners[i] = i;
        else player.warriors[i] = 0;
    }
    var die = rules.Ends().Last(d => d.color == color);
    var space = rules.State.spaces[8 + rules.State.active * 3 + color];
    int expectedCoins = 20 + rules.Difference(die, space) + (color == 0 && deployed >= 3 || color == 1 && deployed == 5 ? 2 : 0);
    int expectedSeals = color == 0 && deployed == 5 || color == 2 && deployed >= 3 ? 1 : 0;
    int expectedPoints = color == 1 && deployed >= 3 || color == 2 && deployed == 5 ? 1 : 0;
    rules.Apply($"place:{die.id}:{space.id}");
    Check(player.resources[color] == new[] { 1, 2, 3, 3, 4, 4 }[deployed] &&
        player.Get(Resource.Coin) == expectedCoins && player.Get(Resource.Seal) == expectedSeals && player.Get(Resource.Point) == expectedPoints &&
        rules.State.tasks.Single().kind == "courtier", $"domain row {color} with {deployed} deployed pays its visible icons before the card action");
}
foreach (int face in new[] { 3, 4, 5, 6 })
{
    var r = Ready();
    r.State.yards[1] = face;
    r.State.rooms = new[] { 101, 102, 103, 201, 207 };
    r.State.roomColors = new[] { 2, 2, 0, 0, 1, 2, 1, 2, 1, 1, 0, 0, 2 };
    r.Current.resources[(int)Resource.Iron] = 3;
    r.Current.resources[(int)Resource.Seal] = 1;
    r.State.tasks.Add(Catalog.Do("warrior"));
    r.Apply("yard:1");
    var choices = r.Choices().Where(c => c.id != "skip" && !c.id.StartsWith("trade:")).ToArray();
    Check(choices.All(c => c.id.StartsWith("tile:")) && choices.Length == (face == 6 ? 13 : face == 4 ? 5 : 4),
        "die faces offer only matching castle rows, and the any-color face excludes the well");
    if (face == 4)
    {
        Check(choices.Select(c => c.id).SequenceEqual(new[] { "tile:0:0", "tile:0:1", "tile:1:2", "tile:2:1", "tile:4:1" }),
            "white die can select a matching dark row or either of two matching rows from the same card");
        r.Apply("tile:1:2");
        Check(r.Current.Get(Resource.Iron) == 2 && r.State.tasks.Count == 0, "only the selected white die row resolves");
    }
}
{
    var r = Ready();
    var s = r.State;
    r.Current.resources[(int)Resource.Influence] = 14;
    s.players[1 - s.active].resources[(int)Resource.Influence] = 20;
    r.Current.resources[(int)Resource.Seal] = 3;
    s.tasks.Add(new Effect("influence", 1));
    var restored = new Rules(s);
    Check(restored.Current.Get(Resource.Influence) == 14 && restored.Scores().Single(x => x.player != s.active).influence == 15,
        "a loaded game retains the third checkpoint and the final score");
    restored.Apply("cross");
    Check(restored.Current.Get(Resource.Influence) == 15 && restored.Current.Get(Resource.Seal) == 0 &&
        restored.Scores().Single(x => x.player == s.active).influence == 10,
        "paying three seals at the printed checkpoint reaches the first winter space");
}
{
    var r=Ready();var p=r.Current;var s=r.State;
    p.resources=new[]{7,6,2,8,2,11,Rules.LastInfluenceSpace};p.courtiers=new[]{0,1,4,6,-1};p.warriors=new[]{0,1,2,-1,-1};p.gardeners=new[]{0,-1,-1,-1,-1};
    var score=r.Scores().First(x=>x.player==s.active);
    Check(score.resources==5,"coins and seals combined; resource thresholds");
    Check(score.castle==20 && score.warrior==12,"castle excludes gate from warrior multiplier");
    Check(score.influence==15,"influence end track");
    Check(score.total==11+5+20+12+15+Catalog.GardenPoints[s.gardens[0]-1],"score sum");
}

PositionStageChecks.Run(Check);

// Exercise chained optional choices and end-round transitions across complete seeded games.
int games=0, commands=0;
foreach(int count in new[]{2,3,4}) for(int seed=1;seed<=80;seed++)
{
    var r=Ready(count,seed);var rng=new Random(seed*31+count);int confirmed=0;
    for(int step=0;r.State.phase!=Phase.Finished && step<1500;step++)
    {
        var choices=r.Choices();Check(choices.Count>0,$"always a legal continuation: n={count} seed={seed} round={r.State.round} turn={r.State.turn} phase={r.State.phase} placed={r.State.placed} task={r.State.tasks.FirstOrDefault()?.kind}");
        var confirm=choices.FirstOrDefault(x=>x.id=="confirm");
        var actionable=choices.Where(x=>!x.id.StartsWith("trade") && x.id!="skip" && x.id!="stop").ToArray();
        Choice chosen;
        if(confirm!=null) {chosen=confirm;if(r.State.phase==Phase.Playing) confirmed++;}
        else if(rng.Next(5)==0 && choices.Any(x=>x.id=="skip" || x.id=="stop")) chosen=choices.First(x=>x.id=="skip" || x.id=="stop");
        else chosen=actionable.Length>0?actionable[rng.Next(actionable.Length)]:choices[0];
        int previousPlayer=r.State.active,previousRound=r.State.round,previousTurn=r.State.turn;var previousPhase=r.State.phase;
        r.Apply(chosen.id);commands++;
        if(chosen.id!="confirm") Check(r.State.active==previousPlayer && r.State.round==previousRound && r.State.turn==previousTurn && r.State.phase==previousPhase,
            "only explicit confirmation can change player, phase, round or turn");
    }
    Check(r.State.phase==Phase.Finished,"seeded match finishes");
    Check(confirmed==count*9,"exactly nine turns per player");
    Check(r.State.bridge.Count==3,$"three dice remain at end: n={count} seed={seed} remaining={r.State.bridge.Count} turns={confirmed}");
    Check(r.Choices().Count==0,"finished is read only");
    Check(r.Scores().Select(x=>x.total).SequenceEqual(r.Scores().Select(x=>x.total).OrderByDescending(x=>x)),"scores ranked");games++;
}
Console.WriteLine($"PASS: {assertions} assertions; {games} complete matches; {commands} commands.");
