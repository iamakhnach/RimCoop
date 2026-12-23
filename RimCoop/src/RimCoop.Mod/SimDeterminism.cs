using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RimCoop {
/// <summary>
/// D-24: simulation inputs that differ between two game processes even when both run the same save,
/// found by a sweep of the game's IL for everything the tick code reads besides game state
/// (object hashes, frame time, per-machine preferences, the camera).
/// </summary>
static class StableHash {
 /// <summary>A hash that is the same in every process: game ids instead of object identity.</summary>
 internal static int Of(object o) => o switch {
  Map map => Gen.HashCombineInt(map.uniqueID, 0x3c6ef372),
  PlanetLayer layer => Gen.HashCombineInt(layer.LayerID, 0x1b873593),
  null => 0,
  _ => o.GetHashCode(),
 };

 static readonly MethodInfo objectHash = AccessTools.Method(typeof(object), nameof(GetHashCode));
 static readonly MethodInfo stable = AccessTools.Method(typeof(StableHash), nameof(Of));

 /// <summary>Replaces virtual object.GetHashCode() calls on reference types (not the constrained calls
 /// on value types) with <see cref="Of"/>.</summary>
 internal static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions) {
  CodeInstruction? previous = null;
  foreach (var instruction in instructions) {
   if (instruction.opcode == OpCodes.Callvirt && Equals(instruction.operand, objectHash) && (previous == null || previous.opcode != OpCodes.Constrained)) {
    instruction.opcode = OpCodes.Call;
    instruction.operand = stable;
   }
   previous = instruction;
   yield return instruction;
  }
 }
}

/// <summary>
/// WindManager seeds the map's wind noise with the Map object's identity hash, which is different in
/// every process: host and guest had different wind, so wind turbines produced different power and
/// power nets (batteries, outages) drifted apart. WorldComponent_LocationGenerator offsets its 90 000-tick
/// cycle by a planet layer's identity hash, so new world locations appeared on different ticks.
/// Both now hash by the game's own ids (map uniqueID, layer id) in every game, shared or not.
/// </summary>
[HarmonyPatch]
static class StableHashPatch {
 static IEnumerable<MethodBase> TargetMethods() {
  var wind = AccessTools.Method(typeof(WindManager), "BaseWindSpeedAt");
  if (wind != null) yield return wind;
  var locations = AccessTools.Method(AccessTools.TypeByName("RimWorld.Planet.WorldComponent_LocationGenerator"), "WorldComponentTick");
  if (locations != null) yield return locations;
 }

 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) => StableHash.Rewrite(instructions);
}

/// <summary>
/// Two tick methods advance by the frame's real time (Time.deltaTime) instead of by the tick: the map
/// brightness tracker of game conditions (its lerp feeds the sky glow the simulation reads) and the
/// skyfaller direction randomizer. Peers render different frames, so the values drifted. Inside the
/// shared simulation they now advance by one tick's worth (1/60 s).
/// </summary>
[HarmonyPatch]
static class TickDeltaTimePatch {
 static readonly MethodInfo deltaTime = AccessTools.PropertyGetter(typeof(UnityEngine.Time), nameof(UnityEngine.Time.deltaTime));
 static readonly MethodInfo simDelta = AccessTools.Method(typeof(TickDeltaTimePatch), nameof(Delta));

 internal static float Delta() => Session.LockstepControllingClock ? 1f / 60f : UnityEngine.Time.deltaTime;

 static IEnumerable<MethodBase> TargetMethods() {
  var brightness = AccessTools.Method(AccessTools.Inner(typeof(GameConditionManager), "MapBrightnessTracker"), "Tick");
  if (brightness != null) yield return brightness;
  var skyfaller = AccessTools.Method(AccessTools.TypeByName("RimWorld.CompSkyfallerRandomizeDirection"), "CompTick");
  if (skyfaller != null) yield return skyfaller;
 }

 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
  foreach (var instruction in instructions) {
   if (instruction.Calls(deltaTime)) instruction.operand = simDelta;
   yield return instruction;
  }
 }
}

