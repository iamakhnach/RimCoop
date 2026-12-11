using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// Windows and inspect tabs of other mods, synchronized without code written for each mod.
///
/// Watched: every window or tab declared by another mod, every game window or tab whose own methods
/// another mod patches, and every window (float menu, slider, confirmation) opened while a watched one
/// was drawing. One transpiler on Window.InnerWindowOnGUI and one on the tab drawing code route every
/// DoWindowContents / FillTab call through here.
///
/// Level 3, the watch: on each input event (click, drag, key) the objects the window can edit are
/// recorded before it draws and compared after (<see cref="EditWatch"/>, with lists, sets and
/// dictionaries included). Every difference is undone locally and sent as one Edit command, which every
/// peer applies at the same tick. The objects: what the window's fields hold (things, comps, pawn
/// trackers, zones, bills, maps, factions, world objects, components), for a tab the selected thing with
/// its comps and what a selected pawn carries, and the game, world and map components of the mods
/// concerned.
///
/// Level 4, the detector: on clicks and key presses the same objects are also saved (as for a save
/// game) before and after the draw. If the saved state still differs after the watch has sent and
/// undone what it understood, the mod changed the game in a way RimCoop cannot send (a nested object, a
/// call into the game). Then the copy on this computer has drifted: the host's guests reload from the
/// host's game once the host is done with the window; a guest asks the host for a fresh copy. The
/// window type is remembered (config folder, RimCoop_ModWindows.txt): from then on guests see it read
/// only — it draws, scrolls and shows tooltips, but clicks and keys do nothing — and only the host
/// changes it. Mods' own OnGUI of game, world and map components (hotkeys) get the same watch and
/// detector.
///
/// Not watched: RimCoop's own windows, the game's windows nobody patches, and anything while the
/// shared simulation runs, a game loads or no co-op game is running (<see cref="EditWatch.Active"/>).
/// </summary>
internal static class ModWindowWatch {
 internal sealed class Info {
  public Type Type = null!;
  public string Mod = "";
  public Assembly[] Owners = new Assembly[0];
  public bool Unsafe, Off, Reported;
  /// <summary>A mod that edits the game from anywhere (BuiltInReadOnly): any click or key of the host in its windows reloads the guests afterwards.</summary>
  public bool AlwaysResync;
 }

 sealed class Inherited { public Info Info = null!; public object Instance = null!; }

 internal sealed class Scope {
  public Info Info = null!;
  public object Instance = null!;
  public object? Parent;
  public Scope? Previous;
  public EditWatch.Scope? Edit;
  public List<object>? Roots;
  public List<(object target, string? before)>? Deep;
  public int Commands;
  public bool Swallowed, ReadOnly;
  /// <summary>The event as it was before a read-only window swallowed it.</summary>
  public EventType Original;
  /// <summary>Host in an editor window: the click only looked around, nothing to reload the guests for.</summary>
  public bool HostCheck, ViewClick;
 }

 static int viewing;
 /// <summary>A guest on the copy of the host's colony setup: only the editor mods' windows are made read-only there.</summary>
 static bool MirrorGuest => !Disabled && Current.ProgramState == ProgramState.Entry && !Session.Hosting && SetupMirror.Active;
 internal static bool GuestLooking => MirrorGuest || Live && !Session.Hosting && !Session.GuestEditing;
 static bool Watches(Info info) => !info.Off && (Live || info.AlwaysResync);

 /// <summary>Around a method that only changes what this player sees (CharacterEditorSupport): a read-only window takes clicks there.</summary>
 internal static EventType EnterView() {
  viewing++;
  var ev = Event.current;
  var scope = drawing;
  if (ev == null || scope == null) return EventType.Ignore;
  if (scope.ReadOnly && scope.Swallowed && ev.type == EventType.Ignore) ev.type = scope.Original;
  return ev.type;
 }

 internal static void ExitView(EventType entered) {
  viewing--;
  var ev = Event.current;
  var scope = drawing;
  if (ev == null || scope == null || !IsInput(entered)) return;
  if (ev.type == EventType.Used) scope.ViewClick = true;
  else if (scope.ReadOnly && scope.Swallowed) ev.type = EventType.Ignore;
 }

