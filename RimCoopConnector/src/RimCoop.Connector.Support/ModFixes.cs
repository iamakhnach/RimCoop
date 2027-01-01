using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// Small fixes for mods that would make the players' games drift apart, each one only when its mod is
/// loaded:
///  - Blood Animations: shell casings appear only where a player's camera looks and its blood flecks
///    draw random numbers; both are kept out of the shared random stream. The mod makes the blood that
///    stays on the floor when a flying fleck lands, which happens in drawing code, at a moment and on a
///    cell that depend on the player's frame rate and camera. In co-op that decision is taken in the
///    simulation instead, when the fleck is thrown: the landing cell is computed from the fleck's flight
///    and the chance is rolled on a random stream seeded from the tick, so every player gets the same stains;
///  - Choose Where To Land is in ChooseWhereToLandSupport.cs;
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

 /// <summary>Blood Animations' own settings (they are shared with guests like every Mod_*.xml file).</summary>
 static readonly AccessTools.FieldRef<float>? filthMultiplierRef = Ref("filthMultiplier");
 static AccessTools.FieldRef<float>? Ref(string name) {
  var f = AccessTools.Field("BloodAnimations.Settings:" + name);
  return f != null && f.IsStatic && f.FieldType == typeof(float) ? AccessTools.StaticFieldRefAccess<float>(f) : null;
 }
 internal static float BloodFilthChance => filthMultiplierRef == null ? 0.15f : filthMultiplierRef();

 static int seededTick = -1, seededCount;
 /// <summary>A seed for a random stream that is the same on every player: the tick, the order of the calls inside
 /// this tick (the simulation makes them in the same order everywhere) and what the call is about.</summary>
 internal static int SimSeed(Map map, IntVec3 cell, int salt) {
  int tick = Find.TickManager.TicksGame;
  if (tick != seededTick) { seededTick = tick; seededCount = 0; }
  return Gen.HashCombineInt(Gen.HashCombineInt(Gen.HashCombineInt(tick, ++seededCount), map.uniqueID), Gen.HashCombineInt(cell.x * 7919 + cell.z, salt));
 }

 /// <summary>FilthMaker.TryMakeFilth called from the mod's effecter trigger (a meat explosion): made by the simulation
 /// on a seeded stream, and never from drawing code.</summary>
 internal static bool SimFilth(IntVec3 c, Map map, ThingDef filthDef, int count, FilthSourceFlags additionalFlags, bool shouldPropagate) {
  if (!Session.LockstepControllingClock) return FilthMaker.TryMakeFilth(c, map, filthDef, count, additionalFlags, shouldPropagate);
  if (!Session.InSimulation || map == null) return false;
  Rand.PushState(SimSeed(map, c, filthDef?.shortHash ?? 0));
  try { return FilthMaker.TryMakeFilth(c, map, filthDef, count, additionalFlags, shouldPropagate); }
  finally { Rand.PopState(); }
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
 // A fleck's own landing is drawing code: no stain from it. The stain of a thrown fleck is made when it is
 // thrown (BloodAnimationsSimFilth); the stain of a meat explosion is made by the simulation on a seeded stream.
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod) {
  bool effecter = __originalMethod.DeclaringType?.Name == "SubEffecter_SprayerTriggeredBlood";
  var replacement = AccessTools.Method(typeof(ModFixes), effecter ? nameof(ModFixes.SimFilth) : nameof(ModFixes.VisualFilth));
  foreach (var i in instructions) {
   if (tryMakeFilth != null && i.Calls(tryMakeFilth)) { i.opcode = OpCodes.Call; i.operand = replacement; }
   yield return i;
  }
 }
}

/// <summary>
/// The blood a thrown fleck leaves where it lands. The mod decides that while the fleck is drawn: when the
/// fleck reaches the floor (a time that follows the frame rate), with a chance drawn from the random stream.
/// Here it is decided in the simulation as the fleck is created: its landing cell is worked out from the
/// direction, speed and flight time given to it (stopping before a wall, as the fleck does), and the chance
/// and the neighbouring cell are drawn from a stream seeded by the tick, so all players get the same blood.
/// The fleck still flies and lands in the picture on every screen; it just no longer makes the stain itself.
/// </summary>
[ForMod(ModFixes.BloodAnimations)]
[HarmonyPatch]
static class BloodAnimationsSimFilth {
 static MethodBase? TargetMethod() => AccessTools.Method(typeof(FleckManager), nameof(FleckManager.CreateFleck), new[] { typeof(FleckCreationData) });
 static bool Prepare() => TargetMethod() != null && AccessTools.TypeByName("BloodAnimations.FleckSystemThrownBlood") != null;

 static readonly Type? thrownSystem = AccessTools.TypeByName("BloodAnimations.FleckSystemThrownBlood");
 static readonly AccessTools.FieldRef<FleckManager, Map>? mapField = MapField();
 static AccessTools.FieldRef<FleckManager, Map>? MapField() {
  var f = AccessTools.Field(typeof(FleckManager), "parent");
  return f != null && f.FieldType == typeof(Map) ? AccessTools.FieldRefAccess<FleckManager, Map>(f) : null;
 }

