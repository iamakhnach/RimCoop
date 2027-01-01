using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// Buttons of selected things and pawns (gizmos): forbid, power switch, hold fire, release animals,
/// launch, refuel settings and everything mods add. A click becomes a <see cref="ActionKind.Gizmo"/>
/// command naming the owner and the button; every peer rebuilds the owner's buttons inside the shared
/// simulation and presses the same one.
///
/// Buttons that only open UI (a menu, a targeting cursor, a dialog, a designator, the camera) are
/// pressed locally; the choice the player then makes in a menu opened by the button, or the target
/// picked with its cursor, becomes the command instead (the replay presses the button with the menu
/// and the cursor captured and picks the same option or target).
/// </summary>
internal static class GizmoInput {
 // ---- owners of the gizmos drawn this frame ----
 internal struct Owner { public object Selectable; public string Key; public int Occurrence; }
 sealed class RefEq : IEqualityComparer<Gizmo> { public bool Equals(Gizmo a, Gizmo b) => ReferenceEquals(a, b); public int GetHashCode(Gizmo g) => RuntimeHelpers.GetHashCode(g); }
 static readonly Dictionary<Gizmo, Owner> owners = new Dictionary<Gizmo, Owner>(new RefEq());
 static int ownersFrame = -1;

 /// <summary>Replaces ISelectable.GetGizmos() in the inspect gizmo grid: remembers which object each button belongs to.</summary>
 internal static IEnumerable<Gizmo> Track(ISelectable selectable) {
  if (Time.frameCount != ownersFrame) { owners.Clear(); ownersFrame = Time.frameCount; }
  var list = selectable.GetGizmos().ToList();
  var seen = new Dictionary<string, int>(StringComparer.Ordinal);
  foreach (var g in list) {
   if (!(g is Command c) || g is Designator) continue;
   string key = KeyOf(c);
   seen.TryGetValue(key, out int n); seen[key] = n + 1;
   owners[g] = new Owner { Selectable = selectable, Key = key, Occurrence = n };
  }
  return list;
 }

 /// <summary>Identity of a button that is the same on every peer and in every language: its type and the method its action runs.</summary>
 internal static string KeyOf(Command c) {
  Delegate? action = c is Command_Action a ? a.action : c is Command_Toggle t ? (Delegate?)t.toggleAction : null;
  var m = action?.Method;
  return c.GetType().FullName + (m == null ? "" : "|" + m.DeclaringType?.FullName + "." + m.Name);
 }

 internal static bool TryOwner(Gizmo g, out Owner owner) => owners.TryGetValue(g, out owner) && Time.frameCount - ownersFrame <= 1;

 // ---- what a button does: replay it, press it locally, or refuse ----
 internal enum Kind { Replay, LocalUi, Unsupported }
 static readonly Dictionary<string, Kind> kinds = new Dictionary<string, Kind>(StringComparer.Ordinal);

 /// <summary>A button whose action sends its own command (RimCoop Connector): pressed on this computer only.</summary>
 internal static void ForceLocal(Command c) => kinds[KeyOf(c)] = Kind.LocalUi;

 /// <summary>Buttons of mods, by the method they run, that are pressed like the types above: several cursors or windows
 /// in a row, with the result sent by the mod's own support.</summary>
 internal static readonly HashSet<MethodBase> LocalActions = new HashSet<MethodBase>();

 /// <summary>A button of a mod whose action looks like it only opens UI but changes the game (RimCoop Connector):
 /// pressed by every computer inside the shared simulation.</summary>
 internal static void ForceReplay(MethodInfo action) => kinds[typeof(Command_Action).FullName + "|" + action.DeclaringType?.FullName + "." + action.Name] = Kind.Replay;

 /// <summary>Button types of mods that are never replayed: like the game's ability button, they open a cursor for this
 /// player only, and what they end in is sent by the mod's own support (RimCoop Connector).</summary>
 internal static readonly List<Type> LocalOnly = new List<Type>();