 static readonly Dictionary<Type, Info?> infos = new Dictionary<Type, Info?>();
 static readonly ConditionalWeakTable<Window, Inherited> children = new ConditionalWeakTable<Window, Inherited>();
 static Scope? drawing;
 static Dictionary<Assembly, ModContentPack>? modAssemblies;
 static Dictionary<Type, HashSet<Assembly>>? foreignPatches;
 static readonly HashSet<Type> handledByUs = new HashSet<Type>();
 static Game? indexedGame;
 static bool loaded;
 static readonly HashSet<string> learnedUnsafe = new HashSet<string>(StringComparer.Ordinal), forcedOff = new HashSet<string>(StringComparer.Ordinal);

 internal static bool Disabled = GenCommandLine.CommandLineArgPassed("rimcoopnowindowwatch");

 // ---- what is watched ----

 static readonly HashSet<string> SkipPackages = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "brrainz.harmony", "stickeers.rimcoop" };
 static readonly HashSet<string> SkipAssemblies = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "0Harmony", "HarmonyLib", "0MultiplayerAPI", "Multiplayer", "RimCoop", "RimCoop.Core" };

 static Dictionary<Assembly, ModContentPack> ModAssemblies() {
  if (modAssemblies != null) return modAssemblies;
  modAssemblies = new Dictionary<Assembly, ModContentPack>();
  foreach (var pack in LoadedModManager.RunningModsListForReading) {
   if (pack.IsOfficialMod || SkipPackages.Contains(pack.PackageIdPlayerFacing)) continue;
   foreach (var a in pack.assemblies.loadedAssemblies) if (!a.IsDynamic && !SkipAssemblies.Contains(a.GetName().Name)) modAssemblies[a] = pack;
  }
  return modAssemblies;
 }

 static bool IsOurs(string? owner) => owner != null && (owner.StartsWith("stickeers.rimcoop", StringComparison.OrdinalIgnoreCase) || owner.StartsWith("local.rimcoop", StringComparison.OrdinalIgnoreCase));

 static Type Outermost(Type t) { while (t.DeclaringType != null) t = t.DeclaringType; return t; }

 /// <summary>For each type, the mods that patch a method declared in it (or in its lambdas). Built once per game: mods patch at startup.</summary>
 static Dictionary<Type, HashSet<Assembly>> ForeignPatches() {
  if (foreignPatches != null && ReferenceEquals(indexedGame, Current.Game)) return foreignPatches;
  indexedGame = Current.Game;
  foreignPatches = new Dictionary<Type, HashSet<Assembly>>();
  handledByUs.Clear();
  var mods = ModAssemblies();
  try {
   foreach (var method in Harmony.GetAllPatchedMethods()) {
    var declaring = method.DeclaringType;
    if (declaring == null) continue;
    var info = Harmony.GetPatchInfo(method);
    if (info == null) continue;
    foreach (var patch in info.Prefixes.Concat(info.Postfixes).Concat(info.Transpilers).Concat(info.Finalizers)) {
     if (IsOurs(patch.owner)) {
      // The game's windows RimCoop already synchronizes itself (bills, storage, policies…) are left to that code.
      if (method.Name == "DoWindowContents" || method.Name == "FillTab" || method.Name == "DoContentsRect") handledByUs.Add(Outermost(declaring));
      continue;
     }
     var assembly = patch.PatchMethod?.DeclaringType?.Assembly;
     if (assembly == null || !mods.ContainsKey(assembly)) continue;
     var key = Outermost(declaring);
     if (!foreignPatches.TryGetValue(key, out var set)) foreignPatches[key] = set = new HashSet<Assembly>();
     set.Add(assembly);
    }
   }
  } catch (Exception e) { Log.Warning("[RimCoop] Could not list other mods' patches: " + e.Message); }
  return foreignPatches;
 }

 /// <summary>Mods known to edit the game everywhere from their windows (Character Editor, Prisoner Management Panel): guests only look, the host's changes reach guests by a reload.</summary>
 static readonly string[] BuiltInReadOnly = { "CharacterEditor.", "MapPreview.", "PrisonerManagementPanel." };

 static readonly Type[] NotRoots = { typeof(string), typeof(Type), typeof(Delegate), typeof(UnityEngine.Object), typeof(Def), typeof(Window), typeof(Texture), typeof(MemberInfo) };

 static Info? InfoFor(Type type) {
  if (infos.TryGetValue(type, out var found)) return found;
  Load();
  Info? info = null;
  var assembly = type.Assembly;
  if (assembly != typeof(ModWindowWatch).Assembly) {
   var owners = new HashSet<Assembly>();
   var mods = ModAssemblies();
   if (mods.ContainsKey(assembly)) owners.Add(assembly);
   // A game type: the mods that patch it (patches by mods on its base classes do not count).
   var patched = ForeignPatches();
   for (var t = type; t != null && t != typeof(Window) && t != typeof(InspectTabBase) && t != typeof(object); t = t.BaseType) {
    if (handledByUs.Contains(Outermost(t)) && !mods.ContainsKey(t.Assembly)) break;
    if (patched.TryGetValue(Outermost(t), out var patchers)) owners.UnionWith(patchers);
   }
   if (owners.Count > 0) {
    var first = owners.First();
    info = new Info {
     Type = type,
     Owners = owners.ToArray(),
     Mod = mods.TryGetValue(mods.ContainsKey(assembly) ? assembly : first, out var pack) ? pack.Name : first.GetName().Name,
     AlwaysResync = BuiltInReadOnly.Any(prefix => type.FullName.StartsWith(prefix, StringComparison.Ordinal)),
     Unsafe = learnedUnsafe.Contains(type.FullName),
     Off = forcedOff.Contains(type.FullName),
    };
    if (info.AlwaysResync) info.Unsafe = true;
   }
  }
  infos[type] = info;
  return info;
 }

 static readonly Dictionary<Type, FieldInfo[]> rootFields = new Dictionary<Type, FieldInfo[]>();
 static FieldInfo[] RootFieldsOf(Type type) {
  if (rootFields.TryGetValue(type, out var cached)) return cached;
  var list = new List<FieldInfo>();
  for (var t = type; t != null && t != typeof(Window) && t != typeof(InspectTabBase) && t != typeof(object); t = t.BaseType)
   foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)) {
    var ft = f.FieldType;
    if (ft.IsValueType || ft.IsPointer || NotRoots.Any(n => n.IsAssignableFrom(ft))) continue;
    list.Add(f);
   }
  return rootFields[type] = list.ToArray();
 }

 static Info? InfoFor(Window window) {
  if (children.TryGetValue(window, out var inherited)) return inherited.Info;
  return InfoFor(window.GetType());
 }

 // ---- drawing (called instead of DoWindowContents / FillTab) ----

 static bool Live => !Disabled && Current.ProgramState == ProgramState.Playing && EditWatch.Active;

 internal static void WindowContents(Window window, Rect rect) {
  // A guest's copy of the host's setup page: shown, not used (SetupMirror.cs).
  if (SetupMirror.IsMirror(window)) { SetupMirror.Contents(window, rect); return; }
  EditWatch.Scope? child = null;
  try { child = EditWatch.BeginChild(window); } catch (Exception e) { Log.ErrorOnce("[RimCoop] Could not watch " + window.GetType().FullName + ": " + e.Message, window.GetType().GetHashCode() ^ 0x52434357); }
  try { WatchedContents(window, rect); }
  finally { if (child != null) EditWatch.End(child); }
 }

 static void WatchedContents(Window window, Rect rect) {
  Scope? scope = null;
  if (Live || MirrorGuest) {
   var info = InfoFor(window);
   if (info != null && Watches(info)) scope = Begin(info, window, children.TryGetValue(window, out var inh) ? inh.Instance : null);
  }
  try { window.DoWindowContents(rect); }
  finally { if (scope != null) End(scope, rect); }
 }

 internal static void TabContents(InspectTabBase tab) {
  Scope? scope = null;
  if (Live) {
   var info = InfoFor(tab.GetType());
   if (info != null && !info.Off) scope = Begin(info, tab, null);
  }
  try { FillTab(tab); }
  finally { if (scope != null) End(scope, new Rect(0f, 0f, tabSize(tab).x, tabSize(tab).y)); }
 }

 static readonly AccessTools.FieldRef<InspectTabBase, Vector2> tabSize = AccessTools.FieldRefAccess<InspectTabBase, Vector2>("size");
 static readonly Action<InspectTabBase> FillTab = AccessTools.MethodDelegate<Action<InspectTabBase>>(AccessTools.Method(typeof(InspectTabBase), "FillTab"), null, true);

 static bool IsInput(EventType t) => t == EventType.MouseDown || t == EventType.MouseUp || t == EventType.MouseDrag || t == EventType.KeyDown || t == EventType.KeyUp || t == EventType.ScrollWheel;
 /// <summary>The events after which the detector compares saved state (not drags: they come every frame).</summary>
 static bool IsCheck(EventType t) => t == EventType.MouseDown || t == EventType.MouseUp || t == EventType.KeyDown;

 static Scope? Begin(Info info, object instance, object? parent) {
  var ev = Event.current;
  if (ev == null) return null;
  var type = ev.type;
  // A guest whose turn it is to edit (GuestEdit.cs) uses the editor mods' windows as in a single player game.
  if (info.AlwaysResync && Session.GuestEditing) return null;
  var scope = new Scope { Info = info, Instance = instance, Parent = parent, ReadOnly = info.Unsafe && !Session.Hosting || info.AlwaysResync && Session.HostEditHeld };
  if (scope.ReadOnly) {
   if (IsInput(type) && type != EventType.ScrollWheel) { scope.Original = type; ev.type = EventType.Ignore; scope.Swallowed = true; }
  } else if (IsInput(type)) {
   scope.HostCheck = info.AlwaysResync && Session.Hosting && IsCheck(type);
   try {
    scope.Roots = Roots(info, instance, parent);
    if (IsCheck(type)) scope.Deep = Save(scope.Roots);
    EditState.Collections = true;
    try { scope.Edit = EditWatch.Begin(scope.Roots.ToArray()); } finally { EditState.Collections = false; }
   } catch (Exception e) { Log.ErrorOnce("[RimCoop] Could not watch " + info.Type.FullName + ": " + e.Message, info.Type.GetHashCode() ^ 0x52435757); }
  }
  scope.Commands = Session.SubmittedCommands;
  scope.Previous = drawing;
  drawing = scope;
  return scope;
 }

 static void End(Scope scope, Rect rect) {
  drawing = scope.Previous;
  if (scope.HostCheck && !scope.ViewClick) HostDirty(scope.Info, scope.Parent ?? scope.Instance);
  // Commands the window's own code sent (orders RimCoop already turns into commands): the change they
  // make arrives with the command, so a difference now is not a write RimCoop missed.
  int sent = Session.SubmittedCommands - scope.Commands;
  if (scope.Edit != null) {
   EditState.Collections = true;
   try { EditWatch.End(scope.Edit); } catch (Exception e) { Log.ErrorOnce("[RimCoop] Could not send the edit of " + scope.Info.Type.FullName + ": " + e.Message, scope.Info.Type.GetHashCode() ^ 0x52435745); }
   finally { EditState.Collections = false; }
  }
  if (scope.Deep != null && sent == 0) {
   foreach (var (target, before) in scope.Deep) {
    if (before == null) continue;
    string? after = SaveOne(target);
    if (after != null && after != before) { Detected(scope.Info, target, scope.Parent ?? scope.Instance); break; }
   }
  }
  if (scope.Swallowed) { var ev = Event.current; if (ev != null) { ev.type = EventType.Used; } }
  if (scope.ReadOnly && Event.current?.type == EventType.Repaint) Banner(rect);
  if (scope.ReadOnly && !Session.Hosting && !Session.GuestEditBusy && CharacterEditorSupport.IsEditor(scope.Instance)) CharacterEditorSupport.GuestPanel((Window)scope.Instance);
 }

 static void Banner(Rect rect) {
  var font = Text.Font; var anchor = Text.Anchor; var color = GUI.color;
  Text.Font = GameFont.Tiny;
  string text = CoopUi.T("ModWatch.ReadOnly");
  float w = Math.Min(rect.width - 8f, Text.CalcSize(text).x + 16f);
  var r = new Rect(rect.xMax - w - 4f, rect.y + 2f, w, 20f);
  Widgets.DrawBoxSolid(r, new Color(0.1f, 0.1f, 0.1f, 0.85f));
  GUI.color = CoopUi.Warn;
  Text.Anchor = TextAnchor.MiddleCenter;
  Widgets.Label(r, text);
  Text.Font = font; Text.Anchor = anchor; GUI.color = color;
 }

 /// <summary>A window opened while a watched one draws (a float menu, a slider, a confirmation) edits the same objects.</summary>
 internal static void OnAdd(Window window) {
  var current = drawing;
  if (current == null || children.TryGetValue(window, out _)) return;
  if (window.GetType().Assembly == typeof(ModWindowWatch).Assembly) return;
  // Info cards only show; menus opened by a view-only method choose what is shown; immediate windows are redrawn by their caller.
  if (window is Dialog_InfoCard || window is ImmediateWindow || viewing > 0 && window is FloatMenu) return;
  children.Add(window, new Inherited { Info = current.Info, Instance = current.Instance });
 }

 // ---- the objects a window can edit ----

 static List<object> Roots(Info info, object instance, object? parent) {
  var roots = new List<object>();
  var seen = new HashSet<object>(ReferenceComparer.Instance);
  void Add(object? o) {
   if (o == null || !seen.Add(o)) return;
   if (EditAddress.Of(o) != null) { roots.Add(o); return; }
  }
  void AddValue(object? v) {
   if (v == null) return;
   if (v is string || v is Def) return;
   if (v is ICollection c && !(v is IDictionary)) { if (c.Count <= 30) foreach (var e in c) Add(e); return; }
   if (v is IDictionary d) { if (d.Count <= 30) { foreach (var k in d.Keys) Add(k); foreach (var x in d.Values) Add(x); } return; }
   Add(v);
  }
  void Fields(object o) { foreach (var f in RootFieldsOf(o.GetType())) { try { AddValue(f.GetValue(o)); } catch { } } }

  Fields(instance);
  if (parent != null && !ReferenceEquals(parent, instance)) Fields(parent);

  var owner = parent ?? instance;
  if (owner is InspectTabBase) {
   if (owner is WITab) {
    if (Find.WorldSelector?.SingleSelectedObject is WorldObject wo) { Add(wo); foreach (var c in wo.AllComps) Add(c); }
   } else if (Find.Selector?.SingleSelectedThing is Thing thing) AddThing(thing, Add, held: true);
  }
  // Things the window refers to bring their comps (mods keep per-thing settings there).
  foreach (var t in roots.OfType<ThingWithComps>().ToList()) foreach (var c in t.AllComps) Add(c);
  // The mods' own components of the game, the world and the current map.
  bool Ours(object c) => info.Owners.Contains(c.GetType().Assembly);
  if (Current.Game != null) foreach (var c in Current.Game.components) if (Ours(c)) Add(c);
  if (Find.World != null) foreach (var c in Find.World.components) if (Ours(c)) Add(c);
  if (Find.CurrentMap != null) foreach (var c in Find.CurrentMap.components) if (Ours(c)) Add(c);
  return roots;
 }

 static void AddThing(Thing thing, Action<object?> add, bool held) {
  add(thing);
  if (thing is ThingWithComps twc) foreach (var c in twc.AllComps) add(c);
  if (!held || !(thing is Pawn pawn)) return;
  var carried = new List<Thing>();
  if (pawn.inventory?.innerContainer != null) carried.AddRange(pawn.inventory.innerContainer);
  if (pawn.apparel != null) carried.AddRange(pawn.apparel.WornApparel);
  if (pawn.equipment != null) carried.AddRange(pawn.equipment.AllEquipmentListForReading);
  if (pawn.carryTracker?.CarriedThing != null) carried.Add(pawn.carryTracker.CarriedThing);
  foreach (var t in carried.Take(60)) AddThing(t, add, false);
 }

 // ---- the detector: saved state before and after ----

 /// <summary>What can be saved for a root: a thing as its outermost holder (a carried item inside its pawn), a comp as its thing, components and other saveable objects themselves.</summary>
 static object? SaveTarget(object root) {
  switch (root) {
   case Thing t: return OutermostThing(t);
   case ThingComp c: return c.parent == null ? null : OutermostThing(c.parent);
   case Map _: case World _: case Game _: return null;
   case IExposable e: return e;
   default: return null;
  }
 }

 static Thing OutermostThing(Thing t) {
  for (int i = 0; i < 8; i++) {
   var holder = t.ParentHolder;
   while (holder != null && !(holder is Thing) && !(holder is Map) && !(holder is WorldObject)) holder = holder.ParentHolder;
   if (holder is Thing outer) t = outer; else break;
  }
  return t;
 }

 static List<(object, string?)> Save(List<object> roots) {
  var list = new List<(object, string?)>();
  var seen = new HashSet<object>(ReferenceComparer.Instance);
  foreach (var root in roots) {
   var target = SaveTarget(root);
   if (target == null || !seen.Add(target)) continue;
   list.Add((target, SaveOne(target)));
  }
  return list;
 }

 static string? SaveOne(object target) {
  if (!(target is IExposable e)) return null;
  try { return ScribeSync.Save(e); } catch { return null; }
 }

 // ---- what happens when the detector finds a change ----

 static string hostReason = "";
 static Window? hostWindow;
 static float hostDirtyAt, hostFirstDirtyAt;

 static void HostDirty(Info info, object? instance) {
  float now = Time.realtimeSinceStartup;
  if (hostReason.Length == 0) hostFirstDirtyAt = now;
  hostReason = info.Mod + " (" + info.Type.Name + ") changed the host's game outside the shared simulation";
  hostDirtyAt = now;
  if (instance is Window w) hostWindow = w;
 }

 static void Detected(Info info, object target, object? instance) {
  string address = EditAddress.Of(target) ?? target.GetType().Name;
  if (!info.Reported) {
   info.Reported = true;
   Log.Warning("[RimCoop] " + info.Mod + ": " + info.Type.FullName + " changed " + address + " from the player's input in a way RimCoop cannot send. "
    + (Session.Hosting ? "Guests reload from the host's game when the host is done with it" : "Stopping the shared simulation") + "; from now on guests can only look at this window.");
  }
  Learn(info);
  if (Session.Hosting) HostDirty(info, instance);
  else {
   Session.Inform(CoopUi.T("ModWatch.GuestDrift", info.Mod));
   Session.StopGuestForExternalChange(info.Mod + " (" + info.Type.Name + ") changed this guest's game outside the shared simulation");
  }
 }

 /// <summary>Every frame: the host's guests reload once the host has stopped using the window (closed it, or 3 s without changes, at most 20 s).</summary>
 internal static void Update() {
  if (hostReason.Length == 0) return;
  if (!Session.Hosting || Current.ProgramState != ProgramState.Playing) { hostReason = ""; hostWindow = null; return; }
  float now = Time.realtimeSinceStartup;
  bool open = hostWindow != null && Find.WindowStack.IsOpen(hostWindow);
  float quiet = now - hostDirtyAt;
  bool due = (!open && quiet > (hostWindow == null ? 3f : 1f)) || quiet > 10f || now - hostFirstDirtyAt > 20f;
  if (!due) return;
  Session.Inform(CoopUi.T("ModWatch.HostResync"));
  Session.RequestResync(hostReason);
  hostReason = ""; hostWindow = null;
 }

 static void Learn(Info info) {
  if (info.Unsafe) return;
  info.Unsafe = true;
  if (!learnedUnsafe.Add(info.Type.FullName)) return;
  try {
   File.AppendAllText(LearnedPath, "readonly\t" + info.Type.FullName + "\t" + info.Mod + "\n");
  } catch (Exception e) { Log.Warning("[RimCoop] Could not remember " + info.Type.FullName + ": " + e.Message); }
 }

 static string LearnedPath => Path.Combine(GenFilePaths.ConfigFolderPath, "RimCoop_ModWindows.txt");

 /// <summary>
 /// RimCoop_ModWindows.txt in the game's config folder: one line per window or tab type,
 /// "readonly&lt;TAB&gt;Type.FullName[&lt;TAB&gt;mod]" (learned, or added by hand) or "off&lt;TAB&gt;Type.FullName" (never watched).
 /// </summary>
 static void Load() {
  if (loaded) return;
  loaded = true;
  try {
   if (!File.Exists(LearnedPath)) return;
   foreach (var line in File.ReadAllLines(LearnedPath)) {
    var parts = line.Split('\t');
    if (parts.Length < 2 || parts[1].Length == 0) continue;
    if (parts[0] == "readonly") learnedUnsafe.Add(parts[1].Trim());
    else if (parts[0] == "off") forcedOff.Add(parts[1].Trim());
   }
   if (learnedUnsafe.Count + forcedOff.Count > 0) Log.Message("[RimCoop] Mod windows: " + learnedUnsafe.Count + " read-only for guests, " + forcedOff.Count + " not watched (" + LearnedPath + ").");
  } catch (Exception e) { Log.Warning("[RimCoop] Could not read " + LearnedPath + ": " + e.Message); }
 }

 // ---- mods' OnGUI of game, world and map components (hotkeys) ----

 static readonly Dictionary<Type, bool> hasOnGui = new Dictionary<Type, bool>();

 static bool OverridesOnGui(Type t, string name, Type baseType) {
  if (!hasOnGui.TryGetValue(t, out bool yes)) {
   var m = t.GetMethod(name, BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
   hasOnGui[t] = yes = m != null && m.DeclaringType != baseType && ModAssemblies().ContainsKey(t.Assembly);
  }
  return yes;
 }

 internal sealed class ComponentScope { public EditWatch.Scope? Edit; public List<(object, string?)>? Deep; public int Commands; public List<object> Roots = new List<object>(); }

 internal static ComponentScope? BeginComponents(IEnumerable components, string method, Type baseType) {
  if (!Live) return null;
  var ev = Event.current;
  if (ev == null || !IsInput(ev.type)) return null;
  ComponentScope? scope = null;
  foreach (var c in components) if (c != null && OverridesOnGui(c.GetType(), method, baseType) && EditAddress.Of(c) != null && !(InfoFor(c.GetType())?.Off ?? false)) (scope ??= new ComponentScope()).Roots.Add(c);
  if (scope == null) return null;
  if (IsCheck(ev.type)) scope.Deep = Save(scope.Roots);
  EditState.Collections = true;
  try { scope.Edit = EditWatch.Begin(scope.Roots.ToArray()); } finally { EditState.Collections = false; }
  scope.Commands = Session.SubmittedCommands;
  return scope;
 }

 internal static void EndComponents(ComponentScope? scope) {
  if (scope == null) return;
  int sent = Session.SubmittedCommands - scope.Commands;
  EditState.Collections = true;
  try { EditWatch.End(scope.Edit); } catch { } finally { EditState.Collections = false; }
  if (scope.Deep == null || sent != 0) return;
  foreach (var (target, before) in scope.Deep) {
   if (before == null) continue;
   string? after = SaveOne(target);
   if (after != null && after != before && InfoFor(target.GetType()) is Info info) { Detected(info, target, null); break; }
  }
 }

 sealed class ReferenceComparer : IEqualityComparer<object> {
  internal static readonly ReferenceComparer Instance = new ReferenceComparer();
  public new bool Equals(object x, object y) => ReferenceEquals(x, y);
  public int GetHashCode(object o) => RuntimeHelpers.GetHashCode(o);
 }

 // ---- transpiler helpers ----

 internal static IEnumerable<CodeInstruction> Replace(IEnumerable<CodeInstruction> instructions, MethodInfo original, MethodInfo replacement, string where) {
  int replaced = 0;
  foreach (var i in instructions) {
   if ((i.opcode == OpCodes.Callvirt || i.opcode == OpCodes.Call) && i.operand is MethodInfo m && m == original) {
    var call = new CodeInstruction(OpCodes.Call, replacement);
    call.labels.AddRange(i.labels); call.blocks.AddRange(i.blocks);
    replaced++;
    yield return call;
    continue;
   }
   yield return i;
  }
  if (replaced != 1) Log.Warning("[RimCoop] Mod window watch: expected one " + original.Name + " call in " + where + ", found " + replaced + ".");
 }
}