/// <summary>
/// Pawn generation tries the player's preferred names (Options → preferred names, a per-machine list)
/// first and shuffles them with the simulation's random numbers. Two players with different lists
/// generated different pawns (names, backstories, traits) for every raid, wanderer and birth. Inside
/// the shared simulation the list is empty on every peer.
/// </summary>
[HarmonyPatch(typeof(Prefs), nameof(Prefs.PreferredNames), MethodType.Getter)]
static class PreferredNamesPatch {
 static readonly List<string> none = new List<string>();

 static bool Prefix(ref List<string> __result) {
  if (!Session.InSimulation) return true;
  none.Clear();
  __result = none;
  return false;
 }
}

/// <summary>
/// The pit gate (Anomaly) rolls its camera shake with the simulation's random numbers, but only on the
/// peer whose camera is on the gate's map. That roll now uses its own random state.
/// </summary>
[HarmonyPatch]
static class CameraGuardedRandPatch {
 static readonly MethodInfo currentMap = AccessTools.PropertyGetter(typeof(Find), nameof(Find.CurrentMap));
 static readonly MethodInfo mtb = AccessTools.Method(typeof(Rand), nameof(Rand.MTBEventOccurs), new[] { typeof(float), typeof(float), typeof(float) });
 static readonly MethodInfo isolatedMtb = AccessTools.Method(typeof(CameraGuardedRandPatch), nameof(IsolatedMtb));
 static int salt;

 internal static bool IsolatedMtb(float mtb, float mtbUnit, float checkDuration) {
  Rand.PushState(unchecked(++salt * 374761393 + UnityEngine.Time.frameCount));
  try { return Rand.MTBEventOccurs(mtb, mtbUnit, checkDuration); } finally { Rand.PopState(); }
 }

 static IEnumerable<MethodBase> TargetMethods() {
  var pit = AccessTools.Method(AccessTools.TypeByName("RimWorld.PitGate"), "Tick");
  if (pit != null) yield return pit;
 }

 // Only the first Rand roll after each Find.CurrentMap read (within a few instructions) is the
 // camera branch; the gate's own incident rolls further down stay on the shared sequence.
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
  int sinceMap = int.MaxValue;
  foreach (var instruction in instructions) {
   if (instruction.Calls(currentMap)) sinceMap = 0;
   else if (sinceMap < 12) {
    sinceMap++;
    if (instruction.Calls(mtb)) { instruction.operand = isolatedMtb; sinceMap = int.MaxValue; }
   }
   yield return instruction;
  }
 }
}

/// <summary>
/// D-25. Caches keyed by the frame number. Host and guest run the same ticks but group them into
/// frames differently (two ticks in one frame on one peer, in two frames on the other), so a cache
/// that lives "for this frame" holds different answers at the same tick:
/// - PlayerItemAccessibilityUtility.CacheAccessibleThings: what items the colony has, read when quest
///   rewards are chosen (QA run 20261028-021314: a trade request's reward options were weighed with
///   different item lists, the reward draws came in another order, and a pawn later wandered elsewhere);
/// - CompAbilityEffect_Chunkskip.FindClosestChunks: chunks near the target of a chunkskip cast;
/// - Pawn_JobTracker.StartJob: the per-tick job counter that catches job loops.
/// Inside the shared simulation these methods see a "frame" that is the tick, negative so that it
/// never equals a real frame number: a value cached by the interface is never reused by a tick.
/// </summary>
[HarmonyPatch]
static class SimFrameCountPatch {
 static readonly FieldInfo realFrame = AccessTools.Field(typeof(RealTime), nameof(RealTime.frameCount));
 static readonly MethodInfo unityFrame = AccessTools.PropertyGetter(typeof(UnityEngine.Time), nameof(UnityEngine.Time.frameCount));
 static readonly MethodInfo simFrame = AccessTools.Method(typeof(SimFrameCountPatch), nameof(Frame));

 internal static int Frame() => Session.InSimulation && Current.Game != null ? -1 - Find.TickManager.TicksGame : UnityEngine.Time.frameCount;

