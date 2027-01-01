using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using Verse;
using Verse.Sound;

namespace RimCoop {
/// <summary>
/// Co-op support for Allow Tool (UnlimitedHugs.AllowTool, 3.14 for RimWorld 1.6). Everything is
/// reached by name: RimCoop does not reference the mod, and none of this applies when it is not active.
///
/// What the mod does and how it is synchronized:
/// - its tools (allow, forbid, haul urgently, finish off, harvest fully grown) are designators: a
///   click on a thing and the buttons on selected things go through the generic designator bridge;
///   a drag is collected by the mod's own dragger (the cells argument is empty), so the dragged area
///   travels as one command and every peer designates the same things ("allowtool.drag");
/// - "allow all" acts on the whole map when it is selected ("allowtool.allowall");
/// - strip mining places Mine designations from its own grid ("allowtool.mine");
/// - right-click menus on order buttons and the context hotkey ("allow all visible", "haul all
///   urgently", "cancel blueprints", "mine connected ores", …) become one command each with the
///   area this player sees, the selection and the modifier keys ("allowtool.context");
/// - select similar only changes this player's selection: it stays local;
/// - party hunting: the toggle is a pawn button (generic gizmo replay); its right-click options
///   change shared world settings ("allowtool.hunt");
/// - urgent hauling caches its list of things by wall-clock time; in co-op the work giver reads a
///   list computed from the shared state once per tick;
/// - HugsLib's Shift/Ctrl helpers read the keyboard directly; in the simulation they answer with
///   the keys sent with the command (or "not held");
/// - the settings that change the simulation are compared when a player joins (SharedSettings).
/// </summary>
internal static class AllowToolSupport {
 internal const string PackageId = "UnlimitedHugs.AllowTool";
 const char Sep = '\u001f';

 // ---- reflection (resolved once, on first use) ----

 static Type? T(string name) => AccessTools.TypeByName(name);
 internal static readonly Type? EntryType = T("AllowTool.Context.BaseContextMenuEntry");
 internal static readonly Type? SelectableType = T("AllowTool.Designator_SelectableThings");
 internal static readonly Type? SelectSimilarType = T("AllowTool.Designator_SelectSimilar");
 static readonly Type? UnlimitedType = T("AllowTool.Designator_UnlimitedDragger");
 static readonly Type? DraggerType = T("AllowTool.UnlimitedAreaDragger");
 static readonly Type? AllowAllType = T("AllowTool.Designator_AllowAll");
 static readonly Type? ControllerType = T("AllowTool.AllowToolController");

 static readonly MethodInfo? activate = EntryType == null ? null : AccessTools.Method(EntryType, "Activate", new[] { typeof(Designator), typeof(Map) });
 static readonly PropertyInfo? draggerProp = UnlimitedType == null ? null : AccessTools.Property(UnlimitedType, "Dragger");
 static readonly PropertyInfo? selectedAreaProp = DraggerType == null ? null : AccessTools.Property(DraggerType, "SelectedArea");
 internal static readonly MethodInfo? AllowAllMethod = AllowAllType == null ? null : AccessTools.Method(AllowAllType, "AllowAllTheThings");

 internal static void Register() {
  ModSupport.Register("allowtool.context", ApplyContext);
  ModSupport.Register("allowtool.drag", ApplyDrag);
  ModSupport.Register("allowtool.allowall", ApplyAllowAll);
  ModSupport.Register("allowtool.mine", ApplyMine);
  ModSupport.Register("allowtool.hunt", ApplyHunt);
  DesignatorHooks.All.Add(DesignatorHook);
 }

 // ---- area and keys of the issuing player ----

 /// <summary>The visible area of the player whose right-click menu action replays.</summary>
 internal static CellRect? VisibleOverride;