 internal static Kind Classify(Command c) {
  string key = KeyOf(c);
  if (kinds.TryGetValue(key, out var known)) return known;
  var bodies = new List<MethodBase>();
  Delegate? action = c is Command_Action a ? a.action : c is Command_Toggle t ? (Delegate?)t.toggleAction : null;
  if (action != null) bodies.Add(action.Method);
  var own = c.GetType().GetMethod("ProcessInput", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
  if (own != null && own.DeclaringType != typeof(Command) && own.DeclaringType != typeof(Command_Action) && own.DeclaringType != typeof(Command_Toggle)) bodies.Add(own);
  var found = new Found();
  foreach (var body in bodies) Scan(body, 0, found);
  bool ui = found.OnlyUi, selection = found.Selection;
  // The game's own "DEV: Extinguish" / "DEV: Destroy" on any thing end in Thing.Destroy, which deselects the thing:
  // that looks like a UI button to the scan, so the press ran on the presser's copy only (fires vanished only on the
  // host, tick-8400 desync of 4 December). They change the world, so they are always replayed.
  if (action != null && action.Method.DeclaringType == typeof(Thing) && DevGizmos.IsDevLabel(c.defaultLabel)) ui = false;
  // The storage buttons read the selection while they are built (into a list their action uses), not in the action:
  // without it the replay sees one selected building and refuses to link ("select two or more").
  if (action != null && action.Method.DeclaringType?.DeclaringType == typeof(StorageGroupUtility)) selection = true;
  // These finish on this computer (their confirmation too), and the resulting call is the shared order: SharedCalls.
  if (SharedCalls.OwnsButton(c)) { ui = true; selection = false; }
  var kind = ui ? Kind.LocalUi : selection ? Kind.Unsupported : Kind.Replay;
  kinds[key] = kind;
#if RIMCOOP_QA
  Log.Message("[RimCoop QA GIZMO] " + key + " -> " + kind);
#endif
  return kind;
 }

 static readonly Dictionary<MethodBase, bool> uiDelegates = new Dictionary<MethodBase, bool>();

 /// <summary>True when a dialog option's or button's action only drives UI (camera, selection, windows, targeting).</summary>
 internal static bool OpensUi(Delegate action) {
  var m = action.Method;
  if (uiDelegates.TryGetValue(m, out bool known)) return known;
  var found = new Found();
  Scan(m, 0, found);
  return uiDelegates[m] = found.OnlyUi;
 }

 static readonly HashSet<string> UiTypes = new HashSet<string>(StringComparer.Ordinal) {
  "Verse.WindowStack", "RimWorld.Targeter", "Verse.DesignatorManager", "Verse.CameraJumper", "Verse.CameraDriver", "RimWorld.MainTabsRoot", "Verse.FloatMenu", "RimWorld.StorageSettingsClipboard",
  // World-map cursors (pods, shuttles, caravan buttons, the gravship's destination): the picked tile is the command.
  "RimWorld.WorldTargeter", "RimWorld.TilePicker",
 };
 static readonly HashSet<string> SelectionReads = new HashSet<string>(StringComparer.Ordinal) {
  "get_SelectedObjects", "get_SelectedObjectsListForReading", "get_SelectedPawns", "get_SingleSelectedThing", "get_SingleSelectedObject", "get_FirstSelectedObject", "get_NumSelected", "get_SelectedZone",
 };

 /// <summary>What a button's code was found to use.</summary>
 sealed class Found {
  public bool Ui, Selection, Window, Box;
  public readonly HashSet<MethodBase> Seen = new HashSet<MethodBase>();
  /// <summary>UI for this player only: a window that is not a confirmation, a cursor, the camera.</summary>
  public bool OnlyUi => Ui || Window && !Box;
 }

 static void Scan(MethodBase method, int depth, Found found) {
  if (!found.Seen.Add(method)) return;
  foreach (var called in IlCalls.Of(method)) {
   var type = called.DeclaringType;
   string typeName = type?.FullName ?? "";
   // A confirmation or an amount window is not UI alone: what it confirms is shared, and without a reason to ask the
   // button does it at once. The button is replayed and SimBoxes shows the window to the player who pressed it.
   if (SimBoxes.IsBoxType(type)) { found.Box = true; continue; }
   if (typeName == "Verse.WindowStack" && called.Name == "Add") { found.Window = true; continue; }
   if (UiTypes.Contains(typeName) || typeof(Window).IsAssignableFrom(type) && called.IsConstructor) { found.Ui = true; return; }
   if (type == typeof(CompLaunchable) && called.Name == "StartChoosingDestination") { found.Ui = true; return; }
   if (typeName == "RimWorld.Selector") {
    if (SelectionReads.Contains(called.Name)) found.Selection = true;
    // Destroying, despawning or killing something deselects it deep inside the game's code: that is not a button that
    // works on the selection (the "DEV: Extinguish" desync). Only a Deselect the button itself calls is a UI action.
    else if (depth > 0 && called.Name.StartsWith("Deselect", StringComparison.Ordinal)) { }
    else { found.Ui = true; return; }
   }
   // Follow the button's own helpers and lambdas one or two levels deep.
   if (depth < 2 && type != null && !called.IsAbstract && (type == method.DeclaringType || type.IsNested && type.DeclaringType == method.DeclaringType || type.Name.Contains("<") || type.Assembly == method.DeclaringType?.Assembly && type.Namespace == method.DeclaringType?.Namespace && depth == 0))
    Scan(called, depth + 1, found);
   if (found.Ui) return;
  }
 }

 // ---- local press of a UI button: remember what it opened ----
 internal sealed class Context { public string Owner = ""; public string Key = ""; public int Occurrence; public int Button; }
 internal static Context? Local;
 sealed class MenuEq : IEqualityComparer<FloatMenu> { public bool Equals(FloatMenu a, FloatMenu b) => ReferenceEquals(a, b); public int GetHashCode(FloatMenu m) => RuntimeHelpers.GetHashCode(m); }
 internal static readonly Dictionary<FloatMenu, Context> menus = new Dictionary<FloatMenu, Context>(new MenuEq());

 // ---- replay inside the simulation ----
 internal sealed class Replay {
  public int Option = -1; public string OptionLabel = ""; public LocalTargetInfo? Target; public RimWorld.Planet.GlobalTargetInfo? WorldTarget; public bool Used; public FloatMenu? Menu;
  // A button that asks for a cell after the world target (artillery, a warpod): the cell already picked, or what to ask for.
  public LocalTargetInfo? Cell; public bool CellUsed; public TargetingParameters? CellAsked;
  // A menu choice that opens a cursor of its own: what that cursor would accept.
  public TargetingParameters? TargetAsked;
 }
 internal static Replay? Replaying;
 /// <summary>Set while a menu option of a button's menu runs: the cursor it opens is noted instead of being given to
 /// every player.</summary>
 internal static Replay? ChoosingOption;
 /// <summary>Set while a menu option chosen after a world target runs: it may ask for the cell too.</summary>
 internal static Replay? ChoosingAfterWorld;

 internal enum Op { Press = 0, Option = 1, Target = 2, WorldTarget = 3, WorldTargetOption = 4, WorldThenCell = 5, OptionThenTarget = 6 }

 // ---- a world target whose choice opens a menu (pods or a shuttle sent to a settlement) ----
 // The replay captures that menu; the player who picked the target gets a copy of it, and the option
 // they choose is sent as a second command that repeats the target and picks the same option.
 sealed class Relay { public Context Ctx = null!; public string World = ""; public List<(string label, bool disabled)> Options = null!; }
 static readonly List<Relay> relays = new List<Relay>();

 // ---- a cell asked after a world target ----
 // The world target is picked on the map of the world first; only then does the button know which map to aim at. The
 // replay notes that a cell is wanted, the player who picked the target gets the cursor, and the cell is sent as a
 // second command that repeats the first choice and aims there.
 sealed class Aim { public Context Ctx = null!; public string Label = ""; public TargetingParameters Parameters = null!; public RimWorld.Planet.GlobalTargetInfo World; }
 static readonly List<Aim> aims = new List<Aim>();

 static void FlushAims() {
  if (aims.Count == 0) return;
  var aim = aims[aims.Count - 1];
  aims.Clear();
  var map = aim.World.HasWorldObject && aim.World.WorldObject is RimWorld.Planet.MapParent parent ? parent.Map : aim.World.Map ?? Find.Maps.FirstOrDefault(m => m.Tile == aim.World.Tile);
  if (map != null) CameraJumper.TryJump(map.Center, map);
  Find.Targeter.BeginTargeting(aim.Parameters, t => Submit(aim.Ctx, Op.WorldThenCell, label: aim.Label, target: t));
 }

 // ---- a menu choice that opens a cursor ----
 // A button opens a menu (of maps, of kinds) and the chosen line starts aiming: the replay of the choice notes what the
 // cursor would accept, the player who chose gets it, and the target goes back as a second command that repeats the
 // choice with the target ready.
 sealed class Pick { public Context Ctx = null!; public int Option; public string Label = ""; public TargetingParameters Parameters = null!; }
 static readonly List<Pick> picks = new List<Pick>();

 static void FlushPicks() {
  if (picks.Count == 0) return;
  var pick = picks[picks.Count - 1];
  picks.Clear();
  // The choice has already moved this player's camera to where it aims (camera jumps run for the sender).
  Find.Targeter.BeginTargeting(pick.Parameters, t => Submit(pick.Ctx, Op.OptionThenTarget, pick.Option, pick.Label, t));
 }

 /// <summary>Called once per frame outside the simulation.</summary>
 internal static void FlushMenus() {
  FlushAims();
  FlushPicks();
  if (relays.Count == 0) return;
  foreach (var r in relays.ToList()) {
   var options = new List<FloatMenuOption>();
   for (int i = 0; i < r.Options.Count; i++) {
    int index = i; var relay = r;
    options.Add(new FloatMenuOption(r.Options[i].label, r.Options[i].disabled ? null : (Action)(() => Submit(relay.Ctx, Op.WorldTargetOption, index, relay.World + "\u001d" + relay.Options[index].label))));
   }
   // It appears where the player is not pointing (the choice came back from the shared game): keep it open.
   if (options.Count > 0) Find.WindowStack.Add(new FloatMenu(options) { vanishIfMouseDistant = false });
  }
  relays.Clear();
 }

 // ---- buttons that read the whole selection ----
 internal const string SelectionTag = "sel\u001d";
 static readonly AccessTools.FieldRef<Selector, List<object>> selectedRef = AccessTools.FieldRefAccess<Selector, List<object>>("selected");
 // Commands carry at most 8 KB of text, and the button's own name travels beside the selection.
 const int MaxSelectionText = 6500;

 internal static string EncodeSelection() => EncodeSelection(out _);

 /// <summary><paramref name="whole"/>: false when the selection is too large to send and the rest was left out.</summary>
 internal static string EncodeSelection(out bool whole) {
  whole = true;
  var sb = new System.Text.StringBuilder();
  foreach (var o in Find.Selector.SelectedObjectsListForReading) {
   var a = EditAddress.Of(o);
   if (a == null) continue;
   if (sb.Length + a.Length + 1 > MaxSelectionText) { whole = false; break; }
   if (sb.Length > 0) sb.Append('\u001d');
   sb.Append(a);
  }
  return sb.ToString();
 }

 /// <summary>Runs <paramref name="body"/> with the selection replaced by the objects the pressing player had selected.</summary>
 internal static void WithSelection(string encoded, Action body) {
  var list = selectedRef(Find.Selector);
  var saved = list.ToList();
  list.Clear();
  foreach (var a in encoded.Split(new[] { '\u001d' }, StringSplitOptions.RemoveEmptyEntries)) { var o = EditAddress.Resolve(a); if (o != null && !list.Contains(o)) list.Add(o); }
  try { body(); }
  finally { list.Clear(); list.AddRange(saved.Where(o => !(o is Thing t) || !t.Destroyed)); }
 }

 const int ModifierShift = 4;

 internal static void Submit(Context ctx, Op op, int value = 0, string label = "", LocalTargetInfo? target = null) {
  var map = (EditAddress.Resolve(ctx.Owner) as Thing)?.MapHeld ?? (EditAddress.Resolve(ctx.Owner) as Zone)?.Map ?? Find.CurrentMap ?? Find.AnyPlayerHomeMap;
  // The mouse button travels with the Shift and Ctrl held at this moment: a mod may ask for them in what the press,
  // the choice or the target runs, and each computer would otherwise answer from its own keyboard.
  string option = ctx.Key + "\u001f" + ctx.Occurrence + "\u001f" + (ctx.Button | ModSupport.Modifiers() << ModifierShift) + "\u001f" + label;
  // A menu choice or a picked target of a button that acts on every selected object (band nodes tuned together, several
  // trained animals sent to attack): the replay needs the same selection.
  // World targets too: a button that launches every selected pod reads the selection when the tile is picked.
  if ((op == Op.Option || op == Op.Target || op == Op.WorldTarget || op == Op.WorldTargetOption || op == Op.WorldThenCell || op == Op.OptionThenTarget)
      && Find.Selector.NumSelected > 1) {
   string selection = EncodeSelection(out bool whole);
   if (!whole || option.Length + selection.Length > 7800) { Session.Notify("This change is too large to synchronize at once; change fewer items at a time"); return; }
   option += "\u001f" + selection;
  }
  int tx = 0, tz = 0, thing = 0;
  if (target is LocalTargetInfo t) { if (t.HasThing) thing = t.Thing.thingIDNumber; else { tx = t.Cell.x; tz = t.Cell.z; } }
  Session.SubmitLockstep(ActionKind.Gizmo, (int)op, tx, tz, value: value, def: ctx.Owner, target: thing, mapId: map?.uniqueID.ToString() ?? "", option: option);
 }

 internal static Context? ContextFor(Command c, Event ev) {
  if (!TryOwner(c, out var owner)) return null;
  var address = EditAddress.Of(owner.Selectable);
  if (address == null) return null;
  return new Context { Owner = address, Key = owner.Key, Occurrence = owner.Occurrence, Button = ev?.button ?? 0 };
 }

 /// <summary>Executes a <see cref="ActionKind.Gizmo"/> command (inside the shared simulation).</summary>
 internal static string? Apply(Intent c, Map map) {
  if (!(EditAddress.Resolve(c.Def) is ISelectable owner)) return "The button's owner no longer exists";
  var parts = c.Option.Split('\u001f');
  if (parts.Length < 4) return "Invalid button";
  // Buttons are built and pressed with the same selection on every peer: some read it while being
  // built (the growing zone's plant button), and each player has their own selection.
  string selection = (Op)c.Pawn == Op.Press && parts[3].StartsWith(SelectionTag, StringComparison.Ordinal) ? parts[3].Substring(SelectionTag.Length) : parts.Length > 4 ? parts[4] : c.Def;
  string? result = null;
  // A world object builds some buttons (the caravan's "set up camp", split, settle) only while it is the one selected
  // object of the player's world map, and each player has their own world selection: select it for the replay.
  if (owner is RimWorld.Planet.WorldObject worldOwner && Find.WorldSelector != null) {
   var savedWorld = Find.WorldSelector.SelectedObjects.ToList();
   Find.WorldSelector.ClearSelection();
   if (!worldOwner.Destroyed) Find.WorldSelector.Select(worldOwner, false);
   try { WithSelection(selection, () => result = ApplySelected(c, owner, parts)); }
   finally {
    Find.WorldSelector.ClearSelection();
    foreach (var o in savedWorld) if (!o.Destroyed) Find.WorldSelector.Select(o, false);
   }
   return result;
  }
  WithSelection(selection, () => result = ApplySelected(c, owner, parts));
  return result;
 }

 static void Gather(Command command, ISelectable owner, string key, int occurrence) {
  foreach (var other in Find.Selector.SelectedObjectsListForReading.OfType<ISelectable>().ToList()) {
   if (ReferenceEquals(other, owner)) continue;
   try {
    var same = other.GetGizmos().OfType<Command>().Where(g => !(g is Designator) && KeyOf(g) == key).ElementAtOrDefault(occurrence);
    if (same != null && command.GroupsWith(same)) command.InheritInteractionsFrom(same);
   } catch (Exception e) { Log.Warning("[RimCoop] Could not group the buttons of the selected objects: " + e.Message); }
  }
 }

 static string? ApplySelected(Intent c, ISelectable owner, string[] parts) {
  string key = parts[0];
  int occurrence = int.Parse(parts[1]), pressed = int.Parse(parts[2]);
  int button = pressed & ((1 << ModifierShift) - 1), modifiers = pressed >> ModifierShift;
  Command? command = null;
  int n = 0;
  foreach (var g in owner.GetGizmos()) {
   if (!(g is Command cmd) || g is Designator || KeyOf(cmd) != key) continue;
   if (n++ == occurrence) { command = cmd; break; }
  }
  if (command == null) return "This button is no longer available";
  if (command.Disabled) return string.IsNullOrEmpty(command.disabledReason) ? "This button is disabled" : command.disabledReason;
  // With several objects selected the game shows their equal buttons as one, and some gather the other objects into it
  // there (the crop button of growing zones): the replay builds one button, so it gathers them the same way.
  if ((Op)c.Pawn == Op.Option) Gather(command, owner, key, occurrence);
  var replay = new Replay();
  LocalTargetInfo? then = null;
  switch ((Op)c.Pawn) {
   case Op.Option: replay.Option = c.Value; replay.OptionLabel = parts[3]; break;
   case Op.OptionThenTarget:
    replay.Option = c.Value; replay.OptionLabel = parts[3];
    if (c.Target > 0) { var thing = EditAddress.FindThing(c.Target); if (thing == null) return "The target no longer exists"; then = new LocalTargetInfo(thing); }
    else then = new LocalTargetInfo(new IntVec3(c.X, 0, c.Z));
    break;
   case Op.Target:
    if (c.Target > 0) { var thing = EditAddress.FindThing(c.Target); if (thing == null) return "The target no longer exists"; replay.Target = new LocalTargetInfo(thing); }
    else replay.Target = new LocalTargetInfo(new IntVec3(c.X, 0, c.Z));
    break;
   case Op.WorldTarget:
    if (!WorldTargets.TryDecode(parts[3], out var world)) return "The target no longer exists";
    replay.WorldTarget = world;
    break;
   case Op.WorldTargetOption: {
    var wp = parts[3].Split('\u001d');
    if (!WorldTargets.TryDecode(wp[0], out var chosenWorld)) return "The target no longer exists";
    replay.WorldTarget = chosenWorld; replay.Option = c.Value; replay.OptionLabel = wp.Length > 1 ? wp[1] : "";
    break;
   }
   case Op.WorldThenCell: {
    var wp = parts[3].Split('\u001d');
    if (wp.Length != 4 || !WorldTargets.TryDecode(wp[0], out var aimed)) return "The target no longer exists";
    replay.WorldTarget = aimed; replay.Option = int.Parse(wp[2]); replay.OptionLabel = wp[3];
    if (c.Target > 0) { var thing = EditAddress.FindThing(c.Target); if (thing == null) return "The target no longer exists"; replay.Cell = new LocalTargetInfo(thing); }
    else replay.Cell = new LocalTargetInfo(new IntVec3(c.X, 0, c.Z));
    break;
   }
  }
  var op = (Op)c.Pawn;
  // What the player chose first: a world target alone, or an option of the menu that the world target opened.
  var first = op == Op.WorldThenCell ? (Op)int.Parse(parts[3].Split('\u001d')[1]) : op == Op.OptionThenTarget ? Op.Option : op;
  Replaying = replay;
  try {
   var ev = new Event { type = EventType.MouseDown, button = button };
   ModSupport.WithModifiers(modifiers, () => { command.ProcessInput(ev); return true; });
  } finally { Replaying = null; }
  if (first == Op.Option || first == Op.WorldTargetOption) {
   if (first == Op.WorldTargetOption && !replay.Used) return "The button did not ask for a target on this peer";
   if (replay.Menu == null) return "The button's menu did not open on this peer";
   var options = NativeGizmoMenus.Options(replay.Menu);
   if (replay.OptionLabel.StartsWith(NativeGizmoMenus.KeyTag, StringComparison.Ordinal)) {
    int byKey = NativeGizmoMenus.FindByKey(options, replay.OptionLabel.Substring(NativeGizmoMenus.KeyTag.Length));
    if (byKey >= 0) replay.Option = byKey;
    // None or several options do that: the place counts only while the option there still does it.
    else if (replay.Option < 0 || replay.Option >= options.Count || NativeGizmoMenus.OptionKey(options[replay.Option]) != replay.OptionLabel.Substring(NativeGizmoMenus.KeyTag.Length))
     return "The button's menu differs on this peer";
   } else if (replay.OptionLabel.Length > 0 && (replay.Option < 0 || replay.Option >= options.Count || (options[replay.Option].Label ?? "") != replay.OptionLabel)) {
    var named = options.FindAll(o => (o.Label ?? "") == replay.OptionLabel);
    if (named.Count != 1) return "The button's menu differs on this peer";
    replay.Option = options.IndexOf(named[0]);
   }
   if (replay.Option < 0 || replay.Option >= options.Count) return "The button's menu differs on this peer";
   var option = options[replay.Option];
   if (option.Disabled || option.action == null) return "This choice is no longer available";
   if (first == Op.WorldTargetOption) ChoosingAfterWorld = replay;
   // Only now: the button itself opened its menu, the chosen line is what asks for a target.
   if (first == Op.Option) { replay.Target = then; ChoosingOption = replay; }
   try { ModSupport.WithModifiers(modifiers, () => { option.Chosen(true, replay.Menu); return true; }); }
   finally { ChoosingOption = null; ChoosingAfterWorld = null; }
   if (op == Op.OptionThenTarget && !replay.Used) return "The button did not ask for a target on this peer";
   if (op == Op.Option && replay.TargetAsked != null && Session.CurrentCommandScope != null && Session.IsLocalScope(Session.CurrentCommandScope))
    picks.Add(new Pick { Ctx = new Context { Owner = c.Def, Key = key, Occurrence = occurrence, Button = button }, Option = replay.Option, Label = parts[3], Parameters = replay.TargetAsked });
   AskCell(replay, c, key, occurrence, button, first, replay.Option, parts[3]);
  } else if (((Op)c.Pawn == Op.Target || (Op)c.Pawn == Op.WorldTarget) && !replay.Used) return "The button did not ask for a target on this peer";
  else if (first == Op.WorldTarget && replay.Menu != null) {
   if (Session.CurrentCommandScope != null && Session.IsLocalScope(Session.CurrentCommandScope))
    relays.Add(new Relay {
     Ctx = new Context { Owner = c.Def, Key = key, Occurrence = occurrence, Button = button }, World = parts[3],
     Options = NativeGizmoMenus.Options(replay.Menu).Select(o => (o.Label ?? "", o.Disabled || o.action == null)).ToList(),
    });
  } else if (op == Op.WorldTarget) AskCell(replay, c, key, occurrence, button, first, -1, parts[3]);
  if (op == Op.WorldThenCell && !replay.CellUsed) return "The button did not ask for a target on this peer";
  return null;
 }

 /// <summary>The player who sent a world target gets the cursor for the cell the button asked next.</summary>
 static void AskCell(Replay replay, Intent c, string key, int occurrence, int button, Op first, int option, string chosen) {
  if (replay.CellAsked == null || replay.Cell != null || replay.WorldTarget is not RimWorld.Planet.GlobalTargetInfo world) return;
  if (Session.CurrentCommandScope == null || !Session.IsLocalScope(Session.CurrentCommandScope)) return;
  var parts = chosen.Split('\u001d');
  aims.Add(new Aim {
   Ctx = new Context { Owner = c.Def, Key = key, Occurrence = occurrence, Button = button }, Parameters = replay.CellAsked, World = world,
   Label = parts[0] + "\u001d" + (int)first + "\u001d" + option + "\u001d" + (parts.Length > 1 ? parts[1] : ""),
  });
 }
}

/// <summary>Reads call targets out of a method's IL (enough to classify what a button does).</summary>
internal static class IlCalls {
 static readonly Dictionary<short, OpCode> codes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => (OpCode)f.GetValue(null)).ToDictionary(o => o.Value);

