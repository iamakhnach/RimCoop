using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.Sound;

namespace RimCoop {
/// <summary>
/// A right-click order that asks for a place or a thing afterwards. The order runs on every peer, so its cursor opened
/// on every screen, and what was picked happened only on the computer that picked. The cursor is now shown to the
/// player who gave the order, and <see cref="Choice"/> sends the pick as a shared order.
/// </summary>
internal static class SharedAim {
 /// <summary>What to do with the pick instead of the game's own code, for a cursor opened while it is set.</summary>
 internal static Action<LocalTargetInfo>? Choice;

 /// <summary>Whether a pick has to be sent: a button's own replay (GizmoInput) already carries its target.</summary>
 internal static bool Needed => Session.LockstepControllingClock && GizmoInput.Replaying == null && GizmoInput.Local == null && DevTools.CheatWindows == null;

 internal static bool ForAnotherPlayer => Session.InSimulation && Needed && Session.CurrentCommandScope != null && !Session.IsLocalScope(Session.CurrentCommandScope);

 internal static Action With(Action open, Action<LocalTargetInfo> choice) => () => {
  if (!Needed) { open(); return; }
  Choice = choice;
  try { open(); } finally { Choice = null; }
 };
}

[HarmonyPatch]
static class SharedAimCursorPatch {
 static IEnumerable<MethodBase> TargetMethods() => AccessTools.GetDeclaredMethods(typeof(Targeter)).Where(m => m.Name == nameof(Targeter.BeginTargeting));
 [HarmonyPriority(Priority.First)]
 static bool Prefix() => !SharedAim.ForAnotherPlayer;
}

[HarmonyPatch]
static class PermitCursorPatch {
 static IEnumerable<MethodBase> TargetMethods() => AccessTools.GetDeclaredMethods(typeof(Targeter))
  .Where(m => m.Name == nameof(Targeter.BeginTargeting) && m.GetParameters()[0].ParameterType == typeof(ITargetingSource));
 static void Postfix(object[] __args) {
  if (__args[0] is RoyalTitlePermitWorker_Targeted worker && Session.LockstepControllingClock) PermitSync.CursorOpened(worker);
 }
}

[HarmonyPatch]
static class SharedAimChoicePatch {
 static IEnumerable<MethodBase> TargetMethods() => AccessTools.GetDeclaredMethods(typeof(Targeter))
  .Where(m => m.Name == nameof(Targeter.BeginTargeting) && m.GetParameters().Any(p => p.Name == "action" && p.ParameterType == typeof(Action<LocalTargetInfo>)));
 static void Prefix(ref Action<LocalTargetInfo> action) {
  if (SharedAim.Choice == null) return;
  action = SharedAim.Choice;
  SharedAim.Choice = null;
 }
}

/// <summary>Sending the nociosphere: the landing place was written only where it was picked.</summary>
[HarmonyPatch(typeof(CompNociosphere), "TargetLocation")]
static class NociosphereSendPatch {
 static void Prefix(CompNociosphere __instance, Pawn caster) {
  if (SharedAim.Needed) SharedAim.Choice = t => SharedCalls.SendNociosphere(__instance, caster, t.Cell.x, t.Cell.z);
 }
 static void Finalizer() => SharedAim.Choice = null;

