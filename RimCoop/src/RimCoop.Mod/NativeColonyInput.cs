using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>Shared test for the vanilla-UI bridges in this file.</summary>
internal static class ColonyInput {
 internal static bool Capture => Session.LockstepInputActive && !Session.ApplyingNativeSnapshot && NativeInputEvent.IsPlayerInput();
 internal static string MapOf(Map? map) => NativeInputEvent.MapOf(map);
 internal static string CurrentMap => NativeInputEvent.MapOf(Find.CurrentMap);
}

// ---- research tab ---------------------------------------------------------------------------

[HarmonyPatch(typeof(ResearchManager), nameof(ResearchManager.SetCurrentProject))]
static class NativeResearchStartPatch {
 static bool Prefix(ResearchProjectDef proj) {
  if (!ColonyInput.Capture || proj == null) return true;
  Session.SubmitLockstep(ActionKind.Research, 0, value: 1, def: proj.defName, mapId: ColonyInput.CurrentMap);
  return false;
 }
}

[HarmonyPatch(typeof(ResearchManager), nameof(ResearchManager.StopProject))]
static class NativeResearchStopPatch {
 static bool Prefix(ResearchProjectDef proj) {
  if (!ColonyInput.Capture || proj == null) return true;
  Session.SubmitLockstep(ActionKind.Research, 0, value: 0, def: proj.defName, mapId: ColonyInput.CurrentMap);
  return false;
 }
}

// ---- assign tab: policies and allowed areas -------------------------------------------------

[HarmonyPatch(typeof(Pawn_OutfitTracker), "set_CurrentApparelPolicy")]
static class NativeApparelPolicyPatch {
 static bool Prefix(Pawn_OutfitTracker __instance, ApparelPolicy value) => NativePolicyInput.Submit(__instance.pawn, PawnPolicyAction.Apparel, value);
}

[HarmonyPatch(typeof(Pawn_FoodRestrictionTracker), "set_CurrentFoodPolicy")]
static class NativeFoodPolicyPatch {
 static bool Prefix(Pawn_FoodRestrictionTracker __instance, FoodPolicy value) => NativePolicyInput.Submit(__instance.pawn, PawnPolicyAction.Food, value);
}

[HarmonyPatch(typeof(Pawn_DrugPolicyTracker), "set_CurrentPolicy")]
static class NativeDrugPolicyPatch {
 static bool Prefix(Pawn_DrugPolicyTracker __instance, DrugPolicy value) => NativePolicyInput.Submit(__instance.pawn, PawnPolicyAction.Drug, value);
}

/// <summary>The reading column of the assign tab. The command is the one for pawns outside a map: it takes any pawn.</summary>
[HarmonyPatch(typeof(Pawn_ReadingTracker), "set_CurrentPolicy")]
static class NativeReadingPolicyPatch {
 static readonly AccessTools.FieldRef<Pawn_ReadingTracker, Pawn> pawnRef = AccessTools.FieldRefAccess<Pawn_ReadingTracker, Pawn>("pawn");
 static bool Prefix(Pawn_ReadingTracker __instance, ReadingPolicy value) {
  var pawn = pawnRef(__instance);
  if (!ColonyInput.Capture || pawn == null || value == null) return true;
  OffMapPolicySync.Submit(pawn, value);
  return false;
 }
}

internal static class NativePolicyInput {
 internal static bool Submit(Pawn? pawn, PawnPolicyAction action, Policy? policy) {
  if (!ColonyInput.Capture || pawn == null || policy == null) return true;
  if (!pawn.Spawned) { OffMapPolicySync.Submit(pawn, policy); return false; }
  Session.SubmitLockstep(ActionKind.PawnPolicy, pawn.thingIDNumber, value: (int)action, def: PawnPolicyOrders.Key(policy), mapId: ColonyInput.MapOf(pawn.Map));
  return false;
 }
}