 internal static IEnumerable<MethodBase> Of(MethodBase method) {
  byte[]? il;
  try { il = method.GetMethodBody()?.GetILAsByteArray(); } catch { yield break; }
  if (il == null) yield break;
  var module = method.Module;
  Type[]? typeArgs = method.DeclaringType?.IsGenericType == true ? method.DeclaringType.GetGenericArguments() : null;
  Type[]? methodArgs = method.IsGenericMethod ? method.GetGenericArguments() : null;
  int i = 0;
  while (i < il.Length) {
   OpCode op;
   short value = il[i++];
   if (value == 0xFE) value = (short)(0xFE00 | il[i++]);
   if (!codes.TryGetValue(value, out op)) yield break;
   int size = op.OperandType switch {
    OperandType.InlineNone => 0, OperandType.ShortInlineBrTarget => 1, OperandType.ShortInlineI => 1, OperandType.ShortInlineVar => 1,
    OperandType.InlineVar => 2, OperandType.InlineI8 => 8, OperandType.InlineR => 8,
    OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(il, i), _ => 4,
   };
   if (op.OperandType == OperandType.InlineMethod) {
    MethodBase? target = null;
    try { target = module.ResolveMethod(BitConverter.ToInt32(il, i), typeArgs, methodArgs); } catch { }
    if (target != null) yield return target;
   }
   i += size;
  }
 }
}