 static IEnumerable<MethodBase> TargetMethods() {
  foreach (var (type, name) in new[] { ("RimWorld.PlayerItemAccessibilityUtility", "CacheAccessibleThings"), ("RimWorld.CompAbilityEffect_Chunkskip", "FindClosestChunks"), ("Verse.AI.Pawn_JobTracker", "StartJob") }) {
   var t = AccessTools.TypeByName(type);
   var m = t == null ? null : AccessTools.Method(t, name);
   if (m != null) yield return m;
  }
 }

 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
  foreach (var instruction in instructions) {
   if (instruction.LoadsField(realFrame) || instruction.Calls(unityFrame)) { instruction.opcode = System.Reflection.Emit.OpCodes.Call; instruction.operand = simFrame; }
   yield return instruction;
  }
 }
}

/// <summary>
/// D-25, the same for wall-clock time. CompBiosculpterPod.CanReachRequiredIngredients keeps its answer for
/// two real seconds. At x3 those seconds hold more ticks, a different number on each computer, and a
/// right-click on one peer fills the cache too: work givers then answered differently at the same tick.
/// Inside the shared simulation the two seconds are 120 ticks. The offset keeps the value above any real
/// time since startup, so a tick never reuses what the interface cached.
/// </summary>
[HarmonyPatch]
static class SimBiosculpterClockPatch {
 static readonly MethodInfo realTime = AccessTools.PropertyGetter(typeof(UnityEngine.Time), nameof(UnityEngine.Time.realtimeSinceStartup));

 internal static float Seconds() => Session.InSimulation && Current.Game != null ? 1000000f + Find.TickManager.TicksGame / 60f : UnityEngine.Time.realtimeSinceStartup;

 static bool Prepare() => TargetMethod() != null;

 static MethodBase? TargetMethod() => AccessTools.Method("RimWorld.CompBiosculpterPod:CanReachRequiredIngredients");

 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
  foreach (var instruction in instructions) {
   if (instruction.Calls(realTime)) instruction.operand = AccessTools.Method(typeof(SimBiosculpterClockPatch), nameof(Seconds));
   yield return instruction;
  }
 }
}

/// <summary>
/// D-25, part two. TickManager.ForcePaused is true while a window that pauses the game is open on this
/// player's screen (and Paused includes it). Windows no longer stop the shared clock, but game code
/// running inside a tick still asked, and got a different answer on the peer with the window open.
/// Inside the shared simulation ForcePaused is false, so Paused is the shared speed only.
/// </summary>
[HarmonyPatch(typeof(TickManager), nameof(TickManager.ForcePaused), MethodType.Getter)]
static class SimForcePausedPatch {
 static bool Prefix(ref bool __result) {
  if (!Session.InSimulation || !Session.LockstepControllingClock) return true;
  __result = false;
  return false;
 }
}

/// <summary>
/// D-27. Random seeds that live outside the saved game, so every running copy of RimWorld has its own:
/// - ThingSetMaker_MarketValue / ThingSetMaker_Nutrition.nextSeed: item makers held by defs (game data,
///   never saved) take Rand.Int when the game starts and count up with every use; the seed decides which
///   items are possible, so quest rewards, trader stock and gifts differed between peers (QA run
///   20261028-142711: a psychic animal pulser was a possible reward on the host and not on the guest).
///   Inside the shared simulation the seed now starts from the tick (and still counts up within it).
/// - GasGrid.cycleIndexDiffusion (gas spread order) and BreachingGrid.perlinSeed (breach paths of a
///   breaching raid) are not saved and come from Rand when a game is loaded. After every load they are
///   set from the map's and the lord's IDs, the same on every peer.
/// Found by an IL search for constructors that store a Rand value in a field.
/// </summary>
[HarmonyPatch]
static class SimItemMakerSeedPatch {
 static readonly Dictionary<Type, FieldInfo> seeds = new Dictionary<Type, FieldInfo>();
 // The makers live in defs and outlive a reload, so the mark names the game as well as the tick.
 static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, StrongBox<(int game, int tick)>> seededAt = new System.Runtime.CompilerServices.ConditionalWeakTable<object, StrongBox<(int game, int tick)>>();