[HarmonyPatch(typeof(Pawn_PlayerSettings), "set_AreaRestrictionInPawnCurrentMap")]
static class NativeAreaRestrictionPatch {
 static readonly AccessTools.FieldRef<Pawn_PlayerSettings, Pawn> pawnRef = AccessTools.FieldRefAccess<Pawn_PlayerSettings, Pawn>("pawn");
 static bool Prefix(Pawn_PlayerSettings __instance, Area value) {
  if (!Session.LockstepInputActive || Session.ApplyingNativeSnapshot || !NativeInputEvent.IsPlayerPaint()) return true;
  var pawn = pawnRef(__instance);
  if (pawn == null) return true;
  if (!pawn.Spawned) return !OffMapAreaSync.Submit(pawn, value);
  if (NativeInputEvent.PaintedRecently("area:" + pawn.thingIDNumber + ":" + (value == null ? 0 : value.ID + 1))) return false;
  Session.SubmitLockstep(ActionKind.Area, pawn.thingIDNumber, value: (int)AreaAction.Assign, target: value == null ? 0 : value.ID + 1, mapId: ColonyInput.MapOf(pawn.Map));
  return false;
 }
}

/// <summary>
/// Allowed area of a pawn that is on a map but not spawned there (a baby being carried, a pawn in a cryptosleep
/// casket): the Area command looks among spawned pawns only, so it goes as a command of its own.
/// </summary>
internal static class OffMapAreaSync {
 const string Kind = "coop.offmaparea";

 internal static void Register() => ModSupport.Register(Kind, Apply);

 /// <summary>False when there is no map whose area could be set (the setter then changes nothing).</summary>
 internal static bool Submit(Pawn pawn, Area? area) {
  if (pawn.MapHeld == null || pawn.thingIDNumber <= 0) return false;
  string? address = area == null ? "" : EditAddress.Of(area);
  if (address == null) return false;
  if (!NativeInputEvent.PaintedRecently("area:" + pawn.thingIDNumber + ":" + (area == null ? 0 : area.ID + 1))) ModSupport.Submit(Kind, pawn.MapHeld, address, target: pawn.thingIDNumber);
  return true;
 }

 static string? Apply(Intent c) {
  if (!(EditAddress.FindThing(c.Target) is Pawn pawn) || pawn.Dead || pawn.playerSettings == null) return "This pawn no longer exists";
  Area? area = null;
  if (!string.IsNullOrEmpty(c.Option) && (area = EditAddress.Resolve(c.Option) as Area) == null) return "Allowed area no longer exists";
  pawn.playerSettings.AreaRestrictionInPawnCurrentMap = area;
  return null;
 }
}

// ---- area management dialog -----------------------------------------------------------------

[HarmonyPatch(typeof(AreaManager), nameof(AreaManager.TryMakeNewAllowed))]
static class NativeAreaCreatePatch {
 static readonly AccessTools.FieldRef<AreaManager, Map> mapRef = AccessTools.FieldRefAccess<AreaManager, Map>("map");
 static bool Prefix(AreaManager __instance, ref Area_Allowed area, ref bool __result) {
  if (!ColonyInput.Capture) return true;
  area = null!;
  __result = false;
  Session.SubmitLockstep(ActionKind.Area, 0, value: (int)AreaAction.Create, mapId: ColonyInput.MapOf(mapRef(__instance)));
  return false;
 }
}

[HarmonyPatch(typeof(Area), nameof(Area.Delete))]
static class NativeAreaDeletePatch {
 static bool Prefix(Area __instance) => NativeAreaInput.Submit(__instance, AreaAction.Delete);
}

[HarmonyPatch(typeof(Area), nameof(Area.Invert))]
static class NativeAreaInvertPatch {
 static bool Prefix(Area __instance) => NativeAreaInput.Submit(__instance, AreaAction.Invert);
}

internal static class NativeAreaInput {
 internal static bool Submit(Area area, AreaAction action) {
  if (!ColonyInput.Capture) return true;
  if (!(area is Area_Allowed)) return true;
  Session.SubmitLockstep(ActionKind.Area, 0, value: (int)action, target: area.ID + 1, mapId: ColonyInput.MapOf(area.Map));
  return false;
 }
}

// ---- zone gizmos --------------------------------------------------------------------------

[HarmonyPatch(typeof(Zone), nameof(Zone.Delete), new Type[0])]
static class NativeZoneDeletePatch {
 static bool Prefix(Zone __instance) {
  if (!ColonyInput.Capture) return true;
  Session.SubmitLockstep(ActionKind.Zone, 0, value: (int)ZoneAction.Delete, target: __instance.ID + 1, mapId: ColonyInput.MapOf(__instance.Map));
  return false;
 }
}

[HarmonyPatch(typeof(Zone_Growing), nameof(Zone_Growing.SetPlantDefToGrow))]
static class NativeZonePlantPatch {
 static bool Prefix(Zone_Growing __instance, ThingDef plantDef) {
  if (!ColonyInput.Capture || plantDef == null) return true;
  Session.SubmitLockstep(ActionKind.Zone, 0, value: (int)ZoneAction.Plant, def: plantDef.defName, target: __instance.ID + 1, mapId: ColonyInput.MapOf(__instance.Map));
  return false;
 }
}

