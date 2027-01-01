// A mod that works in co-op. Read README.md next to it: each block below is one rule.
using System.Collections.Generic;
using System.Linq;
using Multiplayer.API;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace CoopExample
{
    // Registration: once, at startup. Without a co-op mod MP.enabled is false and nothing here changes.
    [StaticConstructorOnStartup]
    static class CoopSetup
    {
        static CoopSetup()
        {
            if (!MP.enabled) return;
            MP.RegisterAll();   // finds [SyncMethod] and [SyncWorker] in this assembly
            MP.RegisterSyncField(typeof(ExampleState), nameof(ExampleState.amount));
        }
    }

    // Shared state lives in the game and is saved, never in a static field of the window:
    // a player who joins gets it from the save.
    public class ExampleState : GameComponent
    {
        public int amount = 75;
        public ExampleState(Game game) { }
        public override void ExposeData() => Scribe_Values.Look(ref amount, "amount", 75);
        public static ExampleState Get => Current.Game.GetComponent<ExampleState>();
    }

    // Everything that changes the game. The window only calls these.
    static class Actions
    {
        // In co-op a click sends the call; every player's computer then runs it at the same tick.
        // Rand (never System.Random or UnityEngine.Random) gives everyone the same number here.
        [SyncMethod]
        public static void Drop(Map map, ThingDef def, int count)
        {
            var thing = ThingMaker.MakeThing(def);
            thing.stackCount = Mathf.Clamp(count, 1, def.stackLimit);
            var cell = CellFinder.RandomClosewalkCellNear(map.Center, map, 8);
            GenPlace.TryPlaceThing(thing, cell, map, ThingPlaceMode.Near);
            // IsExecutingSyncCommandIssuedBySelf: messages only for the player who pressed the button.
            if (!MP.IsInMultiplayer || MP.IsExecutingSyncCommandIssuedBySelf)
                Messages.Message(thing.LabelCap, thing, MessageTypeDefOf.TaskCompletion, false);
        }

        // An argument of your own class needs to say how it travels (see Order.Sync below).
        [SyncMethod]
        public static void Send(Order order) => Drop(order.map, order.def, order.count);

        [SyncWorker]
        static void SyncOrder(SyncWorker sync, ref Order order)
        {
            if (order == null) order = new Order();
            sync.Bind(ref order.map);
            sync.Bind(ref order.def);
            sync.Bind(ref order.count);
        }

        // A dialog with choices. The method is replayed for everyone, the choice is synchronized.
        [SyncDialogNodeTree]
        public static void OpenGiftDialog(Map map)
        {
            var node = new DiaNode("CoopExample.DialogText".Translate());
            node.options.Add(new DiaOption("CoopExample.Take".Translate()) { action = () => Drop(map, ThingDefOf.Gold, 20), resolveTree = true });
            node.options.Add(new DiaOption("CoopExample.Refuse".Translate()) { resolveTree = true });
            Find.WindowStack.Add(new Dialog_NodeTree(node));
        }

        [SyncMethod]
        public static void GetLetter(Map map)
        {
            var letter = (OfferLetter)LetterMaker.MakeLetter(DefDatabase<LetterDef>.GetNamed("CoopExample_Offer"));
            letter.Label = "CoopExample.DialogText".Translate();
            letter.Text = "CoopExample.LetterText".Translate();
            letter.map = map;
            letter.StartTimeout(GenDate.TicksPerHour * 2);
            Find.LetterStack.ReceiveLetter(letter);
        }

        // ---- the session ----

        [SyncMethod]
        public static void OpenVote(Map map)
        {
            if (MP.IsInMultiplayer) MP.GetGlobalSessionManager().GetOrAddSession(new VoteSession(map));
        }

        [SyncMethod]
        public static void VoteYes(VoteSession vote)
        {
            // Count what the command brought. Do not use MP.PlayerName here: it is each computer's own name.
            vote.yes++;
        }

        [SyncMethod]
        public static void FinishVote(VoteSession vote)
        {
            if (vote.yes > 0) Drop(vote.targetMap, ThingDefOf.Silver, 500);
            MP.GetGlobalSessionManager().RemoveSession(vote);
        }
    }

    public class Order
    {
        public Map map;
        public ThingDef def;
        public int count;
    }

    // A letter with a choice. When it runs out, co-op takes the registered default instead of opening it.
    public class OfferLetter : ChoiceLetter
    {
        public Map map;

        public override IEnumerable<DiaOption> Choices
        {
            get
            {
                yield return new DiaOption("CoopExample.Take".Translate()) { action = () => { Actions.Drop(map, ThingDefOf.Gold, 20); Find.LetterStack.RemoveLetter(this); }, resolveTree = true };
                yield return new DiaOption("CoopExample.Refuse".Translate()) { action = Refuse, resolveTree = true };
                yield return Option_Postpone;
            }
        }

        public void Refuse() => Find.LetterStack.RemoveLetter(this);

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_References.Look(ref map, "map");
        }
    }

    [StaticConstructorOnStartup]
    static class LetterSetup
    {
        static LetterSetup()
        {
            if (MP.enabled) MP.RegisterDefaultLetterChoice(typeof(OfferLetter).GetMethod(nameof(OfferLetter.Refuse)), typeof(OfferLetter));
        }
    }

    // A session: one shared window. Every computer holds it; only synchronized calls change it.
    public class VoteSession : ExposableSession, ISessionWithCreationRestrictions
    {
        public Map targetMap;
        public int yes;

        // The game creates it with this constructor when it loads a save.
        public VoteSession(Map map) : base(map) { targetMap = map; }

        public override Map Map => null;   // a global session
        public bool CanExistWith(Session other) => !(other is VoteSession);
        public override bool IsCurrentlyPausing(Map map) => true;

        public override FloatMenuOption GetBlockingWindowOptions(ColonistBar.Entry entry) =>
            new FloatMenuOption("CoopExample.Vote".Translate(), () => Find.WindowStack.Add(new VoteWindow(this)));

        public override void ExposeData()
        {
            base.ExposeData();   // saves the session's id
            Scribe_References.Look(ref targetMap, "map");
            Scribe_Values.Look(ref yes, "yes");
        }
    }

    // The window is each player's own: it reads the session and calls synchronized methods.
    public class VoteWindow : Window
    {
        readonly VoteSession vote;
        public VoteWindow(VoteSession vote) { this.vote = vote; doCloseX = true; preventCameraMotion = false; }
        public override Vector2 InitialSize => new Vector2(420f, 180f);

        public override void DoWindowContents(Rect rect)
        {
            if (!MP.GetGlobalSessionManager().AllSessions.Contains(vote)) { Close(); return; }
            Widgets.Label(new Rect(0f, 0f, rect.width, 40f), "CoopExample.VoteTitle".Translate(vote.yes));
            if (Widgets.ButtonText(new Rect(0f, 50f, rect.width, 32f), "CoopExample.Yes".Translate())) Actions.VoteYes(vote);
            if (Widgets.ButtonText(new Rect(0f, 90f, rect.width, 32f), "CoopExample.Finish".Translate())) Actions.FinishVote(vote);
        }
    }

    public class ExampleTab : MainTabWindow
    {
        public override Vector2 RequestedTabSize => new Vector2(520f, 340f);

        public override void DoWindowContents(Rect rect)
        {
            var map = Find.CurrentMap;   // read it here and pass it: inside a synchronized call it may differ
            if (map == null) return;
            var state = ExampleState.Get;
            var list = new Listing_Standard();
            list.Begin(rect);
            if (list.ButtonText("CoopExample.Drop".Translate())) Actions.Drop(map, ThingDefOf.Steel, state.amount);
            if (list.ButtonText("CoopExample.Choose".Translate()))
                Find.WindowStack.Add(new FloatMenu(new[] { ThingDefOf.WoodLog, ThingDefOf.Silver, ThingDefOf.MedicineIndustrial }
                    // The menu itself is this player's; the choice calls a synchronized method.
                    .Select(def => new FloatMenuOption(def.LabelCap, () => Actions.Drop(map, def, state.amount))).ToList()));

            // A slider writes a field while the window is drawn: watch it between WatchBegin and WatchEnd.
            list.Label("CoopExample.Amount".Translate(state.amount));
            if (MP.IsInMultiplayer)
            {
                MP.WatchBegin();
                MP.Watch(state, nameof(ExampleState.amount));
            }
            state.amount = (int)list.Slider(state.amount, 1f, 75f);
            if (MP.IsInMultiplayer) MP.WatchEnd();

            if (list.ButtonText("CoopExample.Order".Translate())) Actions.Send(new Order { map = map, def = ThingDefOf.Steel, count = state.amount });
            if (list.ButtonText("CoopExample.Dialog".Translate())) Actions.OpenGiftDialog(map);
            if (list.ButtonText("CoopExample.Letter".Translate())) Actions.GetLetter(map);
            if (MP.IsInMultiplayer && list.ButtonText("CoopExample.Vote".Translate())) Actions.OpenVote(map);
            list.End();
        }
    }
}