// ---- patches ----------------------------------------------------------------------------

[HarmonyPatch(typeof(GizmoGridDrawer), nameof(GizmoGridDrawer.DrawGizmoGridFor))]
static class GizmoOwnerTrackPatch {
 static readonly MethodInfo getGizmos = AccessTools.Method(typeof(ISelectable), nameof(ISelectable.GetGizmos));
 static readonly MethodInfo track = AccessTools.Method(typeof(GizmoInput), nameof(GizmoInput.Track));
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
  foreach (var i in instructions) {
   if (i.Calls(getGizmos)) { i.opcode = OpCodes.Call; i.operand = track; }
   yield return i;
  }
 }
}

[HarmonyPatch]
static class GizmoPressPatch {
 static IEnumerable<MethodBase> TargetMethods() {
  var seen = new HashSet<MethodBase>();
  foreach (var type in GenTypes.AllSubclasses(typeof(Command)).Concat(new[] { typeof(Command) })) {
   if (typeof(Designator).IsAssignableFrom(type)) continue;
   var m = AccessTools.DeclaredMethod(type, nameof(Command.ProcessInput), new[] { typeof(Event) });
   if (m != null && !m.IsAbstract && m.GetMethodBody() != null && seen.Add(m)) yield return m;
  }
 }

 [ThreadStatic] static int depth;
 static int linkFrame = -1, bedFrame = -1;