[HarmonyPatch(typeof(Building_PlantGrower), nameof(Building_PlantGrower.SetPlantDefToGrow))]
static class NativeGrowerPlantPatch {
 static bool Prefix(Building_PlantGrower __instance, ThingDef plantDef) {
  if (!ColonyInput.Capture || plantDef == null || !__instance.Spawned) return true;
  Session.SubmitLockstep(ActionKind.Building, 0, value: (int)BuildingAction.Setting, def: BuildingOrders.KeyOf(__instance), stuff: "plant", target: __instance.thingIDNumber, mapId: ColonyInput.MapOf(__instance.Map), option: plantDef.defName);
  return false;
 }
}

// ---- bills tab ------------------------------------------------------------------------------

[HarmonyPatch(typeof(BillStack), nameof(BillStack.AddBill))]
static class NativeBillAddPatch {
 static readonly AccessTools.FieldRef<UniqueIDsManager, int> nextBillId = AccessTools.FieldRefAccess<UniqueIDsManager, int>("nextBillID");
 static readonly AccessTools.FieldRef<Bill, int> billLoadId = AccessTools.FieldRefAccess<Bill, int>("loadID");
 static bool Prefix(BillStack __instance, Bill bill) {
  if (!ColonyInput.Capture || bill == null) return true;
  // The bills tab created this bill locally and took a bill ID from the shared counter. Every peer
  // creates its own copy when the command runs, so give the ID back or the counters would diverge.
  ref int next = ref nextBillId(Find.UniqueIDsManager);
  int id = billLoadId(bill);
  if (id == next - 1) next--;
  else Log.Warning("[RimCoop] Bill ID " + id + " is not the last issued one; bill IDs may diverge.");
  // A pasted bill (or one a mod pre-configured) keeps its settings through the generic bill command.
  if (BillSync.TryAdd(__instance, bill, settingsOnlyIfChanged: true)) return false;
  if (__instance.billGiver is Building_WorkTable table && table.Spawned) {
   string style = bill.precept is Precept_ThingStyle precept ? ProductionOrders.StyleKey(precept) : "";
   Session.SubmitLockstep(ActionKind.Bill, 0, value: (int)BillAction.Add, def: bill.recipe.defName, target: table.thingIDNumber, mapId: ColonyInput.MapOf(table.Map), option: style);
   return false;
  }
  if (BillSync.TryAdd(__instance, bill, settingsOnlyIfChanged: false)) return false;
  Session.Notify("Adding operations and bills here is not synchronized in co-op yet");
  return false;
 }
}

[HarmonyPatch(typeof(BillStack), nameof(BillStack.Delete))]
static class NativeBillDeletePatch {
 static bool Prefix(BillStack __instance, Bill bill) {
  if (!ColonyInput.Capture || bill == null) return true;
  if (__instance.billGiver is Building_WorkTable table && table.Spawned) {
   Session.SubmitLockstep(ActionKind.Bill, 0, value: (int)BillAction.Delete, def: bill.recipe.defName, stuff: bill.GetUniqueLoadID(), target: table.thingIDNumber, mapId: ColonyInput.MapOf(table.Map));
   return false;
  }
  if (__instance.billGiver is Pawn patient && patient.Spawned && bill is Bill_Medical) {
   Session.SubmitLockstep(ActionKind.PawnCare, patient.thingIDNumber, value: (int)PawnCareAction.CancelOperation, def: PawnCareOrders.BillKey(bill), mapId: ColonyInput.MapOf(patient.Map));
   return false;
  }
  if (BillSync.TryDelete(__instance, bill)) return false;
  Session.Notify("Removing this bill is not synchronized in co-op yet");
  return false;
 }
}