 static void Postfix(FleckManager __instance, FleckCreationData fleckData) {
  try {
   if (!Session.LockstepControllingClock || !Session.InSimulation || fleckData.def == null || fleckData.def.fleckSystemClass != thrownSystem) return;
   var map = mapField?.Invoke(__instance);
   if (map == null) return;
   float chance = ModFixes.BloodFilthChance;
   if (chance <= 0f) return;
   var target = fleckData.link.Target;
   if (!target.IsValid || !target.HasThing) return;

   var start = new IntVec3(fleckData.spawnPosition);
   Rand.PushState(ModFixes.SimSeed(map, start, fleckData.def.shortHash));
   try {
    if (!Rand.Chance(chance)) return;
    // The cell the fleck comes down on: its path for as long as it is in the air, cut short by a wall.
    float air = fleckData.airTimeLeft ?? 0f;
    var velocity = Quaternion.AngleAxis(fleckData.velocityAngle, Vector3.up) * Vector3.forward * fleckData.velocitySpeed;
    if (fleckData.velocity.HasValue) velocity += fleckData.velocity.Value;
    var cell = start;
    int steps = Mathf.CeilToInt(velocity.MagnitudeHorizontal() * air * 4f);
    for (int i = 1; i <= steps; i++) {
     var next = new IntVec3(fleckData.spawnPosition + velocity * (air * i / steps));
     if (next == cell) continue;
     if (!next.InBounds(map) || (fleckData.def.collide && next.Filled(map))) break;
     cell = next;
    }
    if (!cell.InBounds(map)) return;

    Thing thing = target.Thing;
    Pawn? pawn = thing as Pawn ?? (thing as Corpse)?.InnerPawn;
    if (pawn != null) {
     // Blood of what was hit (the mod's own table of blood types), on any floor that takes blood.
     if (!FilthMaker.TerrainAcceptsFilth(cell.GetTerrain(map), ThingDefOf.Filth_Blood, 0)) return;
     var blood = bloodDefOf?.Invoke(null, new object[] { pawn }) as ThingDef;
     if (blood != null && pawn.MapHeld != null) FilthMaker.TryMakeFilth(cell, pawn.MapHeld, blood, 1, 0, false);
    } else if (thing.def?.filthLeaving != null && thing.MapHeld != null && FilthMaker.TerrainAcceptsFilth(cell.GetTerrain(map), ThingDefOf.Filth_Blood, 0)) {
     // Rubble of a wall or sandbags, flying out of a building that is being hit.
     FilthMaker.TryMakeFilth(cell, thing.MapHeld, thing.def.filthLeaving, 1, 0, true);
    }
   } finally { Rand.PopState(); }
  } catch (Exception e) { PatchSafety.Report(e, MethodBase.GetCurrentMethod()); }
 }

 static readonly MethodInfo? bloodDefOf = AccessTools.Method("BloodAnimations.BloodDefUtility:GetBloodDef");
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

// ---- 幻想乡物流服务 (CEOOCPlan) -------------------------------------------------------------------

/// <summary>
/// The president's energy is filled on first use, and the first use may be its gizmo: the regeneration timer then
/// started from that player's tick. In the interface only the full charge (the same for everyone) is filled in; the
/// timer is left for the simulation to start.
/// </summary>
[ForMod("trigger.ceoocplan")]
[HarmonyPatch]
static class PresidentEnergyInterfacePatch {
 static readonly Type? comp = AccessTools.TypeByName("CEOOCPlan.HediffComp_PresidentEnergy");
 static readonly System.Reflection.FieldInfo? energy = comp == null ? null : AccessTools.Field(comp, "currentEnergy");
 static readonly System.Reflection.PropertyInfo? max = comp == null ? null : AccessTools.Property(comp, "MaxEnergy");
 static System.Reflection.MethodInfo? Target => comp == null ? null : AccessTools.DeclaredMethod(comp, "EnsureInitialized");
 static bool Prepare() => Target != null && energy != null && max != null;
 static System.Reflection.MethodBase TargetMethod() => Target!;

 static bool Prefix(object __instance) {
  if (!Session.LockstepControllingClock || Session.InSimulation) return true;
  if ((int)energy!.GetValue(__instance) < 0) energy.SetValue(__instance, max!.GetValue(__instance));
  return false;
 }
}

// ---- Vanilla Helixien Gas Expanded -----------------------------------------------------------------

/// <summary>
/// The mod writes the deep deposit settings into the definition only when its settings window closes. A player
/// who opened that window this session and one who did not then hold different values with the same settings,
/// and map generation and the deep scanner use them. Every peer applies the settings whenever a game starts.
/// </summary>
[ForMod("VanillaExpanded.HelixienGas")]
[HarmonyPatch]
static class HelixienDepositSettingsPatch {
 static readonly FieldInfo? settings = AccessTools.Field("VHelixienGasE.VHGE_Mod:settings");
 static readonly MethodInfo? apply = AccessTools.Method("VHelixienGasE.VHGE_Settings:WriteSettings");

 static bool Prepare() => settings != null && apply != null;
 static IEnumerable<MethodBase> TargetMethods() => new[] { AccessTools.Method(typeof(Game), nameof(Game.LoadGame)), AccessTools.Method(typeof(Game), nameof(Game.InitNewGame)) };

 static void Prefix() {
  try { if (settings!.GetValue(null) is { } own) apply!.Invoke(own, null); }
  catch (Exception e) { Log.Warning("[RimCoop] Could not apply the Helixien Gas deposit settings: " + e.Message); }
 }
}
}