 internal static readonly AccessTools.FieldRef<CompNociosphere, IntVec3> Destination = AccessTools.FieldRefAccess<CompNociosphere, IntVec3>("sendLocation");
}

/// <summary>Capturing an entity, or moving it to another platform, by a right-click order: the platform was remembered only where it was picked.</summary>
[HarmonyPatch(typeof(StudyUtility), nameof(StudyUtility.TargetHoldingPlatformForEntity))]
static class HoldingPlatformChoicePatch {
 static void Prefix(Pawn? carrier, Thing entity, bool transferBetweenPlatforms, Thing? sourcePlatform) {
  if (carrier != null && SharedAim.Needed) SharedAim.Choice = t => SharedCalls.HoldEntity(carrier, entity, transferBetweenPlatforms, sourcePlatform, t.Thing);
 }
 static void Finalizer() => SharedAim.Choice = null;
}

/// <summary>Pushing a nociosphere or a fleshmass nucleus somewhere: the job was started only where the place was picked.</summary>
[HarmonyPatch(typeof(CompPushable), nameof(CompPushable.CompFloatMenuOptions))]
static class PushOrderPatch {
 static IEnumerable<FloatMenuOption> Postfix(IEnumerable<FloatMenuOption> __result, CompPushable __instance, Pawn selPawn) {
  foreach (var option in __result) {
   if (option.action != null) option.action = SharedAim.With(option.action, t => SharedCalls.Push(__instance, selPawn, t.Cell.x, t.Cell.z));
   yield return option;
  }
 }
}

/// <summary>The order to look at the monolith also marks its letter as sent, and that happened only where the pawn was picked.</summary>
[HarmonyPatch(typeof(Building_VoidMonolith), nameof(Building_VoidMonolith.OrderForceTarget))]
static class MonolithOrderPatch {
 static bool Prefix(Building_VoidMonolith __instance, LocalTargetInfo target) {
  if (!SharedCalls.Capturing || target.Pawn == null) return true;
  SharedCalls.OrderMonolith(__instance, target.Pawn);
  return false;
 }
}

/// <summary>An item that is used on a chosen pawn or corpse (serums, resurrector and the like): the choice and the user were
/// kept in the item's fields only on the computer that picked, so the effect happened only there.</summary>
[HarmonyPatch(typeof(CompTargetable), nameof(CompTargetable.OrderForceTarget))]
static class TargetedUsePatch {
 internal static readonly AccessTools.FieldRef<CompTargetable, Pawn?> User = AccessTools.FieldRefAccess<CompTargetable, Pawn?>("caster");
 static bool Prefix(CompTargetable __instance, LocalTargetInfo target) {
  if (!SharedCalls.Capturing || target.Thing == null) return true;
  var user = User(__instance);
  if (user != null) SharedCalls.UseOnTarget(__instance, user, target.Thing);
  User(__instance) = null;
  return false;
 }
}

/// <summary>Sending a pawn to analyze a thing with the button's cursor also lifts the thing's "forbidden", and that happened only where the pawn was picked.</summary>
[HarmonyPatch(typeof(CompAnalyzable), nameof(CompAnalyzable.OrderForceTarget))]
static class AnalysisOrderPatch {
 static bool Prefix(CompAnalyzable __instance, LocalTargetInfo target) {
  if (!SharedCalls.Capturing || target.Pawn == null) return true;
  SharedCalls.OrderAnalysis(__instance, target.Pawn);
  return false;
 }
}

/// <summary>The atmospheric heater's temperature buttons act through the group of selected heaters, which the replay of buttons does not run.</summary>
[HarmonyPatch]
static class AtmosphericHeaterButtonPatch {
 static readonly Type command = AccessTools.Inner(typeof(Comp_AtmosphericHeater), "Command_GroupedTempChange");
 static readonly AccessTools.FieldRef<object, Comp_AtmosphericHeater> heater = AccessTools.FieldRefAccess<Comp_AtmosphericHeater>(command, "heater");
 static readonly AccessTools.FieldRef<object, float> offset = AccessTools.FieldRefAccess<float>(command, "offset");
 static readonly MethodInfo change = AccessTools.Method(typeof(CompTempControl), "InterfaceChangeTargetTemperature");
 static MethodBase TargetMethod() => AccessTools.Method(command, "ProcessGroupInput");
 static bool Prefix(object __instance) {
  if (!SharedCalls.Capturing) return true;
  SharedCalls.ChangeHeater(heater(__instance), offset(__instance));
  return false;
 }
 internal static bool Is(Command c) => c.GetType() == command;
 internal static void Change(Comp_AtmosphericHeater comp, float by) => change.Invoke(comp, new object[] { by });
}

/// <summary>Reading the heater's temperature makes the map's heat condition when there is none. Looking at a heater must not:
/// outside the shared simulation a missing condition reads as its default.</summary>
[HarmonyPatch(typeof(Comp_AtmosphericHeater), "Condition", MethodType.Getter)]
static class AtmosphericHeaterReadPatch {
 static bool Prefix(Comp_AtmosphericHeater __instance, ref GameCondition_UnnaturalHeat __result) {
  if (!Session.LockstepControllingClock || Session.InSimulation) return true;
  if (__instance.parent.Map.gameConditionManager.GetActiveCondition(GameConditionDefOf.UnnaturalHeat) != null) return true;
  __result = new GameCondition_UnnaturalHeat { def = GameConditionDefOf.UnnaturalHeat };
  return false;
 }
}

/// <summary>Choosing what a creepjoiner is like removes excluded choices from the game's own lists until it is closed, so a
/// player who has just started the game picked from other lists than one who had played. The lists are put back.</summary>
[HarmonyPatch]
static class CreepJoinerListsPatch {
 static IEnumerable<MethodBase> TargetMethods() => AccessTools.GetDeclaredMethods(typeof(CreepJoinerUtility))
  .Where(m => m.Name == "GetCreepjoinerSpecifics" || (m.Name == nameof(CreepJoinerUtility.GenerateAndSpawn) && m.GetParameters().Length == 2));