[HarmonyPatch(typeof(BillStack), nameof(BillStack.Reorder))]
static class NativeBillReorderPatch {
 static bool Prefix(BillStack __instance, Bill bill, int offset) {
  if (!ColonyInput.Capture || bill == null) return true;
  if (offset != 1 && offset != -1) { if (!BillSync.TryReorder(__instance, bill, offset)) Session.Notify("Reordering this bill is not synchronized in co-op yet"); return false; }
  if (__instance.billGiver is Building_WorkTable table && table.Spawned) {
   Session.SubmitLockstep(ActionKind.Bill, 0, offset, value: (int)BillAction.Reorder, def: bill.recipe.defName, stuff: bill.GetUniqueLoadID(), target: table.thingIDNumber, mapId: ColonyInput.MapOf(table.Map));
   return false;
  }
  if (__instance.billGiver is Pawn patient && patient.Spawned && bill is Bill_Medical) {
   Session.SubmitLockstep(ActionKind.PawnCare, patient.thingIDNumber, offset, value: (int)PawnCareAction.ReorderOperation, def: PawnCareOrders.BillKey(bill), mapId: ColonyInput.MapOf(patient.Map));
   return false;
  }
  if (BillSync.TryReorder(__instance, bill, offset)) return false;
  Session.Notify("Reordering this bill is not synchronized in co-op yet");
  return false;
 }
}

// ---- windows and filters that edit state directly ----------------------------------------

/// <summary>
/// Item filters are edited in co-op inside the windows whose edits are recorded and sent as commands
/// (bill details, storage tab, policy dialogs, pens, auto-slaughter, wind turbine auto-cut: see
/// NativeEdits.cs). A filter drawn anywhere else (another mod's window or tab) is recorded the same way
/// when the object holding it can be named on every peer: a field of the window, of the selected thing
/// or of one of its comps. Otherwise it is shown with a note instead.
/// </summary>
[HarmonyPatch(typeof(ThingFilterUI), nameof(ThingFilterUI.DoThingFilterConfigWindow))]
static class NativeThingFilterGuardPatch {
 static bool Prefix(Rect rect, ThingFilter filter, out EditWatch.Scope? __state) {
  __state = null;
  if (!Session.LockstepInputActive || Session.InSimulation || EditWatch.Depth > 0) return true;
  var owner = OwnerOf(filter);
  if (owner != null) { __state = EditWatch.Begin(owner); if (__state != null) return true; }
  Widgets.Label(rect.ContractedBy(4f), CoopUi.T("Ui.InCoOpThisItem"));
  return false;
 }
 static Exception? Finalizer(EditWatch.Scope? __state, Exception? __exception) { EditWatch.End(__state); return __exception; }

 sealed class ReferenceComparer : IEqualityComparer<object> {
  internal static readonly ReferenceComparer Instance = new ReferenceComparer();
  public new bool Equals(object a, object b) => ReferenceEquals(a, b);
  public int GetHashCode(object o) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o);
 }
 static readonly Dictionary<Type, FieldInfo[]> refFields = new Dictionary<Type, FieldInfo[]>();
 static FieldInfo[] RefFields(Type t) {
  if (refFields.TryGetValue(t, out var found)) return found;
  var list = new List<FieldInfo>();
  for (var x = t; x != null && x != typeof(object); x = x.BaseType)
   foreach (var f in x.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
    if (!f.FieldType.IsValueType && f.FieldType != typeof(string) && !typeof(Delegate).IsAssignableFrom(f.FieldType)) list.Add(f);
  return refFields[t] = list.ToArray();
 }

 static bool Holds(object o, ThingFilter filter) => RefFields(o.GetType()).Any(f => ReferenceEquals(f.GetValue(o), filter));

 internal static object? OwnerOf(ThingFilter filter) {
  if (filter == null) return null;
  var candidates = new List<object>();
  var window = Find.WindowStack.currentlyDrawnWindow;
  if (window != null) foreach (var f in RefFields(window.GetType())) { var v = f.GetValue(window); if (v != null) candidates.Add(v); }
  if (Find.Selector.SingleSelectedThing is Thing thing) {
   candidates.Add(thing);
   if (thing is ThingWithComps twc) candidates.AddRange(twc.AllComps);
  }
  // The nearest object holding the filter that every peer can name: the candidates themselves, then
  // what they refer to (storage settings, a storage group and its settings...), three levels deep.
  var seen = new HashSet<object>(candidates.Select(c => (object)c), ReferenceComparer.Instance);
  var level = candidates;
  for (int depth = 0; depth < 3 && level.Count > 0; depth++) {
   foreach (var c in level) if (EditAddress.Of(c) != null && Holds(c, filter)) return c;
   var next = new List<object>();
   foreach (var c in level)
    foreach (var f in RefFields(c.GetType())) {
     var v = f.GetValue(c);
     if (v == null || v is Map || v is Def || v is System.Collections.IEnumerable || depth > 0 && v is Thing || !seen.Add(v)) continue;
     next.Add(v);
    }
   level = next;
  }
  return null;
 }
}