 static IEnumerable<MethodBase> TargetMethods() {
  foreach (var name in new[] { "RimWorld.ThingSetMaker_MarketValue", "RimWorld.ThingSetMaker_Nutrition" }) {
   var t = AccessTools.TypeByName(name);
   var f = t == null ? null : AccessTools.Field(t, "nextSeed");
   if (f == null) continue;
   seeds[t!] = f;
   foreach (var m in new[] { "CanGenerateSub", "Generate" }) {
    var method = AccessTools.DeclaredMethod(t, m);
    if (method != null) yield return method;
   }
  }
 }

 static void Prefix(object __instance) {
  if (!Session.InSimulation || !Session.LockstepControllingClock || Current.Game == null) return;
  if (!seeds.TryGetValue(__instance.GetType(), out var field)) return;
  int tick = Find.TickManager.TicksGame;
  var now = (System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Current.Game), tick);
  var at = seededAt.GetValue(__instance, _ => new StrongBox<(int game, int tick)>((0, int.MinValue)));
  if (at.Value == now) return;
  at.Value = now;
  field.SetValue(__instance, Gen.HashCombineInt(GenText.StableStringHash(__instance.GetType().FullName), tick));
 }
}

[HarmonyPatch(typeof(Game), nameof(Game.FinalizeInit))]
static class LoadedSeedsPatch {
 static readonly FieldInfo? gasCycle = AccessTools.Field(typeof(GasGrid), "cycleIndexDiffusion");
 static readonly FieldInfo? breachingGrid = AccessTools.Field(AccessTools.TypeByName("RimWorld.LordToilData_AssaultColonyBreaching"), "breachingGrid");
 static readonly FieldInfo? perlinSeed = AccessTools.Field(typeof(Verse.AI.BreachingGrid), "perlinSeed");
 static readonly FieldInfo? perlinCached = AccessTools.Field(typeof(Verse.AI.BreachingGrid), "perlinCached");

 static void Postfix() {
  if (!Session.Hosting && !Session.Connected) return;
  try {
   foreach (var map in Find.Maps) {
    if (map.gasGrid != null && gasCycle != null) gasCycle.SetValue(map.gasGrid, (int)((uint)Gen.HashCombineInt(map.uniqueID, 0x6A5) % (uint)Math.Max(1, map.Area / 2)));
    if (breachingGrid == null || perlinSeed == null) continue;
    foreach (var lord in map.lordManager.lords)
     foreach (var toil in lord.Graph?.lordToils ?? new List<Verse.AI.Group.LordToil>())
      if (toil.data != null && breachingGrid.DeclaringType!.IsInstanceOfType(toil.data) && breachingGrid.GetValue(toil.data) is Verse.AI.BreachingGrid grid) {
       perlinSeed.SetValue(grid, Gen.HashCombineInt(lord.loadID, 0xB4EAC));
       perlinCached?.SetValue(grid, null);
      }
   }
  } catch (Exception e) { Log.Warning("[RimCoop] Could not reset load-time seeds: " + e.Message); }
 }
}
// The lister is rebuilt on load. Its HashSet enumerates buildings in an order
// that can differ even when both players have the same buildings on the map.
[HarmonyPatch(typeof(SteadyEnvironmentEffects), "RollForRainFire")]
static class RainFireOrderPatch {
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
  var replacement = AccessTools.Method(typeof(RainFireOrderPatch), nameof(PickBuilding));
  bool replaced = false;
  foreach (var instruction in instructions) {
   if (instruction.operand is MethodInfo method && method.DeclaringType == typeof(GenCollection)
       && method.Name == nameof(GenCollection.RandomElement) && method.ReturnType == typeof(Building)
       && method.GetParameters().Length == 1 && method.GetParameters()[0].ParameterType == typeof(HashSet<Building>)) {
    instruction.operand = replacement;
    replaced = true;
   }
   yield return instruction;
  }
  if (!replaced) Log.Warning("[RimCoop] Could not identify the rain fire building selection.");
 }

 static Building PickBuilding(HashSet<Building> buildings) {
  if (!Session.InSimulation) return buildings.RandomElement();
  var ordered = new List<Building>(buildings);
  ordered.Sort((a, b) => a.thingIDNumber.CompareTo(b.thingIDNumber));
  return ordered.RandomElement();
 }
}

