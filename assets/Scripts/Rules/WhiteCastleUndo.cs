using System.Collections.Generic;
using System.Linq;

namespace WhiteCastle
{
    // Derive undo limits from persisted snapshots, including recordings made before
    // these limits existed. No labels, transient UI state or extra save fields are needed.
    public static class UndoPolicy
    {
        public static bool SameTurn(State before,State after)
        {
            return before.phase==after.phase && before.round==after.round && before.turn==after.turn &&
                before.active==after.active && before.draftIndex==after.draftIndex;
        }
        public static bool RevealsInformation(State before,State after)
        {
            return after.stewardDeck.Count<before.stewardDeck.Count || after.diplomatDeck.Count<before.diplomatDeck.Count ||
                after.rooms.Where((card, room) => card != 0 && card != before.rooms[room]).Any() ||
                before.random!=after.random || before.nextDie!=after.nextDie;
        }
        public static int StepTarget(IReadOnlyList<State> states)
        {
            int last=states.Count-1;
            if(last<1 || !SameTurn(states[last-1],states[last]) || RevealsInformation(states[last-1],states[last])) return -1;
            return last-1;
        }
        public static int TurnTarget(IReadOnlyList<State> states)
        {
            int last=states.Count-1;if(last<1) return -1;
            int start=last;
            while(start>0 && SameTurn(states[start-1],states[start])) start--;
            if(start<last) return start;
            // At a fresh handoff, cancel the previous complete turn, including its confirmation.
            int previous=start-1;
            while(previous>0 && SameTurn(states[previous-1],states[previous])) previous--;
            return previous;
        }
    }
}