[HarmonyPatch(typeof(Window), "InnerWindowOnGUI")]
static class ModWindowContentsPatch {
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
  ModWindowWatch.Replace(instructions, AccessTools.Method(typeof(Window), nameof(Window.DoWindowContents)), AccessTools.Method(typeof(ModWindowWatch), nameof(ModWindowWatch.WindowContents)), "Window.InnerWindowOnGUI");
}

/// <summary>The inspect tab's drawing callback (a lambda inside InspectTabBase.DoTabGUI).</summary>
[HarmonyPatch]
static class ModTabContentsPatch {
 static readonly MethodInfo fillTab = AccessTools.Method(typeof(InspectTabBase), "FillTab");
 static IEnumerable<MethodBase> TargetMethods() {
  foreach (var nested in typeof(InspectTabBase).GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public).Append(typeof(InspectTabBase)))
   foreach (var m in nested.GetMethods(AccessTools.allDeclared))
    if (m.Name.Contains("DoTabGUI") && m.Name != "DoTabGUI" && Calls(m)) yield return m;
 }
 static bool Calls(MethodBase m) {
  try { return PatchProcessor.GetOriginalInstructions(m).Any(i => i.operand is MethodInfo called && called == fillTab); } catch { return false; }
 }
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
  ModWindowWatch.Replace(instructions, fillTab, AccessTools.Method(typeof(ModWindowWatch), nameof(ModWindowWatch.TabContents)), "InspectTabBase.DoTabGUI");
}