// ---- settings written as plain fields -------------------------------------------------------

/// <summary>
/// Medical care, hostility response, self-tend, manual work priorities and growing-zone toggles are
/// plain fields that vanilla widgets assign directly. After every step batch their values are
/// recorded; a later difference can only come from local UI, so it is undone and sent as a command.
/// </summary>
internal static class LocalEditWatcher {
 struct PawnSettings { public Map? Map; public int Medical, Hostility; public bool SelfTend; }
 struct ZoneToggles { public Map Map; public bool Sow, Cut; }
 static readonly Dictionary<Pawn, PawnSettings> pawns = new Dictionary<Pawn, PawnSettings>();
 static readonly Dictionary<Zone_Growing, ZoneToggles> zones = new Dictionary<Zone_Growing, ZoneToggles>();
 static bool? manualPriorities;
 static Game? recordedGame;
 static float lastInput, nextIdleScan;
 static readonly Dictionary<string, int> playSettings = new Dictionary<string, int>();

 /// <summary>Input that did not come through Unity's Input (QA probes driving the interface code): the edits it makes are scanned every frame for the next half second.</summary>
 internal static void NoteInput() => lastInput = Time.realtimeSinceStartup;

 internal static void Clear() { FieldWatcher.Clear(); pawns.Clear(); zones.Clear(); manualPriorities = null; playSettings.Clear(); recordedGame = null; lastInput = nextIdleScan = 0f; }

 static bool Ours(Pawn p) => p.playerSettings != null && (p.Faction == Faction.OfPlayer || p.HostFaction == Faction.OfPlayer);

 // Not only spawned pawns: the assign tab also lists colonists in caravans, in caskets or being carried.
 static IEnumerable<Pawn> Watched(Map map) => map.mapPawns.AllPawns.Where(Ours).Concat(Held(map));

 static IEnumerable<Pawn> Travelling() => PawnsFinder.AllCaravansAndTravellingTransporters_Alive.Where(Ours);

 /// <summary>A pawn the watcher sees but that is not spawned: held on this map or travelling.</summary>
 internal static Pawn? Unspawned(Map map, int id) => Watched(map).Concat(Travelling()).FirstOrDefault(p => !p.Spawned && p.thingIDNumber == id);

 /// <summary>Entities on holding platforms: not spawned themselves, and their tab sets their medical care.</summary>
 internal static IEnumerable<Pawn> Held(Map map) => ModsConfig.AnomalyActive
  ? map.listerThings.ThingsInGroup(ThingRequestGroup.EntityHolder).OfType<Building_HoldingPlatform>().Select(h => h.HeldPawn).Where(p => p != null && p.playerSettings != null)
  : Enumerable.Empty<Pawn>();

 /// <summary>Records the shared state; called right after a batch is applied.</summary>
 internal static void Record() {
  FieldWatcher.Record();
  if (Current.Game == null) return;
  pawns.Clear(); zones.Clear(); recordedGame = Current.Game;
  foreach (var map in Find.Maps) {
   foreach (var p in Watched(map)) pawns[p] = Settings(p, map);
   foreach (var z in map.zoneManager.AllZones.OfType<Zone_Growing>()) zones[z] = new ZoneToggles { Map = map, Sow = z.allowSow, Cut = z.allowCut };
  }
  foreach (var p in Travelling()) pawns[p] = Settings(p, null);
  manualPriorities = Find.PlaySettings.useWorkPriorities;
  playSettings.Clear();
  foreach (var name in WorkOrders.SharedPlaySettings) playSettings[name] = WorkOrders.ReadPlaySetting(name);
 }

 static PawnSettings Settings(Pawn p, Map? map) => new PawnSettings { Map = map, Medical = (int)p.playerSettings.medCare, Hostility = (int)p.playerSettings.hostilityResponse, SelfTend = p.playerSettings.selfTend };

