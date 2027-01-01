using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.Sound;

namespace RimCoop {
/// <summary>
/// D-23. RimWorld 1.6 lets each player's camera steer the simulation in two ways, and in lockstep the
/// players look at different things.
///
/// Tick rate: Thing.DoTick runs a thing's TickInterval (needs, mood, inspiration, health, calls, comps)
/// every UpdateRateTicks ticks, and that rate comes from the camera: 1–5 ticks for a pawn or building in
/// view (by zoom), 15 off screen; projectiles 1 in view, 15 off; world objects 1 while the world is
/// shown. So a colonist on one player's screen updated its mood on other ticks than on the other
/// player's (QA runs 20261027-200732, -211452: a colonist's inspiration check happened on one peer only).
/// While lockstep owns the clock the rates are fixed: 4 for things (vanilla's middle zoom), 1 for
/// projectiles, 15 for world objects.
/// </summary>
[HarmonyPatch]
static class FixedTickRates {
 const int ThingRate = 4, ProjectileRate = 1, WorldObjectRate = 15;

 static IEnumerable<MethodBase> TargetMethods() {
  yield return AccessTools.PropertyGetter(typeof(Thing), "UpdateRateTicks");
  yield return AccessTools.PropertyGetter(typeof(Projectile), "UpdateRateTicks");
  yield return AccessTools.PropertyGetter(typeof(WorldObject), "UpdateRateTicks");
 }

 static bool Prefix(object __instance, MethodBase __originalMethod, ref int __result) {
  if (!Session.LockstepControllingClock) return true;
  var declaring = __originalMethod.DeclaringType;
  __result = declaring == typeof(Projectile) ? ProjectileRate : declaring == typeof(WorldObject) ? WorldObjectRate : ThingRate;
  return false;
 }
}

/// <summary>
/// D-23, second part. Visual and audio effects started by the simulation draw from the simulation's
/// random numbers, but only when the effect is shown: flecks and motes only on the map the player is
/// looking at (GenView.ShouldSpawnMotesAt), some only inside the camera rect, effecters only while
/// their map is shown (CompEffecter.ShouldShowEffecter), sounds only when audible, animal calls only for
/// animals in view (Pawn_CallTracker.TryDoCall). Every such draw shifts the shared random sequence on
/// one peer (QA run 20261027-213103: an animal's call timer drew on the guest only).
///
/// While lockstep owns the clock, every effect entry point runs on its own random state (a pushed state
/// with a changing seed), so effects stay random on screen and never touch the simulation's sequence.
/// </summary>
[HarmonyPatch]
static class EffectRandIsolation {
 static int salt;

 static IEnumerable<MethodBase> TargetMethods() {
  var done = new HashSet<MethodBase>();
  IEnumerable<MethodInfo> Declared(Type? t) => t == null ? Enumerable.Empty<MethodInfo>() : t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly)
   .Where(m => !m.IsAbstract && !m.ContainsGenericParameters && m.GetMethodBody() != null && !PatchSafety.ReturnsStruct(m) && !m.Name.StartsWith("get_", StringComparison.Ordinal) && !m.Name.StartsWith("set_", StringComparison.Ordinal) && !m.Name.Contains("<"));
  var types = new List<Type?> { typeof(FleckMaker), typeof(MoteMaker), typeof(Effecter), typeof(SoundStarter), typeof(CompFleckEmitterLongTerm), AccessTools.TypeByName("Verse.FishShadowComponent") };
  types.AddRange(typeof(SubEffecter).Assembly.GetTypes().Where(t => typeof(SubEffecter).IsAssignableFrom(t)));
  foreach (var type in types)
   foreach (var m in Declared(type))
    if (done.Add(m)) yield return m;
  // Constructors too: some sub-effecters draw their first interval when the effecter is made, and
  // effecters are made only where they are shown.
  foreach (var type in types.Concat(new[] { typeof(Effecter) }))
   foreach (var c in type == null ? Enumerable.Empty<ConstructorInfo>() : AccessTools.GetDeclaredConstructors(type).Where(c => !c.IsStatic && c.GetMethodBody() != null))
    if (done.Add(c)) yield return c;
  foreach (var m in Declared(typeof(EffecterDef)).Where(m => m.Name.StartsWith("Spawn", StringComparison.Ordinal)))
   if (done.Add(m)) yield return m;
  // Anomaly undercave: ambient effects (dust), rolled with Rand and gated on the camera. The collapse itself drops
  // rocks and belongs to the shared simulation (UndercaveCollapsePatch).
  var undercave = AccessTools.TypeByName("RimWorld.UndercaveMapComponent");
  foreach (var name in new[] { "TriggerAmbientFX", "ReadFxQueue" }) {
   var m = undercave == null ? null : AccessTools.Method(undercave, name);
   if (m != null && done.Add(m)) yield return m;
  }
  // Ritual decorations: a mote is made only for a player who is looking at the place, and its turn, size and
  // colour are rolled by the ritual effect itself, outside MoteMaker.
  foreach (var name in new[] { nameof(RitualVisualEffect.Setup), nameof(RitualVisualEffect.Tick) }) {
   var m = AccessTools.Method(typeof(RitualVisualEffect), name);
   if (m != null && done.Add(m)) yield return m;
  }
  var call = AccessTools.Method(typeof(Pawn_CallTracker), "TryDoCall");
  if (call != null && done.Add(call)) yield return call;
 }

 static void Prefix(out bool __state) {
  __state = Session.LockstepControllingClock;
  if (__state) Rand.PushState(unchecked(++salt * 486187739 + UnityEngine.Time.frameCount));
 }

 static Exception? Finalizer(bool __state, Exception? __exception, MethodBase __originalMethod) {
  if (__state) Rand.PopState();
  if (__exception != null) PatchSafety.Report(__exception, __originalMethod);
  return __exception;
 }
}
}

namespace RimCoop {
/// <summary>
/// D-24 (Anomaly): three simulation decisions ask whether the player can see a cell: an unnatural
/// corpse moves or acts only outside the camera rect (UnnaturalCorpse.IsOutsideView,
/// UnnaturalCorpseTracker.UpdateCorpseState), and entities emerge in a nearby cell the player cannot
/// see (AnomalyUtility.TryGetNearbyUnseenCell). Each player's camera differs, so inside the shared
/// simulation the camera rect is empty on every peer: nothing counts as watched.
/// </summary>
[HarmonyPatch]
static class SimViewRectPatch {
 static readonly MethodInfo viewRect = AccessTools.PropertyGetter(typeof(CameraDriver), nameof(CameraDriver.CurrentViewRect));
 static readonly MethodInfo simViewRect = AccessTools.Method(typeof(SimViewRectPatch), nameof(ViewRect));

 internal static CellRect ViewRect(CameraDriver driver) => Session.InSimulation ? CellRect.Empty : driver.CurrentViewRect;

 static IEnumerable<MethodBase> TargetMethods() {
  foreach (var (type, name) in new[] { ("RimWorld.AnomalyUtility", "TryGetNearbyUnseenCell"), ("Verse.UnnaturalCorpse", "IsOutsideView"), ("Verse.UnnaturalCorpseTracker", "UpdateCorpseState") }) {
   var t = AccessTools.TypeByName(type);
   var m = t == null ? null : AccessTools.Method(t, name);
   if (m != null) yield return m;
  }
 }

 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
  foreach (var instruction in instructions) {
   if (instruction.Calls(viewRect)) { instruction.opcode = System.Reflection.Emit.OpCodes.Call; instruction.operand = simViewRect; }
   yield return instruction;
  }
 }
}

}
