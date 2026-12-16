using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RimCoop {
/// <summary>
/// Small fixes for mods that would make the players' games drift apart, each one only when its mod is
/// loaded:
///  - Blood Animations: shell casings appear only where a player's camera looks and its blood flecks
///    draw random numbers; both are kept out of the shared random stream, and filth made by a flying
///    blood fleck (a picture that is not saved and exists only where it was drawn) is not made in co-op;
///  - Choose Where To Land: arriving pods opened a targeting cursor on every computer from inside the
///    simulation; in co-op they land near the colony, as the mod does when the cursor is cancelled;
///  - Prisoner Management Panel: the automatic gene extraction ran on the map the player looks at, with
///    a timer that is not saved; in co-op it runs on every map on a fixed schedule;
///  - clock-dependent decisions of some mods are in ClockFixes.cs;
///  - Smarter Construction, The News, Ariandel Library: static state that survives loading a save is set
///    the same way on every peer on every game load.
/// </summary>
internal static class ModFixes {
 internal const string BloodAnimations = "Fuu.BloodAnimations";
 internal const string ChooseWhereToLand = "kearril.ChooseWhereToLand";
 internal const string PrisonerPanel = "radio14.PrisonerManagementPanel";
 internal const string SmarterConstruction = "dhultgren.smarterconstruction";
 internal const string TheNews = "xwe1ss.thenews";
 internal const string AriandelLibrary = "Ariandel.AriandelLibrary";
 internal const string VehicleFramework = ModMapFixes.VehicleFramework;

 internal static IEnumerable<MethodBase> DeclaredMethods(string typeName, params string[] names) {
  var type = AccessTools.TypeByName(typeName);
  if (type == null) yield break;
  foreach (var m in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly)) {
   if (m.IsAbstract || m.ContainsGenericParameters || m.GetMethodBody() == null || PatchSafety.ReturnsStruct(m)) continue;
   if (names.Length == 0 || names.Contains(m.Name)) yield return m;
  }
  if (names.Length == 0 || names.Contains(".ctor"))
   foreach (var c in type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
    if (c.GetMethodBody() != null) yield return c;
 }

 /// <summary>FilthMaker.TryMakeFilth called from a visual effect: not in co-op.</summary>
 internal static bool VisualFilth(IntVec3 c, Map map, ThingDef filthDef, int count, FilthSourceFlags additionalFlags, bool shouldPropagate) {
  if (Session.LockstepControllingClock) return false;
  return FilthMaker.TryMakeFilth(c, map, filthDef, count, additionalFlags, shouldPropagate);
 }
}

// ---- Blood Animations ---------------------------------------------------------------------

[ForMod(ModFixes.BloodAnimations)]
[HarmonyPatch]
static class BloodAnimationsRandIsolation {
 static IEnumerable<MethodBase> TargetMethods() =>
  ModFixes.DeclaredMethods("BloodAnimations.Verb_TryCastNextBurstShot", "ThrowCasing", "ThrowCasingTurret")
   .Concat(ModFixes.DeclaredMethods("BloodAnimations.FleckMaker"))
   .Concat(ModFixes.DeclaredMethods("BloodAnimations.FleckThrownBlood"))
   .Concat(ModFixes.DeclaredMethods("BloodAnimations.MoteThrowCasing"))
   .Concat(ModFixes.DeclaredMethods("BloodAnimations.SubEffecter_SprayerTriggeredBlood", "SubTrigger"))
   .Where(m => !(m is MethodInfo mi && mi.Name.StartsWith("get_", StringComparison.Ordinal)));

 // The same push/pop as VisualRandIsolation: these draws never advance the shared stream.
 static void Prefix(out bool __state) {
  __state = Session.LockstepControllingClock;
  if (__state) Rand.PushState();
 }
 static void Postfix(ref bool __state) {
  if (!__state) return;
  Rand.PopState();
  __state = false;
 }
 static Exception Finalizer(ref bool __state, Exception __exception, MethodBase __originalMethod) {
  if (__state) Rand.PopState();
  if (__exception != null) PatchSafety.Report(__exception, __originalMethod);
  return __exception;
 }
}

[ForMod(ModFixes.BloodAnimations)]
[HarmonyPatch]
static class BloodAnimationsVisualFilth {
 static readonly MethodInfo tryMakeFilth = AccessTools.Method(typeof(FilthMaker), nameof(FilthMaker.TryMakeFilth),
  new[] { typeof(IntVec3), typeof(Map), typeof(ThingDef), typeof(int), typeof(FilthSourceFlags), typeof(bool) });
 static IEnumerable<MethodBase> TargetMethods() =>
  ModFixes.DeclaredMethods("BloodAnimations.FleckThrownBlood", "TimeInterval")
   .Concat(ModFixes.DeclaredMethods("BloodAnimations.SubEffecter_SprayerTriggeredBlood", "SubTrigger"));
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
  var replacement = AccessTools.Method(typeof(ModFixes), nameof(ModFixes.VisualFilth));
  foreach (var i in instructions) {
   if (tryMakeFilth != null && i.Calls(tryMakeFilth)) { i.opcode = OpCodes.Call; i.operand = replacement; }
   yield return i;
  }
 }
}