 /// <summary>Turns local edits made since the last batch into commands. Called once per frame outside the simulation.</summary>
 internal static void Check() {
  // After a reload the recorded pawns and zones belong to the previous game.
  if (Current.ProgramState != ProgramState.Playing || Current.Game == null || Current.Game != recordedGame
      || Session.ApplyingNativeSnapshot || LongEventHandler.AnyEventNowOrWaiting || Session.InSimulation
      || !Session.LockstepInputActive || manualPriorities == null) return;
  var maps = Find.Maps;
  var sharedPlaySettings = Find.PlaySettings;
  if (maps == null || sharedPlaySettings == null) return;
  // The scan reads every colonist's settings through reflection, which costs a lot with hundreds of pawns. A player's
  // edit always comes with input (mouse, keys, wheel), so the full scan runs every frame only around input and
  // otherwise every two seconds (for another mod changing a setting by itself).
  float clock = Time.realtimeSinceStartup;
  if (Input.anyKey || Input.GetMouseButton(0) || Input.GetMouseButton(1) || Input.GetMouseButton(2) || Input.GetMouseButtonUp(0) || Input.GetMouseButtonUp(1) || Input.GetMouseButtonUp(2) || Input.mouseScrollDelta != Vector2.zero) lastInput = clock;
  if (clock - lastInput > 0.5f && clock < nextIdleScan) return;
  if (clock - lastInput > 0.5f) nextIdleScan = clock + 2f;
  FieldWatcher.Check();
  foreach (var entry in pawns.ToArray()) {
   var p = entry.Key; var s = entry.Value;
   // A map can be removed while the Game instance stays the same. Thing.Map/Spawned read the
   // global map list by index, so confirm the recorded map is still present before using them.
   if (s.Map != null && !maps.Contains(s.Map) || p.Destroyed || p.MapHeld != s.Map || p.playerSettings == null) continue;
   var ps = p.playerSettings; string map = ColonyInput.MapOf(s.Map ?? Find.CurrentMap ?? Find.AnyPlayerHomeMap);
   if ((int)ps.medCare != s.Medical) { int wanted = (int)ps.medCare; ps.medCare = (MedicalCareCategory)s.Medical; Session.SubmitLockstep(ActionKind.PawnPolicy, p.thingIDNumber, wanted, value: (int)PawnPolicyAction.Medical, mapId: map); }
   if ((int)ps.hostilityResponse != s.Hostility) { int wanted = (int)ps.hostilityResponse; ps.hostilityResponse = (HostilityResponseMode)s.Hostility; Session.SubmitLockstep(ActionKind.PawnPolicy, p.thingIDNumber, wanted, value: (int)PawnPolicyAction.Hostility, mapId: map); }
   if (ps.selfTend != s.SelfTend) { bool wanted = ps.selfTend; ps.selfTend = s.SelfTend; Session.SubmitLockstep(ActionKind.PawnPolicy, p.thingIDNumber, wanted ? 1 : 0, value: (int)PawnPolicyAction.SelfTend, mapId: map); }
  }
  foreach (var entry in zones.ToArray()) {
   var z = entry.Key; var s = entry.Value;
   if (!maps.Contains(s.Map) || !s.Map.zoneManager.AllZones.Contains(z)) continue;
   string map = ColonyInput.MapOf(s.Map);
   if (z.allowSow != s.Sow) { bool wanted = z.allowSow; z.allowSow = s.Sow; Session.SubmitLockstep(ActionKind.Zone, wanted ? 1 : 0, value: (int)ZoneAction.Sow, target: z.ID + 1, mapId: map); }
   if (z.allowCut != s.Cut) { bool wanted = z.allowCut; z.allowCut = s.Cut; Session.SubmitLockstep(ActionKind.Zone, wanted ? 1 : 0, value: (int)ZoneAction.Harvest, target: z.ID + 1, mapId: map); }
  }
  if (sharedPlaySettings.useWorkPriorities != manualPriorities.Value) {
   bool wanted = sharedPlaySettings.useWorkPriorities;
   sharedPlaySettings.useWorkPriorities = manualPriorities.Value;
   Session.SubmitLockstep(ActionKind.WorkMode, 0, value: wanted ? 1 : 0, mapId: ColonyInput.CurrentMap);
  }
  foreach (var entry in playSettings.ToArray()) {
   int now = WorkOrders.ReadPlaySetting(entry.Key);
   if (now == entry.Value) continue;
   var field = typeof(PlaySettings).GetField(entry.Key);
   if (field == null) continue;
   field.SetValue(sharedPlaySettings, field.FieldType == typeof(bool) ? (object)(entry.Value == 1) : Enum.ToObject(field.FieldType, entry.Value));
   Session.SubmitLockstep(ActionKind.WorkMode, 0, value: now, def: entry.Key, mapId: ColonyInput.CurrentMap);
  }
 }
}
}