 static string EncodeRect(CellRect r) => string.Join(",", new[] { r.minX, r.minZ, r.maxX, r.maxZ }.Select(v => v.ToString(CultureInfo.InvariantCulture)));
 static bool TryRect(string text, out CellRect rect) {
  rect = CellRect.Empty;
  var p = text.Split(',');
  if (p.Length != 4) return false;
  var v = new int[4];
  for (int i = 0; i < 4; i++) if (!int.TryParse(p[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out v[i])) return false;
  rect = new CellRect { minX = v[0], minZ = v[1], maxX = v[2], maxZ = v[3] };
  return true;
 }

 internal static bool Sending => Session.LockstepInputActive && !Session.InSimulation && ModSupport.Replaying == 0 && !Session.ApplyingNativeSnapshot;

 // ---- right-click menu actions and the context hotkey ----

 /// <summary>Selection tools and the strip-mine picker only change this player's UI.</summary>
 static bool LocalEntry(Type entry) => entry.Name.StartsWith("MenuEntry_SelectSimilar", StringComparison.Ordinal) || entry.Name == "MenuEntry_MineSelectStripMine";

 /// <summary>BaseContextMenuEntry.ActivateAndHandleResult: false when the action was sent as a command.</summary>
 internal static bool CaptureContext(object entry, Designator designator) {
  if (!Sending || LocalEntry(entry.GetType())) return true;
  var map = Find.CurrentMap;
  if (map == null) return true;
  string? key = DesignatorRegistry.KeyOf(designator);
  if (key == null) { Session.Notify("This Allow Tool action is not synchronized in co-op yet; it was not applied"); return false; }
  CellRect visible;
  try { visible = AllowToolUtilityVisibleRect(); } catch { visible = CellRect.WholeMap(map); }
  ModSupport.Submit("allowtool.context", map, entry.GetType().FullName + Sep + key + Sep + EncodeRect(visible), stuff: GizmoInput.EncodeSelection(), modifiers: ModSupport.Modifiers());
  return false;
 }

 static readonly MethodInfo? visibleRect = AccessTools.Method(T("AllowTool.AllowToolUtility"), "GetVisibleMapRect");
 static CellRect AllowToolUtilityVisibleRect() => (CellRect)visibleRect!.Invoke(null, null);

 static string? ApplyContext(Intent c) {
  var p = c.Option.Split(Sep);
  if (p.Length != 3 || !TryRect(p[2], out var rect)) return "Invalid command";
  var type = GenTypes.GetTypeInAnyAssembly(p[0]);
  if (type == null || EntryType == null || activate == null || !EntryType.IsAssignableFrom(type) || type.IsAbstract || LocalEntry(type)) return "Unknown Allow Tool action";
  var map = Find.CurrentMap;
  if (map == null) return "Map no longer exists";
  string? result = null;
  GizmoInput.WithSelection(c.Stuff, () => {
   var designator = DesignatorRegistry.Resolve(p[1]);
   if (designator == null) { result = "Designator unavailable on this peer"; return; }
   object entry;
   try { entry = Activator.CreateInstance(type, true); } catch { result = "Unknown Allow Tool action"; return; }
   var previous = VisibleOverride;
   VisibleOverride = rect;
   try {
    var outcome = activate.Invoke(entry, new object[] { designator, map });
    if (outcome != null && Session.IsLocalScope(c.Scope)) AccessTools.Method(outcome.GetType(), "ShowMessage")?.Invoke(outcome, null);
   } catch (TargetInvocationException e) { result = "Allow Tool action failed: " + e.InnerException?.Message; }
   finally { VisibleOverride = previous; }
  });
  return result;
 }

 // ---- dragged areas of the thing tools ----

 static DesignatorHook DesignatorHook(Designator designator, string method, object[] args) {
  if (SelectSimilarType != null && SelectSimilarType.IsInstanceOfType(designator)) return RimCoop.DesignatorHook.Local;
  if (method == "DesignateMultiCell" && SelectableType != null && SelectableType.IsInstanceOfType(designator)) {
   var map = Find.CurrentMap;
   var dragger = draggerProp?.GetValue(designator);
   if (map == null || dragger == null || selectedAreaProp == null) return RimCoop.DesignatorHook.Local;
   var area = ((CellRect)selectedAreaProp.GetValue(dragger)).ClipInsideMap(map);
   if (area.Area == 0) return RimCoop.DesignatorHook.Local;   // nothing selected: the mod only shows its "nothing to do" message
   string? key = DesignatorRegistry.KeyOf(designator);
   if (key == null) return RimCoop.DesignatorHook.None;
   ModSupport.Submit("allowtool.drag", map, key + Sep + EncodeRect(area), modifiers: ModSupport.Modifiers());
   return RimCoop.DesignatorHook.Handled;
  }
  return RimCoop.DesignatorHook.None;
 }

 static string? ApplyDrag(Intent c) {
  var p = c.Option.Split(Sep);
  if (p.Length != 2 || !TryRect(p[1], out var rect)) return "Invalid command";
  var designator = DesignatorRegistry.Resolve(p[0]);
  if (designator == null || SelectableType == null || !SelectableType.IsInstanceOfType(designator)) return "Designator unavailable on this peer";
  var dragger = draggerProp?.GetValue(designator);
  var setter = selectedAreaProp?.GetSetMethod(true);
  if (dragger == null || setter == null) return "Allow Tool has changed; this action cannot be replayed";
  // The designator may be this player's own selected tool: its own drag in progress is put back afterwards.
  var previous = selectedAreaProp!.GetValue(dragger);
  setter.Invoke(dragger, new object[] { rect });
  try { designator.DesignateMultiCell(new List<IntVec3>()); }
  finally { setter.Invoke(dragger, new[] { previous }); }
  return null;
 }

 // ---- allow all ----

 internal static bool CaptureAllowAll(Designator designator) {
  if (!Sending) return true;
  var map = Find.CurrentMap;
  string? key = DesignatorRegistry.KeyOf(designator);
  if (map == null || key == null) return true;
  ModSupport.Submit("allowtool.allowall", map, key, modifiers: ModSupport.Modifiers());
  return false;
 }

 static string? ApplyAllowAll(Intent c) {
  var designator = DesignatorRegistry.Resolve(c.Option);
  if (designator == null || AllowAllMethod == null || AllowAllType == null || !AllowAllType.IsInstanceOfType(designator)) return "Designator unavailable on this peer";
  AllowAllMethod.Invoke(designator, null);
  return null;
 }

 // ---- strip mining ----

 internal static bool CaptureMine(IEnumerable<IntVec3> cells) {
  // The mod commits a strip-mine area from its own update loop, outside any input event.
  if (!Sending) return true;
  var map = Find.CurrentMap;
  if (map == null) return true;
  var list = cells.Where(c => c.InBounds(map)).Select(c => new BatchTarget { X = c.x, Z = c.z }).ToList();
  for (int i = 0; i < list.Count; i += TargetList.MaxEntries)
   ModSupport.Submit("allowtool.mine", map, TargetList.Encode(list.GetRange(i, Math.Min(TargetList.MaxEntries, list.Count - i))));
  return false;
 }

 static string? ApplyMine(Intent c) {
  var map = Find.CurrentMap;
  if (map == null) return "Map no longer exists";
  List<BatchTarget> targets;
  try { targets = TargetList.Decode(c.Option); } catch (InvalidDataException) { return "Invalid target list"; }
  // Same as the mod's own DesignateCells: a Mine designation on every listed cell that has none.
  var manager = map.designationManager;
  foreach (var t in targets) {
   if (t.IsThing) continue;
   var cell = new IntVec3(t.X, 0, t.Z);
   if (!cell.InBounds(map) || manager.DesignationAt(cell, DesignationDefOf.Mine) != null) continue;
   manager.AddDesignation(new Designation(cell, DesignationDefOf.Mine));
  }
  return null;
 }

 // ---- party hunting options (right-click on the party hunt button) ----

 static readonly string[] HuntSettings = { "AutoFinishOff", "HuntDesignatedOnly", "UnforbidDrops" };

 static object? PartyHuntSettings() {
  var controller = ControllerType == null ? null : AccessTools.Property(ControllerType, "Instance")?.GetValue(null);
  var world = controller == null ? null : AccessTools.Property(controller.GetType(), "WorldSettings")?.GetValue(controller);
  return world == null ? null : AccessTools.Property(world.GetType(), "PartyHunt")?.GetValue(world);
 }

 /// <summary>Command_PartyHunt.RightClickFloatMenuOptions: each checkbox option sends the new value instead of setting it here.</summary>
 internal static IEnumerable<FloatMenuOption> WrapHuntOptions(IEnumerable<FloatMenuOption> options) {
  int index = 0;
  foreach (var option in options) {
   int setting = index++;
   if (setting < HuntSettings.Length && option.action != null) {
    var original = option.action;
    option.action = () => {
     if (!Sending) { original(); return; }
     var settings = PartyHuntSettings();
     var prop = settings == null ? null : AccessTools.Property(settings.GetType(), HuntSettings[setting]);
     if (prop == null) return;
     bool value = !(bool)prop.GetValue(settings);
     ModSupport.Submit("allowtool.hunt", Find.CurrentMap, value ? "1" : "0", target: setting);
     (value ? SoundDefOf.Checkbox_TurnedOn : SoundDefOf.Checkbox_TurnedOff).PlayOneShotOnCamera();
    };
   }
   yield return option;
  }
 }

 static string? ApplyHunt(Intent c) {
  if (c.Target < 0 || c.Target >= HuntSettings.Length || (c.Option != "0" && c.Option != "1")) return "Invalid command";
  var settings = PartyHuntSettings();
  var prop = settings == null ? null : AccessTools.Property(settings.GetType(), HuntSettings[c.Target]);
  if (prop == null) return "Allow Tool has changed; this setting cannot be replayed";
  prop.SetValue(settings, c.Option == "1");
  return null;
 }

 // ---- urgent hauling list, the same on every peer ----

 static DesignationDef? haulUrgently;
 // Weak by map: a map of a game that is over takes its list with it.
 static System.Runtime.CompilerServices.ConditionalWeakTable<Map, Tuple<int, List<Thing>>> haulCache = new System.Runtime.CompilerServices.ConditionalWeakTable<Map, Tuple<int, List<Thing>>>();
 internal static void ForgetHaulCache() => haulCache = new System.Runtime.CompilerServices.ConditionalWeakTable<Map, Tuple<int, List<Thing>>>();

 /// <summary>
 /// Things designated for urgent hauling that still need hauling, in the map's own order: the mod's
 /// list, without its one-second wall-clock cache. Inside the simulation it is computed once per tick
 /// (and again after a new designation), so every peer's work givers see the same list.
 /// </summary>
 internal static IReadOnlyList<Thing> UrgentHaulables(Map map) {
  int tick = Find.TickManager.TicksGame;
  if (Session.InSimulation && haulCache.TryGetValue(map, out var cached) && cached.Item1 == tick) return cached.Item2;
  haulUrgently ??= DefDatabase<DesignationDef>.GetNamedSilentFail("HaulUrgentlyDesignation");
  var designated = new HashSet<Thing>();
  var all = map.designationManager.AllDesignations;
  for (int i = 0; i < all.Count; i++) if (all[i].def == haulUrgently && all[i].target.Thing != null) designated.Add(all[i].target.Thing);
  var result = new List<Thing>();
  if (designated.Count > 0) foreach (var t in map.listerHaulables.ThingsPotentiallyNeedingHauling()) if (designated.Contains(t)) result.Add(t);
  if (Session.InSimulation) { haulCache.Remove(map); haulCache.Add(map, Tuple.Create(tick, result)); }
  return result;
 }

 // ---- settings compared on join ----

 /// <summary>
 /// Allow Tool settings that change the simulation (the rest — hotkeys, menus, icons, window
 /// positions — are personal). They live in HugsLib's shared file; a missing entry is the default.
 /// </summary>
 static readonly (string key, string fallback)[] SimSettings = {
  ("haulUrgentlyWorktype", "true"), ("finishOffWorktype", "false"), ("finishOffSkill", "true"), ("finishOffUnforbids", "true"), ("partyHunt", "true"),
 };

 internal static IEnumerable<KeyValuePair<string, string>> SharedSettings() {
  XElement? pack = null;
  try {
   string path = Path.Combine(Path.Combine(GenFilePaths.SaveDataFolderPath, "HugsLib"), "ModSettings.xml");
   if (File.Exists(path)) pack = XDocument.Load(path).Root?.Element("AllowTool");
  } catch (Exception e) { Log.Warning("[RimCoop] Could not read Allow Tool settings: " + e.Message); }
  var values = SimSettings.Select(s => s.key + "=" + ((pack?.Element(s.key)?.Value ?? s.fallback).Trim().ToLowerInvariant()));
  yield return new KeyValuePair<string, string>(PackageId + "/HugsLib", string.Join(";", values));
 }
}

// ---- patches (applied only when Allow Tool is active) ----

[ForMod(AllowToolSupport.PackageId)]
[HarmonyPatch]
static class AllowToolContextPatch {
 static MethodBase TargetMethod() => AccessTools.Method(AllowToolSupport.EntryType, "ActivateAndHandleResult", new[] { typeof(Designator) });
 static bool Prefix(object __instance, Designator designator) => AllowToolSupport.CaptureContext(__instance, designator);
}

[ForMod(AllowToolSupport.PackageId)]
[HarmonyPatch]
static class AllowToolVisibleRectPatch {
 static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("AllowTool.AllowToolUtility"), "GetVisibleMapRect");
 static bool Prefix(ref CellRect __result) {
  if (AllowToolSupport.VisibleOverride is not CellRect r) return true;
  __result = r;
  return false;
 }
}

[ForMod(AllowToolSupport.PackageId)]
[HarmonyPatch]
static class AllowToolAllowAllPatch {
 static MethodBase TargetMethod() => AllowToolSupport.AllowAllMethod!;
 static bool Prefix(Designator __instance) => AllowToolSupport.CaptureAllowAll(__instance);
}

[ForMod(AllowToolSupport.PackageId)]
[HarmonyPatch]
static class AllowToolStripMinePatch {
 static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("AllowTool.Designator_StripMine"), "DesignateCells");
 static bool Prefix(IEnumerable<IntVec3> targetCells) => AllowToolSupport.CaptureMine(targetCells);
}