// ---- Choose Where To Land -----------------------------------------------------------------

[ForMod(ModFixes.ChooseWhereToLand)]
[HarmonyPatch]
static class ChooseWhereToLandArrival {
 static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("ChooseWhereToLand.PawnsArrivalModeWorker_ChooseWhereToLand"), "TravellingTransportersArrived");
 static bool notified;

 static bool Prefix(List<ActiveTransporterInfo> transporters, Map map) {
  if (!Session.LockstepControllingClock || transporters == null || map == null) return true;
  // What the mod does when its cursor is cancelled: land near the colony (or at the map's edge).
  if (!DropCellFinder.TryFindRaidDropCenterClose(out var near, map)) near = DropCellFinder.FindRaidDropCenterDistant(map);
  if (DropPodUtility.IsShuttle(transporters)) {
   var shuttle = transporters.FirstOrDefault();
   if (shuttle != null) TransportersArrivalActionUtility.DropShuttle(shuttle, map, near);
  } else TransportersArrivalActionUtility.DropTravellingDropPods(transporters, near, map);
  if (!notified) { notified = true; Session.Notify("In co-op, pods sent with Choose Where To Land land near the colony"); }
  return false;
 }
}

// ---- Prisoner Management Panel ------------------------------------------------------------

[ForMod(ModFixes.PrisonerPanel)]
[HarmonyPatch]
static class PrisonerPanelGeneExtraction {
 const int Interval = 250;
 static MethodInfo? run, storage, isOpen;

 static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("PrisonerManagementPanel.GeneExtraction.GeneExtractionScheduler"), "GameComponentTick");

 static bool Prefix() {
  if (!Session.LockstepControllingClock) return true;
  if (Find.TickManager.TicksGame % Interval != 0) return false;
  run ??= AccessTools.Method(AccessTools.TypeByName("PrisonerManagementPanel.GeneExtraction.GeneAllocator"), "ExecuteGeneExtractionByPawns");
  var storageType = AccessTools.TypeByName("PrisonerManagementPanel.GeneExtraction.GeneExtractionStorage");
  storage ??= AccessTools.PropertyGetter(storageType, "Instance");
  isOpen ??= AccessTools.Method(storageType, "IsOpen");
  if (run == null) return false;
  var instance = storage?.Invoke(null, null);
  if (instance != null && isOpen != null && !(bool)isOpen.Invoke(instance, null)) return false;
  // Every map in the same order on every computer, each as "the current map" the mod reads.
  foreach (var map in Find.Maps.ToList()) {
   if (!map.IsPlayerHome) continue;
   try { MapContext.Run(map, () => run.Invoke(null, null)); }
   catch (Exception e) { Log.ErrorOnce("[RimCoop] Prisoner Management Panel gene extraction failed: " + (e.InnerException?.Message ?? e.Message), 0x52435047); }
  }
  return false;
 }
}