 // The event by position: overrides in mods may name the parameter otherwise (Vehicle Framework's
 // Command_Turret), and Harmony binds named parameters by name.
 static bool Prefix(Command __instance, Event __0, out bool __state) {
  var ev = __0;
  __state = false;
  if (depth > 0) return true;                       // base.ProcessInput of an override already handled
  if (!EditWatch.Active) return true;
  if (__instance is Designator) return true;
  // Ability and attack buttons open a targeting cursor for this player only; the cast or attack they
  // end in is sent by AbilityInput / NativeMoveInputPatch.
  if (__instance is Command_Ability || __instance is Command_VerbTarget) return true;
  if (GizmoInput.LocalOnly.Count > 0 && GizmoInput.LocalOnly.Exists(t => t.IsInstanceOfType(__instance))) return true;
  if (__instance is Command_Action { action: not null } own && GizmoInput.LocalActions.Contains(own.action.Method)) return true;
  var ctx = GizmoInput.ContextFor(__instance, ev);
  if (ctx == null) return true;                     // not a button of a selected object (e.g. reverse designators)
  // One click on the grouped "link storage" button presses it once per selected building, and each press would
  // link the whole selection: only the first goes out, or the rest are refused with "already linked".
  if (__instance.defaultLabel == "LinkStorageSettings".Translate().ToString()) {
   if (linkFrame == Time.frameCount) return false;
   linkFrame = Time.frameCount;
  }
  switch (GizmoInput.Classify(__instance)) {
   case GizmoInput.Kind.Replay:
    GizmoInput.Submit(ctx, GizmoInput.Op.Press);
    return false;
   case GizmoInput.Kind.Unsupported:
    // The owner type of beds: the same, every selected bed's button changes all of them (vanilla allows one a frame).
   if (ctx.Key.IndexOf("RimWorld.Building_Bed", StringComparison.Ordinal) >= 0) {
    if (bedFrame == Time.frameCount) return false;
    bedFrame = Time.frameCount;
   }
   // The button reads the selection: the selection travels with the press and the replay sees it.
    // With a part of it the button would act on fewer objects than the player sees selected.
    string selection = GizmoInput.EncodeSelection(out bool whole);
    if (!whole) { Session.Notify("This change is too large to synchronize at once; change fewer items at a time"); return false; }
    GizmoInput.Submit(ctx, GizmoInput.Op.Press, label: GizmoInput.SelectionTag + selection);
    return false;
   default:
    GizmoInput.Local = ctx; depth++; __state = true;
    return true;
  }
 }

