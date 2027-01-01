using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RimCoop {
/// <summary>
/// Windows the game itself opens and the choices players make in them: letters with choices (join
/// requests, quests, ransom, visitors), dialogs started by the simulation (incident offers, faction
/// comms), dismissing letters, accepting and dismissing quests, naming the colony, settlements,
/// gravships and pawns, and trading.
///
/// A dialog the simulation opens appears on every peer at the same tick, so peers number them alike;
/// a choice names the dialog by that number (or the letter by its ID) and the path of options the
/// player took, and every peer runs the same option's action at the same tick. Trade and comms
/// windows only open for the player who sent the negotiator. Windows the game opens by itself
/// (incident offers, naming) become entries of the decisions panel on every peer (NativeDecisions.cs).
/// </summary>
internal static class DialogSync {
 internal enum Op { LetterChoice = 0, TreeChoice = 1, LetterRemove = 2, QuestAccept = 3, Name = 4, PawnName = 5, Trade = 6, QuestDismiss = 7, Presence = AuthorityPolicy.DialogPresence, LoadTransporters = 9, FormCaravan = 10, CaravanPath = 11, SplitCaravan = 12, Call = 13, Ritual = 14, PsychicRitual = 15, Permit = 16, Bill = 17, Job = 18, PawnPolicy = 19, WorldOption = 20, Blob = 21, EnterPortal = 22, Chat = AuthorityPolicy.DialogChat, Ping = AuthorityPolicy.DialogPing, GravLaunch = 25, GravMove = 26, GravLand = 27, GravAbort = 28, Mod = 29, TradeCounts = 30, TradeClose = 31, LaunchTransporters = 33, CaravanCamp = 34, BoxAnswer = 35, Squad = AuthorityPolicy.DialogSquad, Qa = 99 }

 sealed class RefEq<T> : IEqualityComparer<T> where T : class { public bool Equals(T a, T b) => ReferenceEquals(a, b); public int GetHashCode(T o) => RuntimeHelpers.GetHashCode(o); }

 // Dialogs opened inside the shared simulation, numbered in opening order (equal on every peer).
 sealed class SimDialog { public Dialog_NodeTree Dialog = null!; public DiaNode Root = null!; public bool Resolved; }
 /// <summary>The session ended: nothing keeps the old game's dialogs.</summary>
 internal static void Release() { simDialogs.Clear(); letterDialogs.Clear(); paths.Clear(); HiddenLetters.Clear(); SimBoxes.Release(); }

 static readonly Dictionary<int, SimDialog> simDialogs = new Dictionary<int, SimDialog>();
 static readonly Dictionary<Dialog_NodeTree, int> simIds = new Dictionary<Dialog_NodeTree, int>(new RefEq<Dialog_NodeTree>());
 static int simSeq;
 static Game? simGame;

 // Letter dialogs this player opened, and the options taken so far in every tracked dialog.
 internal static Letter? OpeningLetter;
 /// <summary>Letters this player dismissed: hidden from their letter stack only, the others keep theirs.</summary>
 internal static readonly HashSet<int> HiddenLetters = new HashSet<int>();
 static readonly Dictionary<Dialog_NodeTree, int> letterDialogs = new Dictionary<Dialog_NodeTree, int>(new RefEq<Dialog_NodeTree>());
 static readonly Dictionary<Dialog_NodeTree, List<int>> paths = new Dictionary<Dialog_NodeTree, List<int>>(new RefEq<Dialog_NodeTree>());

 static void CheckGame() {
  if (ReferenceEquals(simGame, Current.Game)) return;
  simGame = Current.Game; simSeq = 0; simDialogs.Clear(); simIds.Clear(); letterDialogs.Clear(); paths.Clear(); HiddenLetters.Clear();
 }

 internal static bool Active => EditWatch.Active;

 // ---- which player sees a window the simulation opens ----

 internal static readonly AccessTools.FieldRef<Dialog_NodeTree, DiaNode> curNode = AccessTools.FieldRefAccess<Dialog_NodeTree, DiaNode>("curNode");
 static readonly AccessTools.FieldRef<Dialog_Negotiation, Pawn> negotiator = AccessTools.FieldRefAccess<Dialog_Negotiation, Pawn>("negotiator");
 static readonly AccessTools.FieldRef<Dialog_Negotiation, ICommunicable> commTarget = AccessTools.FieldRefAccess<Dialog_Negotiation, ICommunicable>("commTarget");
 static readonly AccessTools.FieldRef<DiaOption, string> optionText = AccessTools.FieldRefAccess<DiaOption, string>("text");

 /// <summary>WindowStack.Add inside the shared simulation. Returns false when this player must not see the window.</summary>
 internal static bool OnSimWindow(Window window) {
  // Host's alone (HostOnlyWindows.AddSolo): the guests never get this far with it.
  if (HostOnlyWindows.IsSolo(window)) return true;
  CheckGame();
  // Windows that a command opens are for the player who sent the command.
  bool commanded = Session.CurrentCommandScope != null;
  bool forIssuer = !commanded || Session.IsLocalScope(Session.CurrentCommandScope!);
  if (window is Dialog_NodeTree tree) {
   int id = ++simSeq;
   simDialogs[id] = new SimDialog { Dialog = tree, Root = curNode(tree) };
   simIds[tree] = id;
   if (tree is Dialog_Negotiation n) return Session.IsLocalCommander(negotiator(n));
   if (commanded) return forIssuer;
   // Opened by the game itself: a decision for the colony, shown in every player's panel.
   Decisions.AddPending(tree, "sim:" + id, TreeLabel(tree));
   return false;
  }
  // The trade window is shared: every player sees it, the one who started the trade accepts (SharedTrade).
  if (window is Dialog_Trade trade) { SharedTrade.Opened(commanded ? Session.CurrentCommandScope : null, trade); return true; }
  if (SimBoxes.Handles(window)) return SimBoxes.OnSimWindow(window);
  if (commanded) return forIssuer;
  // A pawn came to the styling station: the window is for the player who sent it there.
  if (window is Dialog_StylingStation styling) return Session.IsLocalCommander(StylingPreviewPatch.PawnOf(styling));
  if (window is Dialog_GiveName give) { Decisions.AddPending(give, "name:" + give.GetType().FullName, NameLabel(give)); return false; }
  if (window is Dialog_NamePawn namePawn) {
   var pawn = PawnNamePatch.PawnOf(namePawn);
   Decisions.AddPending(namePawn, "pawnname:" + (pawn?.thingIDNumber ?? 0), "Name " + (pawn?.LabelShortCap ?? "a pawn"));
   return false;
  }
  return true;
 }

 internal static void OnLocalWindow(Window window) {
  CheckGame();
  if (OpeningLetter != null && window is Dialog_NodeTree tree) letterDialogs[tree] = OpeningLetter.ID;
 }

 static readonly AccessTools.FieldRef<Dialog_NodeTree, string>? treeTitle = AccessTools.Field(typeof(Dialog_NodeTree), "title") != null ? AccessTools.FieldRefAccess<Dialog_NodeTree, string>("title") : null;

 static string TreeLabel(Dialog_NodeTree tree) {
  string title = treeTitle?.Invoke(tree) ?? "";
  if (title.NullOrEmpty()) title = curNode(tree)?.text.ToString() ?? "";
  title = title.StripTags().Replace('\n', ' ').Trim();
  return title.Length == 0 ? "A decision" : title.Length > 70 ? title.Substring(0, 70) + "…" : title;
 }

 static string NameLabel(Dialog_GiveName dialog) => dialog switch {
  Dialog_NamePlayerFaction _ => "Name the colony",
  Dialog_NamePlayerSettlement _ => "Name the settlement",
  Dialog_NamePlayerFactionAndSettlement _ => "Name the colony and settlement",
  _ => "Give a name",
 };

 /// <summary>The key other players know this window by (presence), or null when it is not shared.</summary>
 internal static string? KeyOf(Window window, out string label) {
  CheckGame();
  label = "";
  var pending = Decisions.PendingFor(window);
  if (pending != null) { label = pending.Label; return pending.Key; }
  switch (window) {
   case Dialog_NodeTree tree when letterDialogs.TryGetValue(tree, out int letter): {
    var l = FindLetter(letter);
    label = l != null ? l.Label.ToString().StripTags() : "a letter";
    return "letter:" + letter;
   }
   case Dialog_Negotiation n when simIds.TryGetValue(n, out int nid): label = "talking with " + (commTarget(n)?.GetCallLabel() ?? "another faction"); return "sim:" + nid;
   case Dialog_NodeTree tree when simIds.TryGetValue(tree, out int id): label = TreeLabel(tree); return "sim:" + id;
   case Dialog_Trade _: {
    var trader = TradeSession.trader;
    label = "trading with " + (trader?.TraderName ?? "a trader");
    return "trade:" + (trader != null ? TradeSync.TraderAddress(trader) ?? "?" : "?");
   }
   default: return null;
  }
 }

 /// <summary>
 /// A copy of the window another player is answering, on this player's screen: the game's dialog (every
 /// peer has its own, unseen) to watch, the shared trade window again, or the same letter. False when there
 /// is nothing to show.
 /// </summary>
 internal static bool ShowAnswering(string key, string player) {
  CheckGame();
  if (key.StartsWith("sim:", StringComparison.Ordinal) && int.TryParse(key.Substring(4), out int id) && simDialogs.TryGetValue(id, out var d) && !d.Resolved) {
   if (Find.WindowStack.IsOpen(d.Dialog)) return true;
   foreach (var w in Find.WindowStack.Windows.OfType<Dialog_WatchDecision>().ToList()) w.Close(false);
   Find.WindowStack.Add(new Dialog_WatchDecision(d.Dialog, key, player));
   return true;
  }
  if (key.StartsWith("trade:", StringComparison.Ordinal)) {
   var trade = SharedTrade.Window;
   if (trade == null || !TradeSession.Active) return false;
   if (!Find.WindowStack.IsOpen(trade)) Find.WindowStack.Add(trade);
   return true;
  }
  if (key.StartsWith("letter:", StringComparison.Ordinal) && int.TryParse(key.Substring(7), out int letterId)) {
   var letter = FindLetter(letterId);
   if (letter == null) return false;
   letter.OpenLetter();
   return true;
  }
  return false;
 }

 internal static bool SimDialogOpenable(string key) =>
  int.TryParse(key.Substring(4), out int id) && simDialogs.TryGetValue(id, out var d) && !d.Resolved;

 internal static void SubmitSquad(string kind, int pawn, string player, int team) => Session.SubmitLockstep(ActionKind.Dialog, pawn, value: (int)Op.Squad, def: Decisions.PlayerName, stuff: kind, target: team, mapId: Session.LockstepMapId(), option: player);
 internal static void SubmitPresence(string text) => Submit(Op.Presence, 0, text, def: Decisions.PlayerName);
#if RIMCOOP_QA
 internal static void SubmitQa(string what) => Submit(Op.Qa, 0, what, def: Decisions.PlayerName);
#endif

 /// <summary>Tells the other players what this player's choice was.</summary>
 /// <param name="key">Keyed text "RimCoop.&lt;key&gt;" with {0} = the player, {1} and {2} = details.</param>
 static void Tell(Intent c, string key, string a, string b = "") {
  if (Session.IsLocalScope(c.Scope)) return;
  Session.Inform(("RimCoop." + key).Translate(Decisions.NameOf(c.Scope, CoopUi.T("AnotherPlayer")), a, b));
 }

 // ---- choosing an option ----

 internal static bool TryChoice(DiaOption option, Dialog_NodeTree? dialog, out Action? suppressed) {
  suppressed = null;
  if (dialog == null || !Active) return false;
  CheckGame();
  Op op; int id;
  if (letterDialogs.TryGetValue(dialog, out id)) op = Op.LetterChoice;
  else if (simIds.TryGetValue(dialog, out id)) op = Op.TreeChoice;
  else return false;
  // These run for the chooser alone: replayed, "main menu" threw every player out of the game, and
  // "new wanderers" made pawns on one machine only (the window is the host's, HostOnlyWindows).
  if (option.action != null && LeavesSharedGame(option.action)) return false;
  int index = curNode(dialog)?.options.IndexOf(option) ?? -1;
  if (index < 0) return false;
  // Just looking: "Close" on a letter, or the lone "OK" of an information window. It closes this
  // player's window only; the letter or the entry in the decisions panel stays for the others.
  if (IsPlainClose(option, op, dialog)) {
   suppressed = option.action;
   if (op == Op.TreeChoice) Decisions.Forget(dialog);
   return true;
  }
  if (!paths.TryGetValue(dialog, out var path)) paths[dialog] = path = new List<int>();
  // Every action is replayed; its camera jumps, selections and windows only happen for this player
  // (UiForIssuerPatch), so "accept and look" options work for everyone.
  // Options without an action that end a decision of the colony (an "OK") are sent too, so the
  // decision is answered for everyone.
  if (option.action != null || (op == Op.TreeChoice && option.resolveTree)) {
   Submit(op, id, string.Join(",", path.Concat(new[] { index })), def: Decisions.PlayerName);
   suppressed = option.action;
  }
  if (option.link != null || option.linkLateBind != null) path.Add(index);
  return true;
 }

 static bool IsPlainClose(DiaOption option, Op op, Dialog_NodeTree dialog) {
  if (!option.resolveTree) return false;
  if (op == Op.LetterChoice) {
   // The letter's own "Close" removes it from the stack; the answers (accept, reject) are not this.
   string text = optionText(option) ?? "";
   return option.action != null && (text == "Close".Translate().ToString() || text == "OK".Translate().ToString());
  }
  if (option.action != null || Decisions.PendingFor(dialog) == null) return false;
  var node = curNode(dialog);
  return node != null && node.options.Count == 1 && node.options[0].link == null && node.options[0].linkLateBind == null;
 }

 /// <summary>The options of a lost or finished game: going to the main menu and choosing new wanderers.</summary>
 static bool LeavesSharedGame(Action action) {
  var method = action.Method;
  if (method.DeclaringType == typeof(GenScene) && method.Name == nameof(GenScene.GoToMainMenu)) return true;
  // The same two choices written as lambdas of the game's ending dialog and letter.
  var owner = method.DeclaringType?.DeclaringType ?? method.DeclaringType;
  return owner == typeof(GenGameEnd) || owner == typeof(ChoiceLetter_GameEnded);
 }

 static void Submit(Op op, int id, string option, int pawn = 0, string def = "", string stuff = "", int x = 0) {
  string map = (Find.CurrentMap ?? Find.AnyPlayerHomeMap)?.uniqueID.ToString() ?? "";
  Session.SubmitLockstep(ActionKind.Dialog, pawn, x: x, value: (int)op, def: def, stuff: stuff, target: id, mapId: map, option: option);
 }

 internal static void SubmitChat(string text) => Submit(Op.Chat, 0, text, def: Decisions.PlayerName);
 internal static void SubmitPing(Map map, IntVec3 cell) => Session.SubmitLockstep(ActionKind.Dialog, 0, cell.x, cell.z, value: (int)Op.Ping, def: Decisions.PlayerName, mapId: map.uniqueID.ToString(), option: "");
 internal static void SubmitLetterRemove(Letter letter) => Submit(Op.LetterRemove, letter.ID, "");
 /// <summary>The reward the player chose a moment ago, by quest: it travels with the acceptance.</summary>
 internal static readonly Dictionary<int, string> RewardChoices = new Dictionary<int, string>();
 internal static void SubmitQuestAccept(Quest quest, Pawn? by) {
  RewardChoices.TryGetValue(quest.id, out var reward);
  RewardChoices.Remove(quest.id);
  Submit(Op.QuestAccept, quest.id, reward ?? "", by?.thingIDNumber ?? 0);
 }
 internal static void SubmitQuestDismiss(Quest quest, bool dismissed) => Submit(Op.QuestDismiss, quest.id, dismissed ? "1" : "0");
 /// <param name="decision">The name answers a decision of the colony (the first answer counts).</param>
 internal static void SubmitName(string dialogType, string target, bool second, string name, bool decision) => Submit(Op.Name, second ? 1 : 0, name, def: dialogType, stuff: target, x: decision ? 1 : 0);
 /// <param name="title">The profession typed in the same window ("" the backstory's own), null when it did not change.</param>
 internal static void SubmitPawnName(Pawn pawn, Name name, string? title = null) => Submit(Op.PawnName, pawn.thingIDNumber, EncodeName(name) + (title == null ? "" : "\u001e" + title));

 static string EncodeName(Name name) => name switch {
  NameTriple t => "3\u001f" + t.First + "\u001f" + t.Nick + "\u001f" + t.Last,
  NameSingle s => "1\u001f" + s.Name + "\u001f" + (s.Numerical ? "1" : "0"),
  _ => "",
 };
 static Name? DecodeName(string text) {
  var p = text.Split('\u001f');
  if (p[0] == "3" && p.Length == 4) return new NameTriple(p[1], p[2], p[3]);
  if (p[0] == "1" && p.Length == 3) return new NameSingle(p[1], p[2] == "1");
  return null;
 }

 // ---- replay ----

 internal static string? Apply(Intent c) {
  CheckGame();
  if ((Op)c.Value == Op.LetterChoice || (Op)c.Value == Op.TreeChoice || (Op)c.Value == Op.Presence) Decisions.NoteName(c.Scope, c.Def);
  switch ((Op)c.Value) {
   case Op.LetterChoice: {
    if (!(FindLetter(c.Target) is ChoiceLetter letter)) return "This letter was already answered";
    var root = new DiaNode("") ; root.options.AddRange(letter.Choices);
    var result = Choose(root, c.Option, out bool resolve, out string chosen);
    if (result == null && resolve) {
     foreach (var d in letterDialogs.Where(e => e.Value == c.Target).Select(e => e.Key).ToList()) Finish(d, c);
     Decisions.Resolve("letter:" + c.Target, closeWindow: false);
     Tell(c, "ToldLetter", letter.Label.ToString().StripTags(), chosen);
    }
    return result;
   }
   case Op.TreeChoice: {
    if (!simDialogs.TryGetValue(c.Target, out var sim)) return "This dialog does not exist on this peer";
    if (sim.Resolved) return "This was already answered";
    var result = Choose(sim.Root, c.Option, out bool resolve, out string chosen);
    if (result == null && resolve) {
     sim.Resolved = true;
     Finish(sim.Dialog, c);
     Decisions.Resolve("sim:" + c.Target, closeWindow: false);
     Tell(c, "ToldChose", chosen);
    }
    return result;
   }
   case Op.Presence: return Decisions.ApplyPresence(c);
   case Op.Squad: return Squads.Apply(c);
   case Op.LoadTransporters: return TransferSync.ApplyLoad(c);
   case Op.LaunchTransporters: return TravelOrders.ApplyLaunch(c);
   case Op.CaravanCamp: return TravelOrders.ApplyCamp(c);
   case Op.BoxAnswer: return SimBoxes.Apply(c);
   case Op.FormCaravan: return TransferSync.ApplyCaravan(c);
   case Op.CaravanPath: return CaravanOrders.Apply(c);
   case Op.SplitCaravan: return SplitCaravanSync.Apply(c);
   case Op.Call: return CallSync.Apply(c);
   case Op.Ritual: return RitualSync.Apply(c);
   case Op.PsychicRitual: return PsychicRitualSync.Apply(c);
   case Op.Permit: return PermitSync.Apply(c);
   case Op.Bill: return BillSync.Apply(c);
   case Op.Job: return JobSync.Apply(c);
   case Op.PawnPolicy: return OffMapPolicySync.Apply(c);
   case Op.WorldOption: return WorldMenuSync.Apply(c);
   case Op.Blob: return BlobSync.Apply(c);
   case Op.EnterPortal: return TransferSync.ApplyPortal(c);
   case Op.Chat: return CoopChat.ApplyChat(c);
   case Op.Ping: return CoopChat.ApplyPing(c);
   case Op.GravLaunch: return GravshipSync.ApplyLaunch(c);
   case Op.GravMove: return GravshipSync.ApplyMove(c);
   case Op.GravLand: return GravshipSync.ApplyLand(c);
   case Op.GravAbort: return GravshipSync.ApplyAbort(c);
   case Op.Mod: return ModSupport.Apply(c);
#if RIMCOOP_QA
   case Op.Qa: return QaDialogs.Apply(c);
#endif
   case Op.LetterRemove: {
    var letter = Find.LetterStack.LettersListForReading.FirstOrDefault(l => l.ID == c.Target);
    if (letter == null) return null;
    Find.LetterStack.RemoveLetter(letter);
    foreach (var d in letterDialogs.Where(e => e.Value == c.Target).Select(e => e.Key).ToList()) if (Find.WindowStack.IsOpen(d)) d.Close(false);
    Decisions.Resolve("letter:" + c.Target);
    return null;
   }
   case Op.QuestAccept: {
    var quest = Find.QuestManager.QuestsListForReading.FirstOrDefault(q => q.id == c.Target);
    if (quest == null) return "This quest no longer exists";
    if (quest.State != QuestState.NotYetAccepted) return "This quest was already answered";
    var by = c.Pawn > 0 ? EditAddress.FindThing(c.Pawn) as Pawn : null;
    if (!string.IsNullOrEmpty(c.Option)) {
     var numbers = c.Option.Split(',');
     var parts = quest.PartsListForReading.OfType<QuestPart_Choice>().ToList();
     if (numbers.Length != 2 || !int.TryParse(numbers[0], out int part) || !int.TryParse(numbers[1], out int choice) || part < 0 || part >= parts.Count || choice < 0 || choice >= parts[part].choices.Count) return "This choice is no longer available";
     parts[part].Choose(parts[part].choices[choice]);
    }
    quest.Accept(by);
    return null;
   }
   case Op.Name: {
    if (c.X == 1 && !Decisions.IsPending("name:" + c.Def)) return "This was already named";
    var result = ApplyName(c.Def, c.Stuff, c.Target == 1, c.Option);
    if (result == null) {
     // A two-part naming window (colony and settlement) sends Named and then NamedSecond for one press of OK.
     // The decision is answered only once the last part is in; resolving it on the first part made the second
     // one fail as "already named", left the settlement unnamed and the game offered the naming again.
     if (c.Target == 1 || !HasSecondName(c.Def)) Decisions.Resolve("name:" + c.Def);
     Tell(c, "ToldNamed", c.Option);
    }
    return result;
   }
   case Op.PawnName: {
    if (!(EditAddress.FindThing(c.Target) is Pawn pawn)) return "This pawn no longer exists";
    var typed = c.Option.Split(new[] { '\u001e' }, 2);
    var name = DecodeName(typed[0]);
    if (name == null) return "Invalid name";
    pawn.Name = name;
    if (typed.Length > 1 && pawn.story != null) pawn.story.Title = typed[1];
    // The letter that offers to name a baby goes away for everyone.
    pawn.babyNamingDeadline = -1;
    Decisions.Resolve("pawnname:" + c.Target);
    Tell(c, "ToldNamedPawn", name.ToStringShort);
    return null;
   }
   case Op.Trade: {
    var result = TradeSync.Apply(c);
    // A refused deal keeps the trade open: no parting quest, and the other windows stay. The player who
    // accepted can open theirs again from the decisions panel.
    if (result == null) SharedTrade.ApplyClose(c.Def, c.Pawn);
    return result;
   }
   case Op.TradeCounts: return SharedTrade.ApplyCounts(c);
   case Op.TradeClose: SharedTrade.ApplyClose(c.Def, c.Pawn); return null;
   case Op.QuestDismiss: {
    var quest = Find.QuestManager.QuestsListForReading.FirstOrDefault(q => q.id == c.Target);
    if (quest == null) return "This quest no longer exists";
    quest.dismissed = c.Option == "1";
    return null;
   }
   default: return "Unknown dialog command";
  }
 }

 /// <summary>Someone answered. Their own window closes; the others' stay open to read, without the answer buttons.</summary>
 static void Finish(Dialog_NodeTree dialog, Intent c) {
  if (!Find.WindowStack.IsOpen(dialog)) return;
  if (Session.IsLocalScope(c.Scope)) { dialog.Close(false); return; }
  curNode(dialog)?.options.Clear();
 }

 internal static bool IsResolvedSim(string key) =>
  key.StartsWith("sim:", StringComparison.Ordinal) && int.TryParse(key.Substring(4), out int id) && simDialogs.TryGetValue(id, out var d) && d.Resolved;

 static Letter? FindLetter(int id) =>
  Find.LetterStack.LettersListForReading.FirstOrDefault(l => l.ID == id) ?? Find.Archive.ArchivablesListForReading.OfType<Letter>().FirstOrDefault(l => l.ID == id);

 /// <summary>Follows the recorded options from the root and runs the last one's action.</summary>
 static string? Choose(DiaNode root, string pathText, out bool resolve, out string chosen) {
  resolve = false; chosen = "";
  var path = pathText.Split(',').Select(int.Parse).ToList();
  var node = root;
  for (int i = 0; i < path.Count; i++) {
   if (node == null || path[i] < 0 || path[i] >= node.options.Count) return "The dialog differs on this peer";
   var option = node.options[path[i]];
   if (i == path.Count - 1) {
    if (option.disabled) return string.IsNullOrEmpty(option.disabledReason) ? "This choice is no longer available" : option.disabledReason;
    chosen = optionText(option) ?? "";
    option.action?.Invoke();
    resolve = option.resolveTree;
    return null;
   }
   node = option.link ?? option.linkLateBind?.Invoke();
  }
  return "Empty choice";
 }

 /// <summary>True for naming windows with a second name (Named and NamedSecond both declared by the dialog).</summary>
 static bool HasSecondName(string dialogType) {
  var type = GenTypes.GetTypeInAnyAssembly(dialogType);
  return type != null && AccessTools.DeclaredMethod(type, "NamedSecond") is { IsAbstract: false };
 }

 static string? ApplyName(string dialogType, string target, bool second, string name) {
  var type = GenTypes.GetTypeInAnyAssembly(dialogType);
  if (type == null || !typeof(Dialog_GiveName).IsAssignableFrom(type)) return "Unknown naming";
  object? arg = string.IsNullOrEmpty(target) ? null : EditAddress.Resolve(target);
  Dialog_GiveName dialog;
  try {
   var ctor = type.GetConstructors().FirstOrDefault(k => k.GetParameters().Length == (arg == null ? 0 : 1) && (arg == null || k.GetParameters()[0].ParameterType.IsInstanceOfType(arg)));
   if (ctor == null) return "This naming cannot be replayed";
   dialog = (Dialog_GiveName)ctor.Invoke(arg == null ? new object[0] : new[] { arg });
  } catch (Exception e) { return "Naming failed: " + e.GetBaseException().Message; }
  NamingPatch.Replaying = true;
  try { AccessTools.Method(type, second ? "NamedSecond" : "Named").Invoke(dialog, new object[] { name }); }
  catch (Exception e) { return "Naming failed: " + e.GetBaseException().Message; }
  finally { NamingPatch.Replaying = false; }
  return null;
 }
}

/// <summary>
/// Trade: the player's deal (how many of each thing goes which way) becomes a command when they press
/// accept; every peer sets up the same trade session, sets the same counts and executes it.
/// Tradeables are named by the ID of the first thing in them.
/// </summary>
internal static class TradeSync {
 internal static string KeyOf(Tradeable t) {
  var colony = t.thingsColony.FirstOrDefault(); var trader = t.thingsTrader.FirstOrDefault();
  return colony != null ? "c" + colony.thingIDNumber : trader != null ? "t" + trader.thingIDNumber : "";
 }

 internal static string? TraderAddress(ITrader trader) => trader switch {
  Pawn p => "thing:" + p.thingIDNumber,
  TradeShip ship => ship.Map != null ? "ship:" + ship.Map.uniqueID + ":" + ship.GetUniqueLoadID() : null,
  Settlement s => "wobj:" + s.ID,
  // Traders added by mods (a building, a world object or one of its comps) are named like edited objects.
  _ => ModHooks.TraderAddress?.Invoke(trader) ?? EditAddress.Of(trader),
 };

 internal static ITrader? ResolveTrader(string address) {
  if (address.StartsWith("mod:", StringComparison.Ordinal)) return ModHooks.ResolveTrader?.Invoke(address);
  if (address.StartsWith("ship:", StringComparison.Ordinal)) {
   var rest = address.Substring(5); int c = rest.IndexOf(':');
   var map = Find.Maps.FirstOrDefault(m => m.uniqueID.ToString() == rest.Substring(0, c));
   return map?.passingShipManager.passingShips.OfType<TradeShip>().FirstOrDefault(s => s.GetUniqueLoadID() == rest.Substring(c + 1));
  }
  if (address.StartsWith("wobj:", StringComparison.Ordinal) && int.TryParse(address.Substring(5), out int id))
   return Find.WorldObjects.AllWorldObjects.FirstOrDefault(o => o.ID == id) as ITrader;
  return EditAddress.Resolve(address) as ITrader;
 }

 internal enum Captured { NotCaptured, Sent, Refused }

 /// <summary>TradeDeal.TryExecute from the trade window: sends the deal instead of executing it.</summary>
 internal static Captured Capture() {
  if (!DialogSync.Active || !TradeSession.Active) return Captured.NotCaptured;
  if (!SharedTrade.LocalOwns) { Messages.Message(CoopUi.T("TradeOnlyOwner", SharedTrade.OwnerName), MessageTypeDefOf.RejectInput, false); return Captured.Refused; }
  var trader = TraderAddress(TradeSession.trader);
  var negotiator = TradeSession.playerNegotiator;
  if (trader == null || negotiator == null) { Session.Notify("Trading with this trader is not synchronized in co-op yet"); return Captured.Refused; }
  var counts = TradeSession.deal.AllTradeables.Where(t => !t.IsCurrency && t.CountToTransfer != 0).Select(t => KeyOf(t) + "=" + t.CountToTransfer).Where(s => s[0] != '=').ToList();
  string option = string.Join(";", counts);
  if (option.Length > 7800) { Session.Notify("This trade is too large to synchronize at once; trade fewer kinds of things"); return Captured.Refused; }
  string map = (negotiator.MapHeld ?? Find.CurrentMap)?.uniqueID.ToString() ?? "";
  SharedTrade.Flush();
  SharedTrade.JustAccepted = true;
  Session.SubmitLockstep(ActionKind.Dialog, negotiator.thingIDNumber, value: (int)DialogSync.Op.Trade, def: trader, stuff: TradeSession.giftMode ? "gift" : "", mapId: map, option: option);
  return Captured.Sent;
 }

 internal static string? Apply(Intent c) {
  if (!(EditAddress.FindThing(c.Pawn) is Pawn negotiator)) return "The negotiator is gone";
  var trader = ResolveTrader(c.Def);
  if (trader == null) return "The trader is gone";
  // The local player may be looking at their own trade window: keep their session.
  var keepTrader = TradeSession.trader; var keepNegotiator = TradeSession.playerNegotiator; var keepDeal = TradeSession.deal; bool keepGift = TradeSession.giftMode;
  try {
   ModHooks.TradeCartForget?.Invoke();
   TradeSession.SetupWith(trader, negotiator, c.Stuff == "gift");
   var deal = TradeSession.deal;
   var byKey = deal.AllTradeables.Where(t => !t.IsCurrency).GroupBy(KeyOf).ToDictionary(g => g.Key, g => g.First());
   foreach (var entry in (c.Option ?? "").Split(';')) {
    int eq = entry.IndexOf('=');
    if (eq <= 0) continue;
    if (!byKey.TryGetValue(entry.Substring(0, eq), out var t)) return "A traded item is no longer available";
    int count = int.Parse(entry.Substring(eq + 1));
    if (!t.CanAdjustTo(count).Accepted) return "The trade is no longer possible for " + t.LabelCap;
    t.AdjustTo(count);
   }
   ModHooks.TradeCartCount?.Invoke();
   deal.UpdateCurrencyCount();
   TradeSync.Executing = true;
   try { if (!deal.TryExecute(out bool traded) || !traded) return "The trader refused the deal"; }
   finally { TradeSync.Executing = false; }
   return null;
  } finally {
   TradeSession.trader = keepTrader; TradeSession.playerNegotiator = keepNegotiator; TradeSession.deal = keepDeal; TradeSession.giftMode = keepGift;
   // Back to the cart of this player's own window, if one is open.
   ModHooks.TradeCartForget?.Invoke(); ModHooks.TradeCartCount?.Invoke();
  }
 }

 internal static bool Executing;
}

// ---- patches ----------------------------------------------------------------------------

[HarmonyPatch(typeof(WindowStack), nameof(WindowStack.Add))]
static class DialogWindowPatch {
 [HarmonyPriority(Priority.Low)]
 static bool Prefix(Window window) {
  if (window == null || !Session.LockstepControllingClock) return true;
  if (Session.InSimulation) return DialogSync.OnSimWindow(window);
  DialogSync.OnLocalWindow(window);
  return true;
 }
}

[HarmonyPatch]
static class ChoiceLetterOpenPatch {
 static IEnumerable<MethodBase> TargetMethods() {
  foreach (var t in GenTypes.AllSubclasses(typeof(ChoiceLetter)).Concat(new[] { typeof(ChoiceLetter) })) {
   var m = AccessTools.DeclaredMethod(t, nameof(ChoiceLetter.OpenLetter));
   if (m != null && !m.IsAbstract) yield return m;
  }
 }
 static void Prefix(ChoiceLetter __instance, out Letter? __state) { __state = DialogSync.OpeningLetter; DialogSync.OpeningLetter = __instance; }
 static void Finalizer(Letter? __state) => DialogSync.OpeningLetter = __state;
}

[HarmonyPatch(typeof(DiaOption), "Activate")]
static class DialogChoicePatch {
 static readonly MethodInfo owning = AccessTools.PropertyGetter(typeof(DiaOption), "OwningDialog");
 static void Prefix(DiaOption __instance, out Action? __state) {
  __state = null;
  if (!DialogSync.Active) return;
  var dialog = owning.Invoke(__instance, null) as Dialog_NodeTree;
  if (DialogSync.TryChoice(__instance, dialog, out var suppressed) && suppressed != null) { __state = suppressed; __instance.action = null; }
 }
 static void Finalizer(DiaOption __instance, Action? __state) { if (__state != null) __instance.action = __state; }
}

[HarmonyPatch(typeof(LetterStack), nameof(LetterStack.RemoveLetter))]
static class LetterRemovePatch {
 static bool Prefix(Letter let) {
  if (!DialogSync.Active || let == null) return true;
  // Each player clears their own letters (the stack itself is shared and stays as it is).
  DialogSync.HiddenLetters.Add(let.ID);
  return false;
 }
}

/// <summary>The letter stack draws without the letters this player dismissed.</summary>
[HarmonyPatch(typeof(LetterStack), nameof(LetterStack.LettersOnGUI))]
static class LetterHidePatch {
 static readonly AccessTools.FieldRef<LetterStack, List<Letter>> letters = AccessTools.FieldRefAccess<LetterStack, List<Letter>>("letters");
 static void Prefix(LetterStack __instance, out List<Letter>? __state) {
  __state = null;
  if (DialogSync.HiddenLetters.Count == 0) return;
  var list = letters(__instance);
  if (!list.Any(l => DialogSync.HiddenLetters.Contains(l.ID))) return;
  __state = new List<Letter>(list);
  list.RemoveAll(l => DialogSync.HiddenLetters.Contains(l.ID));
 }
 static void Finalizer(LetterStack __instance, List<Letter>? __state) {
  if (__state == null) return;
  var list = letters(__instance);
  var added = list.Where(l => !__state.Contains(l)).ToList();
  list.Clear(); list.AddRange(__state); list.AddRange(added);
 }
}

/// <summary>The quests tab picks the reward (QuestPart_Choice.Choose removes the other ones) and then accepts. The
/// acceptance is a command, so the choice must travel with it: chosen here alone, every other peer took the first reward.</summary>
[HarmonyPatch(typeof(QuestPart_Choice), nameof(QuestPart_Choice.Choose))]
static class QuestRewardChoicePatch {
 static bool Prefix(QuestPart_Choice __instance, QuestPart_Choice.Choice choice) {
  var quest = __instance.quest;
  if (!DialogSync.Active || quest == null || quest.State != QuestState.NotYetAccepted) return true;
  int part = quest.PartsListForReading.OfType<QuestPart_Choice>().ToList().IndexOf(__instance);
  DialogSync.RewardChoices[quest.id] = part + "," + __instance.choices.IndexOf(choice);
  return false;
 }
}

[HarmonyPatch(typeof(Quest), nameof(Quest.Accept))]
static class QuestAcceptPatch {
 static bool Prefix(Quest __instance, Pawn by) {
  if (!DialogSync.Active) return true;
  DialogSync.SubmitQuestAccept(__instance, by);
  return false;
 }
}

/// <summary>
/// The quests tab writes the "dismissed" flag directly. While it draws, every quest's flag is
/// remembered; a flag the tab changed is put back and sent as a command, so all peers change it at the
/// same tick.
/// </summary>
[HarmonyPatch(typeof(MainTabWindow_Quests), nameof(MainTabWindow_Quests.DoWindowContents))]
static class QuestTabEditPatch {
 static void Prefix(out List<(Quest quest, bool dismissed)>? __state) {
  __state = DialogSync.Active ? Find.QuestManager.QuestsListForReading.Select(q => (q, q.dismissed)).ToList() : null;
 }
 static Exception? Finalizer(List<(Quest quest, bool dismissed)>? __state, Exception? __exception) {
  if (__state != null)
   foreach (var (quest, dismissed) in __state)
    if (quest.dismissed != dismissed) { quest.dismissed = dismissed; DialogSync.SubmitQuestDismiss(quest, !dismissed); }
  return __exception;
 }
}

[HarmonyPatch]
static class NamingPatch {
 internal static bool Replaying;
 static IEnumerable<MethodBase> TargetMethods() {
  foreach (var t in GenTypes.AllSubclasses(typeof(Dialog_GiveName))) {
   foreach (var name in new[] { "Named", "NamedSecond" }) {
    var m = AccessTools.DeclaredMethod(t, name);
    if (m != null && !m.IsAbstract) yield return m;
   }
  }
 }
 static readonly Dictionary<Type, FieldInfo?> targets = new Dictionary<Type, FieldInfo?>();
 static bool Prefix(Dialog_GiveName __instance, MethodBase __originalMethod, string s) {
  if (Replaying || !DialogSync.Active) return true;
  var type = __instance.GetType();
  if (!targets.TryGetValue(type, out var field)) targets[type] = field = AccessTools.GetDeclaredFields(type).FirstOrDefault(f => typeof(WorldObject).IsAssignableFrom(f.FieldType) || typeof(Thing).IsAssignableFrom(f.FieldType));
  object? target = field?.GetValue(__instance);
  string address = target is WorldObject w ? "wobj:" + w.ID : EditAddress.Of(target) ?? "";
  DialogSync.SubmitName(type.FullName, address, __originalMethod.Name == "NamedSecond", s, Decisions.PendingFor(__instance) != null);
  return false;
 }
}

/// <summary>Renaming a pawn: the dialog assigns the name directly; recorded before and after the window draws.</summary>
[HarmonyPatch(typeof(Dialog_NamePawn), nameof(Dialog_NamePawn.DoWindowContents))]
static class PawnNamePatch {
 static readonly AccessTools.FieldRef<Dialog_NamePawn, Pawn> pawn = AccessTools.FieldRefAccess<Dialog_NamePawn, Pawn>("pawn");
 internal static Pawn? PawnOf(Dialog_NamePawn dialog) => pawn(dialog);
 internal sealed class Before { public Name Name = null!; public string? Title; public int Deadline; }
 static void Prefix(Dialog_NamePawn __instance, out Before? __state) {
  __state = null;
  var p = DialogSync.Active ? pawn(__instance) : null;
  if (p?.Name != null) __state = new Before { Name = p.Name, Title = p.story?.title, Deadline = p.babyNamingDeadline };
 }
 static void Finalizer(Dialog_NamePawn __instance, Before? __state) {
  if (__state == null) return;
  var p = pawn(__instance);
  if (p?.Name == null) return;
  bool renamed = !ReferenceEquals(p.Name, __state.Name) && !(p.Name.ToStringFull == __state.Name.ToStringFull && p.Name.GetType() == __state.Name.GetType());
  bool titled = p.story != null && p.story.title != __state.Title;
  // Keeping the name a baby has is an answer too: the letter goes away.
  bool answered = p.babyNamingDeadline != __state.Deadline;
  if (!renamed && !titled && !answered) return;
  var wanted = p.Name;
  string? title = titled ? p.story!.title ?? "" : null;
  p.Name = __state.Name;
  if (p.story != null) p.story.title = __state.Title;
  p.babyNamingDeadline = __state.Deadline;
  DialogSync.SubmitPawnName(p, wanted, title);
 }
}

[HarmonyPatch(typeof(TradeDeal), nameof(TradeDeal.TryExecute))]
static class TradeExecutePatch {
 static bool Prefix(ref bool __result, ref bool actuallyTraded) {
  if (TradeSync.Executing) return true;
  switch (TradeSync.Capture()) {
   case TradeSync.Captured.Sent: __result = true; actuallyTraded = true; return false;
   case TradeSync.Captured.Refused: __result = false; actuallyTraded = false; return false;
   default: return true;
  }
 }
}

/// <summary>
/// A replayed command acts for the player who sent it: camera jumps, world view changes and tab
/// switches it causes are skipped on the other players' machines. Selection is NOT skipped: the game
/// keeps state in it (a zone designator stores its new zone as the selected zone, gizmo replays read
/// the selection), and skipping it made a guest's new zone a null entry in the host's zone list (QA run
/// 20261027-235213). TrySelect is left alone for the same reason.
/// </summary>
[HarmonyPatch]
static class UiForIssuerPatch {
 static IEnumerable<MethodBase> TargetMethods() {
  foreach (var m in AccessTools.GetDeclaredMethods(typeof(CameraJumper)).Where(m => m.IsPublic && (m.Name.StartsWith("TryJump", StringComparison.Ordinal) || m.Name == "TryHideWorld" || m.Name == "TryShowWorld"))) yield return m;
  foreach (var m in AccessTools.GetDeclaredMethods(typeof(MainTabsRoot)).Where(m => m.IsPublic && (m.Name == "SetCurrentTab" || m.Name == "ToggleTab"))) yield return m;
 }
 static bool Prefix() => Session.CurrentCommandScope == null || Session.IsLocalScope(Session.CurrentCommandScope);
}
}