// ---- Smarter Construction ------------------------------------------------------------------

/// <summary>
/// Smarter Construction keeps static state that survives loading a save: a cell → construction priority
/// cache with expiry ticks (Patch_WorkGiver_Scanner_GetPriority.cache) and a per-tick throttle counter
/// (WorkGiver_ConstructFinishFrames_JobOnThing.currentTick / thingsUpdatedThisTick). A guest that loads the
/// game starts with them empty, the host keeps what its earlier session left, and pawns then pick different
/// frames to build. Every peer clears them when a game is loaded or started (Game.FinalizeInit), as the
/// mod's state is after a fresh start. Its map components are created anew on load and need nothing.
/// Multiplayer Compatibility does the same for an older version of the mod (other field names).
/// </summary>
[ForMod(ModFixes.SmarterConstruction)]
[HarmonyPatch(typeof(Game), nameof(Game.FinalizeInit))]
static class SmarterConstructionCachesPatch {
 static readonly Type? priority = AccessTools.TypeByName("SmarterConstruction.Patches.Patch_WorkGiver_Scanner_GetPriority");
 static readonly Type? frames = AccessTools.TypeByName("SmarterConstruction.Patches.WorkGiver_ConstructFinishFrames_JobOnThing");

 static void Postfix() {
  try {
   (AccessTools.Field(priority, "cache")?.GetValue(null) as System.Collections.IDictionary)?.Clear();
   AccessTools.Field(frames, "currentTick")?.SetValue(null, 0);
   AccessTools.Field(frames, "thingsUpdatedThisTick")?.SetValue(null, 0);
  } catch (Exception e) { Log.Warning("[RimCoop] Could not reset Smarter Construction caches: " + e.Message); }
 }
}

// ---- The News ----------------------------------------------------------------------------------

/// <summary>
/// The News caches the radio reception (quality, best operator, active monitors) in static fields and
/// refreshes them when the game tick passes TN_ReceptionUtility._nextCheckTickGame. The cache feeds news
/// generation and the pawns' atmosphere thoughts (inside the simulation). After a load a guest starts with
/// no cache and refreshes at once, while the host may keep its old values until its next check: the news
/// and thoughts differ. Every peer empties the cache on every game load, as the mod's static constructor
/// leaves it (next check -1: refresh on first use).
/// </summary>
[ForMod(ModFixes.TheNews)]
[HarmonyPatch(typeof(Game), nameof(Game.FinalizeInit))]
static class TheNewsReceptionCachePatch {
 static readonly Type? utility = AccessTools.TypeByName("TheNews.TN_ReceptionUtility");

 static void Postfix() {
  try {
   AccessTools.Field(utility, "_nextCheckTickGame")?.SetValue(null, -1);
   AccessTools.Field(utility, "_cachedHasActive")?.SetValue(null, false);
   AccessTools.Field(utility, "_cachedQuality01")?.SetValue(null, 0f);
   AccessTools.Field(utility, "_cachedBestOperator")?.SetValue(null, null);
   AccessTools.Field(utility, "_cachedBestOperatorScore01")?.SetValue(null, 0f);
   AccessTools.Field(utility, "_cachedActiveMonitorCount")?.SetValue(null, 0);
  } catch (Exception e) { Log.Warning("[RimCoop] Could not reset The News reception cache: " + e.Message); }
 }
}

// ---- Ariandel Library ----------------------------------------------------------------------------