 static Exception? Finalizer(bool __state, Exception? __exception) {
  if (__state) { depth--; GizmoInput.Local = null; }
  return __exception;
 }
}

/// <summary>Menus opened by a button: remembered when the player presses it, captured (never shown) when a replay presses it.</summary>
[HarmonyPatch(typeof(WindowStack), nameof(WindowStack.Add))]
static class GizmoWindowPatch {
 static bool Prefix(Window window) {
  var replay = GizmoInput.Replaying;
  if (replay != null) {
   if (window is FloatMenu menu) replay.Menu = menu;
   // "Are you sure?" and amount windows: their answer is a command too (SimBoxes).
   if (SimBoxes.Handles(window)) return true;
   return false;                                    // a replay never opens other windows for this player
  }
  if (GizmoInput.Local != null && window is FloatMenu local && !(window is FloatMenuMap)) {
   // Menus closed since then are of no more use, and their options hold pawns and maps.
   foreach (var closed in GizmoInput.menus.Keys.Where(m => !Find.WindowStack.Windows.Contains(m)).ToList()) GizmoInput.menus.Remove(closed);
   GizmoInput.menus[local] = GizmoInput.Local;
  }
  return true;
 }
}

internal static class NativeGizmoMenus {
 static readonly AccessTools.FieldRef<FloatMenu, List<FloatMenuOption>> optionsRef = AccessTools.FieldRefAccess<FloatMenu, List<FloatMenuOption>>("options");
 internal static List<FloatMenuOption> Options(FloatMenu menu) => optionsRef(menu);