// These are local debug flags. Vanilla runs 2,000 ecology passes when either is enabled.
[HarmonyPatch(typeof(WildPlantSpawner), nameof(WildPlantSpawner.WildPlantSpawnerTick))]
static class SharedEcologyRatePatch {
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
  var fast = AccessTools.Field(typeof(DebugSettings), "fastEcology");
  var regrow = AccessTools.Field(typeof(DebugSettings), "fastEcologyRegrowRateOnly");
  var allowed = AccessTools.Method(typeof(SharedEcologyRatePatch), nameof(AllowFastEcology));
  foreach (var instruction in instructions) {
   yield return instruction;
   if (instruction.LoadsField(fast) || instruction.LoadsField(regrow))
    yield return new CodeInstruction(OpCodes.Call, allowed);
  }
 }

 static bool AllowFastEcology(bool enabled) => enabled && !Session.InSimulation;
}

// MapPreTick processes these cells in queue order. Vanilla serializes the
// roof grid but drops pending collapse events when the map is reconstructed.
[HarmonyPatch(typeof(Map), "ExposeComponents")]
static class RoofCollapseQueueSavePatch {
 const string SaveKey = "rimCoopPendingRoofCollapse";

 static void Postfix(Map __instance) {
  var pending = __instance.roofCollapseBuffer?.CellsMarkedToCollapse;
  if (pending == null) return;

  if (Scribe.mode == LoadSaveMode.Saving && Session.InCoopSession && pending.Count != 0) {
   Scribe_Collections.Look(ref pending, SaveKey, LookMode.Value);
  } else if (Scribe.mode == LoadSaveMode.LoadingVars) {
   List<IntVec3>? saved = null;
   Scribe_Collections.Look(ref saved, SaveKey, LookMode.Value);
   if (saved != null) pending.AddRange(saved);
  }
 }
}

// Steady effects traverse the live cell list backwards. Its insertion order can
// differ after moving or loading things. Give each filth its own rain roll.
[HarmonyPatch(typeof(SteadyEnvironmentEffects), "DoCellSteadyEffects")]
static class FilthRainRollPatch {
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
  var code = new List<CodeInstruction>(instructions);
  var rainRate = AccessTools.Field(typeof(SteadyEnvironmentEffects), "rainRate");
  var chance = AccessTools.Method(typeof(Rand), nameof(Rand.Chance));
  var thin = AccessTools.Method(typeof(Filth), nameof(Filth.ThinFilth));
  var replacement = AccessTools.Method(typeof(FilthRainRollPatch), nameof(RainChance));

  for (int index = 1; index + 3 < code.Count; index++) {
   if (!code[index - 1].LoadsField(rainRate) || !code[index].Calls(chance)
       || code[index + 1].opcode.FlowControl != FlowControl.Cond_Branch || !code[index + 2].IsLdloc()
       || !code[index + 3].Calls(thin)) continue;
   var original = code[index];
   var loadFilth = new CodeInstruction(code[index + 2].opcode, code[index + 2].operand)
    .WithLabels(original.labels).WithBlocks(original.blocks);
   original.labels.Clear();
   original.blocks.Clear();
   original.operand = replacement;
   code.Insert(index, loadFilth);
   return code;
  }

  Log.Warning("[RimCoop] Could not identify the rain wash roll for filth.");
  return code;
 }

 static bool RainChance(float chance, Filth filth) {
  if (!Session.InSimulation) return Rand.Chance(chance);
  if (chance <= 0f) return false;
  if (chance >= 1f) return true;
  int seed = Gen.HashCombineInt(Find.TickManager.TicksGame, filth.thingIDNumber);
  return Rand.ChanceSeeded(chance, seed);
 }
}

}