[HarmonyPatch(typeof(WindowStack), nameof(WindowStack.Add))]
static class ModWindowChildPatch {
 static void Postfix(Window window) { if (window != null) { ModWindowWatch.OnAdd(window); EditWatch.OnAdd(window); } }
}

[HarmonyPatch(typeof(GameComponentUtility), nameof(GameComponentUtility.GameComponentOnGUI))]
static class ModGameComponentOnGuiPatch {
 static void Prefix(out ModWindowWatch.ComponentScope? __state) => __state = Current.Game == null ? null : ModWindowWatch.BeginComponents(Current.Game.components, nameof(GameComponent.GameComponentOnGUI), typeof(GameComponent));
 static void Finalizer(ModWindowWatch.ComponentScope? __state) => ModWindowWatch.EndComponents(__state);
}

[HarmonyPatch(typeof(MapComponentUtility), nameof(MapComponentUtility.MapComponentOnGUI))]
static class ModMapComponentOnGuiPatch {
 static void Prefix(Map map, out ModWindowWatch.ComponentScope? __state) => __state = map == null ? null : ModWindowWatch.BeginComponents(map.components, nameof(MapComponent.MapComponentOnGUI), typeof(MapComponent));
 static void Finalizer(ModWindowWatch.ComponentScope? __state) => ModWindowWatch.EndComponents(__state);
}

[HarmonyPatch(typeof(WorldComponentUtility), nameof(WorldComponentUtility.WorldComponentOnGUI))]
static class ModWorldComponentOnGuiPatch {
 static void Prefix(World world, out ModWindowWatch.ComponentScope? __state) => __state = world == null ? null : ModWindowWatch.BeginComponents(world.components, nameof(WorldComponent.WorldComponentOnGUI), typeof(WorldComponent));
 static void Finalizer(ModWindowWatch.ComponentScope? __state) => ModWindowWatch.EndComponents(__state);
}
}