 static Action Keep<T>() where T : Def {
  var list = DefDatabase<T>.AllDefsListForReading;
  var copy = list.ToList();
  return () => { if (list.Count != copy.Count) { list.Clear(); list.AddRange(copy); } };
 }
 static void Prefix(out Action __state) =>
  __state = Keep<CreepJoinerBenefitDef>() + Keep<CreepJoinerDownsideDef>() + Keep<CreepJoinerAggressiveDef>() + Keep<CreepJoinerRejectionDef>();
 static void Finalizer(Action __state) => __state?.Invoke();
}

/// <summary>A revealed sightstealer sends a letter or, within a minute of the last one, a message. The minute was real time
/// and remembered per computer; it is now a minute of game time, kept in the save.</summary>
[HarmonyPatch(typeof(CompSightstealer), nameof(CompSightstealer.Notify_BecameVisible))]
static class SightstealerLetterPatch {
 const int Never = -99999, Pause = 3600;
 internal static int LastTick = Never;
 static readonly AccessTools.FieldRef<float> lastNotified = AccessTools.StaticFieldRefAccess<float>(AccessTools.Field(typeof(CompSightstealer), "lastNotified"));
 static readonly AccessTools.FieldRef<CompSightstealer, int> lastDetected = AccessTools.FieldRefAccess<CompSightstealer, int>("lastDetectedTick");

 static void Prefix(CompSightstealer __instance, out int __state) {
  __state = lastDetected(__instance);
  if (!Session.LockstepControllingClock) return;
  lastNotified() = Find.TickManager.TicksGame > LastTick + Pause ? Never : RealTime.LastRealTime;
  lastDetected(__instance) = Never;   // tells the postfix whether the game got as far as notifying
 }
 static void Postfix(CompSightstealer __instance, int __state) {
  if (!Session.LockstepControllingClock) return;
  if (lastDetected(__instance) == Never) lastDetected(__instance) = __state;
  else LastTick = Find.TickManager.TicksGame;
 }
}

/// <summary>Moments the game forgets to save. A player who joined from the save had them reset while the host had not.</summary>
[HarmonyPatch(typeof(GameComponent_Anomaly))]
static class AnomalySavePatch {
 static readonly AccessTools.FieldRef<GameComponent_Anomaly, int> fireLevelIncident = AccessTools.FieldRefAccess<GameComponent_Anomaly, int>("fireLevelIncidentTick");

 [HarmonyPostfix, HarmonyPatch(MethodType.Constructor, typeof(Game))]
 static void Made() => SightstealerLetterPatch.LastTick = -99999;

 [HarmonyPostfix, HarmonyPatch(nameof(GameComponent_Anomaly.ExposeData))]
 static void Save(GameComponent_Anomaly __instance) {
  Scribe_Values.Look(ref fireLevelIncident(__instance), "rimcoop_fireLevelIncidentTick", -99999);
  Scribe_Values.Look(ref __instance.metalHellClosedTick, "rimcoop_metalHellClosedTick", -99999);
  Scribe_Values.Look(ref SightstealerLetterPatch.LastTick, "rimcoop_sightstealerTick", -99999);
 }
}

/// <summary>
/// The collapse of the cave under a pit gate: falling rocks change the map, but the game rolls them only while the player
/// looks at the cave. In co-op they fall while there are colonists in the cave, the same on every peer; the shaking and the
/// rumble are for those who look at it.
/// </summary>
[HarmonyPatch(typeof(UndercaveMapComponent), nameof(UndercaveMapComponent.MapComponentTick))]
static class UndercaveCollapsePatch {
 static readonly SimpleCurve everyTicks = new SimpleCurve { new CurvePoint(14f, 2500f), new CurvePoint(1f, 45f) };
 static readonly MethodInfo collapse = AccessTools.Method(typeof(UndercaveMapComponent), "TriggerCollapseFX");
 static readonly MethodInfo ambient = AccessTools.Method(typeof(UndercaveMapComponent), "TriggerAmbientFX");
 static readonly AccessTools.FieldRef<UndercaveMapComponent, Sustainer?> rumble = AccessTools.FieldRefAccess<UndercaveMapComponent, Sustainer?>("collapsingSustainer");