 /// <summary>FloatMenuOption.Chosen: a choice in a menu a button opened becomes the command. Returns false when it did.</summary>
 internal static bool Capture(FloatMenuOption option, FloatMenu? menu) {
  if (menu == null || Session.InSimulation || !GizmoInput.menus.TryGetValue(menu, out var ctx)) return true;
  if (option.Disabled || option.action == null) return true;
  int index = Options(menu).IndexOf(option);
  if (index < 0) return true;
  // The option goes by what it does, not by its place: menus are often sorted by translated labels
  // (the plant menu of a growing zone), so the same index is another option for a player in another language.
  string? key = OptionKey(option);
  GizmoInput.Submit(ctx, GizmoInput.Op.Option, index, key != null ? KeyTag + key : option.Label ?? "");
  return false;
 }

 internal const string KeyTag = "k\u001e";

 /// <summary>What an option does, the same on every computer and in every language: its action's method
 /// and the defs, things and numbers its closure holds.</summary>
 internal static string? OptionKey(FloatMenuOption option) {
  var action = option.action;
  if (action == null) return null;
  var sb = new System.Text.StringBuilder();
  sb.Append(action.Method.DeclaringType?.FullName).Append('.').Append(action.Method.Name);
  try { Append(sb, action.Target, 0); } catch { return null; }
  return sb.ToString();
 }

 static void Append(System.Text.StringBuilder sb, object? target, int depth) {
  if (target == null || depth > 2) return;
  foreach (var f in target.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)) {
   object? v = f.GetValue(target);
   switch (v) {
    case null: sb.Append("|-"); break;
    case Def d: sb.Append("|d:").Append(d.defName); break;
    case Thing t: sb.Append("|t:").Append(t.thingIDNumber); break;
    case string _: break;                                   // labels: differ between languages
    case Enum e: sb.Append("|e:").Append(Convert.ToInt64(e)); break;
    case int _: case long _: case bool _: case byte _: case short _:
     sb.Append('|').Append(Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture)); break;
    case float fl: sb.Append("|f:").Append(fl.ToString("R", System.Globalization.CultureInfo.InvariantCulture)); break;
    default:
     var type = v.GetType();
     if (type.Name.Contains("<>")) Append(sb, v, depth + 1);   // an outer closure of the lambda
     break;
   }
  }
 }

 /// <summary>The option of a rebuilt menu that does what the chosen one did (-1: none or several).</summary>
 internal static int FindByKey(List<FloatMenuOption> options, string key) {
  int found = -1;
  for (int i = 0; i < options.Count; i++) {
   if (OptionKey(options[i]) != key) continue;
   if (found >= 0) return -1;
   found = i;
  }
  return found;
 }
}

[HarmonyPatch(typeof(FloatMenuOption), nameof(FloatMenuOption.Chosen))]
static class GizmoMenuChoicePatch {
 [HarmonyPriority(Priority.First)]
 static bool Prefix(FloatMenuOption __instance, FloatMenu floatMenu) => NativeGizmoMenus.Capture(__instance, floatMenu);
}

/// <summary>Targeting cursors started by a button: the picked target becomes the command; a replay gets the target at once.</summary>
[HarmonyPatch]
static class GizmoTargeterPatch {
 static IEnumerable<MethodBase> TargetMethods() =>
  AccessTools.GetDeclaredMethods(typeof(Targeter)).Where(m => m.Name == nameof(Targeter.BeginTargeting) && m.GetParameters().Any(p => p.ParameterType == typeof(Action<LocalTargetInfo>) && p.Name == "action"));