[ForMod(AllowToolSupport.PackageId)]
[HarmonyPatch]
static class AllowToolPartyHuntOptionsPatch {
 static MethodBase TargetMethod() => AccessTools.PropertyGetter(AccessTools.TypeByName("AllowTool.Command_PartyHunt"), "RightClickFloatMenuOptions");
 static void Postfix(ref IEnumerable<FloatMenuOption> __result) => __result = AllowToolSupport.WrapHuntOptions(__result);
}

[ForMod(AllowToolSupport.PackageId)]
[HarmonyPatch]
static class AllowToolUrgentHaulPatch {
 // Only older builds cache the list by screen frames; newer ones walk the designations each time and need nothing.
 static MethodBase? Target => AccessTools.TypeByName("AllowTool.WorkGiver_HaulUrgently") is Type giver ? AccessTools.DeclaredMethod(giver, "GetHaulablesForPawn") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix(Pawn pawn, ref IReadOnlyList<Thing> __result) {
  if (!Session.LockstepControllingClock || pawn?.Map == null) return true;
  __result = AllowToolSupport.UrgentHaulables(pawn.Map);
  return false;
 }
}

/// <summary>
/// "Haul urgently" with Shift held makes colonists drop their jobs for the hauling. The vanilla button
/// on selected things calls Finalize on the clicking player's computer right after sending the
/// designation; the replay finalizes on every peer (with the sent Shift), so the local call is skipped.
/// </summary>
[ForMod(AllowToolSupport.PackageId)]
[HarmonyPatch]
static class AllowToolHaulUrgentlyFinalizePatch {
 static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("AllowTool.Designator_HaulUrgently"), "FinalizeDesignationSucceeded");
 static bool Prefix() => !AllowToolSupport.Sending;
}