 static bool Prefix(UndercaveMapComponent __instance) {
  if (!Session.LockstepControllingClock) return true;
  var gate = __instance.pitGate;
  var map = __instance.map;
  bool watched = ReferenceEquals(SimMap.Viewed, map);
  bool collapsing = gate != null && gate.IsCollapsing;
  Rumble(__instance, watched && collapsing ? gate!.CollapseStage : 0);
  if (collapsing && map.mapPawns.SpawnedPawnsInFaction(Faction.OfPlayer).Count > 0) {
   bool first = gate!.CollapseStage == 1;
   if (Rand.MTBEventOccurs(everyTicks.Evaluate(gate.TicksUntilCollapse / 2500f), 1f, 1f)) {
    int dust = first ? Rand.RangeInclusive(10, 15) : Rand.RangeInclusive(15, 20);
    collapse.Invoke(__instance, new object[] { !watched ? 0f : first ? 0.1f : 0.2f, dust });
    if (watched) SoundDefOf.UndercaveRumble.PlayOneShotOnCamera();
   }
  }
  __instance.ReadFxQueue();
  // Drips and dust of the cave are only for who looks at it: what they roll is given back to the shared game.
  if (watched && gate != null) {
   Rand.PushState();
   try { ambient.Invoke(__instance, null); __instance.ReadFxQueue(); }
   finally { Rand.PopState(); }
  }
  return false;
 }

 static void Rumble(UndercaveMapComponent cave, int stage) {
  ref var sound = ref rumble(cave);
  if (stage == 0) { sound?.End(); sound = null; return; }
  if (sound == null || sound.Ended) sound = (stage == 1 ? SoundDefOf.UndercaveCollapsingStage1 : SoundDefOf.UndercaveCollapsingStage2).TrySpawnSustainer(SoundInfo.OnCamera(MaintenanceType.PerTick));
  sound?.Maintain();
 }
}

/// <summary>A flying pawn's cell was worked out when it was drawn, so it depended on who was looking. The simulation now works it
/// out every tick, and drawing finds it done.</summary>
[HarmonyPatch(typeof(PawnFlyer), "TickInterval")]
static class FlyerPositionPatch {
 static readonly MethodInfo recompute = AccessTools.Method(typeof(PawnFlyer), "RecomputePosition");
 static void Postfix(PawnFlyer __instance) { if (Session.InSimulation && __instance.Spawned) recompute.Invoke(__instance, null); }
}

/// <summary>The incinerator's and the burner ability's spray start at the shooter's drawn position (see SimDrawPos).</summary>
[HarmonyPatch]
static class BurnerOriginPatch {
 static readonly MethodInfo drawPos = AccessTools.PropertyGetter(typeof(Thing), nameof(Thing.DrawPos));
 static IEnumerable<MethodBase> TargetMethods() {
  var types = new[] { typeof(Verb_ArcSpray), typeof(CompAbilityEffect_Burner) };
  foreach (var type in types.Concat(types.SelectMany(t => t.GetNestedTypes(AccessTools.all))))
   foreach (var m in AccessTools.GetDeclaredMethods(type))
    if (!m.IsAbstract && m.GetMethodBody() != null && IlCalls.Of(m).Any(c => c.Name == drawPos.Name && c.DeclaringType!.IsAssignableFrom(typeof(Pawn)))) yield return m;
 }
 static IEnumerable<HarmonyLib.CodeInstruction> Transpiler(IEnumerable<HarmonyLib.CodeInstruction> code) => SimDrawPos.Replace(code);
}
}

namespace RimCoop {
/// <summary>A thing that goes away after its effect does not save when: a player who joined meanwhile would keep it longer than
/// the host. The moment is counted from when it appeared, which is saved.</summary>
[HarmonyPatch(typeof(CompDestroyAfterEffect), nameof(CompDestroyAfterEffect.CompTick))]
static class DestroyAfterEffectPatch {
 static void Prefix(CompDestroyAfterEffect __instance) {
  if (__instance.destructionTick < 0 && __instance.parent.TickSpawned >= 0) __instance.destructionTick = __instance.parent.TickSpawned + __instance.Props.effecterDef.maintainTicks;
 }
}
}