/// <summary>
/// Ariandel Library (Wolfein's library) numbers its warp raids with a static counter,
/// AriandelLibrary_MapComponent.nextRaidIdCounter, that is not saved: after a load a guest counts from 0
/// while the host continues from its earlier session, so a new warp raid gets different numbers. On every
/// game load every peer sets the counter past the highest number of the raids still pending in the save.
/// </summary>
[ForMod(ModFixes.AriandelLibrary)]
[HarmonyPatch(typeof(Game), nameof(Game.FinalizeInit))]
static class AriandelRaidCounterPatch {
 static readonly Type? component = AccessTools.TypeByName("AriandelLibrary.AriandelLibrary_MapComponent");
 static readonly System.Reflection.FieldInfo? counter = AccessTools.Field(component, "nextRaidIdCounter");
 static readonly System.Reflection.FieldInfo? pending = AccessTools.Field(component, "pendingRaids");
 static readonly System.Reflection.FieldInfo? raidId = AccessTools.Field(AccessTools.TypeByName("AriandelLibrary.PendingWarpRaid"), "raidId");

 static void Postfix() {
  if (component == null || counter == null) return;
  try {
   int next = 0;
   foreach (var map in Find.Maps) {
    var comp = map.components.FirstOrDefault(c => component.IsInstanceOfType(c));
    if (comp == null || !(pending?.GetValue(comp) is System.Collections.IEnumerable raids) || raidId == null) continue;
    foreach (var raid in raids) if (raid != null && raidId.GetValue(raid) is int id && id >= next) next = id + 1;
   }
   counter.SetValue(null, next);
  } catch (Exception e) { Log.Warning("[RimCoop] Could not set the Ariandel raid counter: " + e.Message); }
 }
}

// ---- LightsOut ---------------------------------------------------------------------------------

/// <summary>
/// LightsOut switches a work table, gene assembler or atomizer into standby from hooks that the game may also
/// reach from a player's interface; that would change the power draw on one computer only. There these hooks wait
/// (Multiplayer Compatibility did the same). Its "keep on" switch is an ordinary button and needs nothing.
/// </summary>
[ForMod("juanlopez2008.LightsOut")]
[HarmonyPatch]
static class LightsOutInterfacePatch {
 static IEnumerable<MethodBase> Targets() => new[] {
  ("LightsOut.Common.TablesHelper", "PatchTableOff"),
  ("LightsOut.Patches.ModCompatibility.Biotech.PatchGeneAssembly", "OnStart"),
  ("LightsOut.Patches.ModCompatibility.Biotech.PatchWasteAtomiser", "UpdateWorking"),
 }.Select(x => AccessTools.TypeByName(x.Item1) is Type t ? (MethodBase?)AccessTools.Method(t, x.Item2) : null).Where(m => m != null).Select(m => m!);
 static bool Prepare() => Targets().Any();
 static IEnumerable<MethodBase> TargetMethods() => Targets();
 static bool Prefix() => !MpApi.MpBridge.Capturing;
}

// ---- Factions Expanded - Insectoids 2 -------------------------------------------------------

/// <summary>
/// The horde wave raid gave its lord the hash of the pawn list as the raid seed. That number is the object's identity,
/// different on every computer, and raid strategies use the seed (the wait before a staged attack). In co-op the seed
/// comes from the shared random numbers, as the game's own raids do.
/// </summary>
[ForMod("OskarPotocki.VFE.Insectoid2")]
[HarmonyPatch]
static class HordeWaveRaidSeed {
 static readonly MethodInfo hash = AccessTools.Method(typeof(object), nameof(GetHashCode));

 static IEnumerable<MethodBase> TargetMethods() => ModFixes.DeclaredMethods("VFEInsectoids.IncidentWorker_HordeWaveRaid", "TryExecuteWorker");

 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
  foreach (var instruction in instructions) {
   if (instruction.Calls(hash)) { instruction.opcode = OpCodes.Call; instruction.operand = AccessTools.Method(typeof(HordeWaveRaidSeed), nameof(Seed)); }
   yield return instruction;
  }
 }

 static int Seed(object pawns) => Session.LockstepControllingClock ? Rand.Int : pawns.GetHashCode();
}
}