/// <summary>A new urgent-haul designation clears the mod's cache; the co-op list follows.</summary>
[ForMod(AllowToolSupport.PackageId)]
[HarmonyPatch]
static class AllowToolUrgentHaulCachePatch {
 static bool Prepare() => AccessTools.TypeByName("AllowTool.HaulUrgentlyCacheHandler") != null;
 static IEnumerable<MethodBase> TargetMethods() {
  var type = AccessTools.TypeByName("AllowTool.HaulUrgentlyCacheHandler");
  foreach (var name in new[] { "ClearCacheForMap", "ClearCacheForAllMaps" }) { var m = AccessTools.Method(type, name); if (m != null) yield return m; }
 }
 static void Postfix() => AllowToolSupport.ForgetHaulCache();
}

/// <summary>HugsLib's Shift/Ctrl helpers: the keys of the command being replayed, never this keyboard inside the simulation.</summary>
[ForMod("UnlimitedHugs.HugsLib")]
[HarmonyPatch]
static class HugsLibModifierKeysPatch {
 static IEnumerable<MethodBase> TargetMethods() {
  var type = AccessTools.TypeByName("HugsLib.Utils.HugsLibUtility");
  var shift = AccessTools.PropertyGetter(type, "ShiftIsHeld");
  var control = AccessTools.PropertyGetter(type, "ControlIsHeld");
  if (shift != null) yield return shift;
  if (control != null) yield return control;
 }
 static bool Prefix(MethodBase __originalMethod, ref bool __result) {
  var held = ModSupport.HeldOverride(__originalMethod.Name == "get_ShiftIsHeld" ? 1 : 2);
  if (held == null) return true;
  __result = held.Value;
  return false;
 }
}
}