 static bool Prefix(ref Action<LocalTargetInfo> action, object[] __args) {
  // A shared cheat that aims with the game's cursor ("Drop pod raid at location") gets the sender's cell instead.
  if (DevTools.CheatWindows != null) { DevTools.CheatAim = action; return false; }
  if (NativeFloatMenuInput.OthersChoice) return false;
  var replay = GizmoInput.Replaying ?? GizmoInput.ChoosingAfterWorld;
  if (replay != null && replay.WorldTarget != null) {
   if (replay.Cell is LocalTargetInfo cell) {
    if (!replay.CellUsed && action != null) { replay.CellUsed = true; action(cell); }
   } else replay.CellAsked = __args.OfType<TargetingParameters>().FirstOrDefault();
   return false;
  }
  if (replay != null) {
   // The action may open the cursor again: a seed or a sapling aimed at a cell it cannot grow on. Giving the same
   // cell once more would repeat that without end and crash every peer.
   if (replay.Used) return false;
   if (replay.Target is LocalTargetInfo target && action != null) { replay.Used = true; action(target); }
   return false;
  }
  if (GizmoInput.ChoosingOption is GizmoInput.Replay choice) {
   // The chosen menu line aims: with the target already known it is applied, otherwise the player who chose gets the
   // cursor afterwards (GizmoInput.FlushPicks) and nobody gets one now.
   if (choice.Target is LocalTargetInfo picked) {
    if (!choice.Used && action != null) { choice.Used = true; action(picked); }
   } else choice.TargetAsked = __args.OfType<TargetingParameters>().FirstOrDefault();
   return false;
  }
  var ctx = GizmoInput.Local;
  if (ctx != null && action != null) action = t => GizmoInput.Submit(ctx, GizmoInput.Op.Target, target: t);
  return true;
 }
}

/// <summary>
/// World-map targeting started by a button (launching pods, sending a shuttle, a caravan button that
/// asks for a tile): the picked tile or world object becomes the command, and a replay gets it at once.
/// A target whose choice opens a further menu on the replaying peer is refused with a message.
/// </summary>
[HarmonyPatch]
static class GizmoWorldTargeterPatch {
 static IEnumerable<MethodBase> TargetMethods() =>
  AccessTools.GetDeclaredMethods(typeof(RimWorld.WorldTargeter)).Where(m => m.Name == nameof(RimWorld.WorldTargeter.BeginTargeting) && m.GetParameters().Any(p => p.ParameterType == typeof(Func<RimWorld.Planet.GlobalTargetInfo, bool>) && p.Name == "action"));

 static bool Prefix(ref Func<RimWorld.Planet.GlobalTargetInfo, bool> action) {
  if (TransportDestinationPatch.Depth > 0 && !Session.InSimulation) return true;
  var replay = GizmoInput.Replaying;
  if (replay != null) {
   if (replay.Used) return false;
   if (replay.WorldTarget is RimWorld.Planet.GlobalTargetInfo target && action != null) { replay.Used = true; action(target); }
   return false;
  }
  var ctx = GizmoInput.Local;
  if (ctx != null && action != null) action = t => { GizmoInput.Submit(ctx, GizmoInput.Op.WorldTarget, label: WorldTargets.Encode(t)); return true; };
  return true;
 }
}

/// <summary>World targets in commands: "o&lt;worldObjectId&gt;", "t&lt;tileId&gt;:&lt;layerId&gt;" or "#&lt;thingId&gt;".</summary>
internal static class WorldTargets {
 internal static string Encode(RimWorld.Planet.GlobalTargetInfo t) {
  if (!t.IsValid) return "-";
  if (t.HasWorldObject) return "o" + t.WorldObject.ID;
  if (t.HasThing) return "#" + t.Thing.thingIDNumber;
  return "t" + t.Tile.tileId + ":" + (t.Tile.Layer?.LayerID ?? 0);
 }
 internal static bool TryDecode(string text, out RimWorld.Planet.GlobalTargetInfo target) {
  target = RimWorld.Planet.GlobalTargetInfo.Invalid;
  if (string.IsNullOrEmpty(text) || text == "-") return text == "-";
  if (text[0] == 'o' && int.TryParse(text.Substring(1), out int oid)) { var o = Find.WorldObjects.AllWorldObjects.FirstOrDefault(w => w.ID == oid); if (o == null) return false; target = o; return true; }
  if (text[0] == '#' && int.TryParse(text.Substring(1), out int tid)) { var thing = EditAddress.FindThing(tid); if (thing == null) return false; target = thing; return true; }
  if (text[0] == 't') { var p = text.Substring(1).Split(':'); if (p.Length == 2 && int.TryParse(p[0], out int tile) && int.TryParse(p[1], out int layer)) { target = new RimWorld.Planet.GlobalTargetInfo(new RimWorld.Planet.PlanetTile(tile, layer)); return true; } }
  return false;
 }
}

/// <summary>Pasting copied storage settings writes this player's clipboard into the settings: recorded and sent like a storage tab edit.</summary>
[HarmonyPatch(typeof(StorageSettingsClipboard), nameof(StorageSettingsClipboard.PasteInto))]
static class StoragePastePatch {
 static void Prefix(StorageSettings s, out EditWatch.Scope? __state) => __state = EditWatch.Begin(s);
 static void Finalizer(EditWatch.Scope? __state) => EditWatch.End(__state);
}

/// <summary>The temperature buttons of coolers, heaters and vents round their step in the units of the player's own settings
/// (1 degree Fahrenheit is 0.55 Celsius), and a replayed press applied every computer's own. In the shared game the step is
/// the same for everyone: 1 and 10 degrees Celsius; the button's label shows it in the player's units.</summary>
[HarmonyPatch(typeof(CompTempControl), "RoundedToCurrentTempModeOffset")]
static class TemperatureStepPatch {
 static bool Prefix(float celsiusTemp, ref float __result) {
  if (!Session.LockstepControllingClock) return true;
  __result = celsiusTemp;
  return false;
 }
}
}
