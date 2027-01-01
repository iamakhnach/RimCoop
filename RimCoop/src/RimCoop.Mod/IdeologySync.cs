using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.QuestGen;
using UnityEngine;
using Verse;
using Verse.AI;

namespace RimCoop {
/// <summary>
/// The styling station's window tries looks on the pawn itself. The pawn belongs to the shared simulation, so what is tried on
/// is kept with the window: the pawn has it only while the window draws. The window is opened by a pawn's job, on every peer,
/// and is shown to the player who gave that job (DialogSync.OnSimWindow).
/// </summary>
[HarmonyPatch(typeof(Dialog_StylingStation), nameof(Dialog_StylingStation.DoWindowContents))]
static class StylingPreviewPatch {
 internal sealed class Look {
  HairDef? hair; BeardDef? beard; TattooDef? face, body; BodyTypeDef? bodyType; HeadTypeDef? head; Color? skin;
  internal static Look Of(Pawn p) => new Look { hair = p.story.hairDef, beard = p.style.beardDef, face = p.style.FaceTattoo, body = p.style.BodyTattoo, bodyType = p.story.bodyType, head = p.story.headType, skin = p.story.skinColorOverride };
  internal void Put(Pawn p) {
   p.story.hairDef = hair; p.style.beardDef = beard; p.style.FaceTattoo = face; p.style.BodyTattoo = body;
   p.story.bodyType = bodyType; p.story.headType = head; p.story.skinColorOverride = skin;
  }
 }

 internal static readonly AccessTools.FieldRef<Dialog_StylingStation, Pawn> PawnOf = AccessTools.FieldRefAccess<Dialog_StylingStation, Pawn>("pawn");
 static readonly AccessTools.FieldRef<Dialog_StylingStation, Thing?> station = AccessTools.FieldRefAccess<Dialog_StylingStation, Thing?>("stylingStation");
 static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Dialog_StylingStation, Look> tried = new System.Runtime.CompilerServices.ConditionalWeakTable<Dialog_StylingStation, Look>();

 /// <summary>The window being drawn, and whether it is the developer's one (without a station), which changes the pawn at once.</summary>
 internal static Dialog_StylingStation? Drawing;
 internal static bool DevMode => Drawing != null && station(Drawing) == null;

 static void Prefix(Dialog_StylingStation __instance, out Look? __state) {
  __state = null;
  if (!SharedCalls.Capturing) return;
  var pawn = PawnOf(__instance);
  __state = Look.Of(pawn);
  Drawing = __instance;
  if (tried.TryGetValue(__instance, out var look)) look.Put(pawn);
 }
 static void Finalizer(Dialog_StylingStation __instance, Look? __state) {
  if (__state == null) return;
  Drawing = null;
  var pawn = PawnOf(__instance);
  tried.Remove(__instance);
  tried.Add(__instance, Look.Of(pawn));
  __state.Put(pawn);
  // The portrait and the pawn on the map share one picture: once the window is gone it must be the pawn's own again.
  if (!Find.WindowStack.IsOpen(__instance)) pawn.Drawer.renderer.SetAllGraphicsDirty();
 }
}

/// <summary>Accepting: the dyes and the note that the outfit changed are shared; the look and the job already were.</summary>
[HarmonyPatch(typeof(Dialog_StylingStation), "ApplyApparelColors")]
static class StylingAcceptPatch {
 static readonly AccessTools.FieldRef<Dialog_StylingStation, Dictionary<Apparel, Color>> colors = AccessTools.FieldRefAccess<Dialog_StylingStation, Dictionary<Apparel, Color>>("apparelColors");
 static bool Prefix(Dialog_StylingStation __instance) {
  if (!SharedCalls.Capturing) return true;
  var changed = colors(__instance).Where(c => c.Key.GetColorIgnoringTainted() != c.Value).ToList();
  SharedCalls.DyeOutfit(StylingPreviewPatch.PawnOf(__instance), changed.Select(c => c.Key).ToList(), changed.Select(c => c.Value).ToList(), StylingPreviewPatch.DevMode);
  return false;
 }
}

/// <summary>The developer's styling window changes the pawn at once: the whole look is shared.</summary>
[HarmonyPatch(typeof(Pawn_StyleTracker), nameof(Pawn_StyleTracker.Notify_StyleItemChanged))]
static class StylingDevAcceptPatch {
 static bool Prefix(Pawn_StyleTracker __instance) {
  if (!SharedCalls.Capturing || !StylingPreviewPatch.DevMode) return true;
  var p = __instance.pawn;
  SharedCalls.SetLook(p, p.story.hairDef, p.style.beardDef, p.style.FaceTattoo, p.style.BodyTattoo, p.story.bodyType, p.story.headType, p.story.skinColorOverride.HasValue, p.story.skinColorOverride ?? Color.white);
  return false;
 }
}

/// <summary>The baby's social tab sorted the shared list of the ideoligions it hears about; it now gets a sorted copy.</summary>
[HarmonyPatch(typeof(Pawn_IdeoTracker), nameof(Pawn_IdeoTracker.BabyIdeoExposureSorted), MethodType.Getter)]
static class BabyIdeoExposurePatch {
 static readonly AccessTools.FieldRef<Pawn_IdeoTracker, List<Pawn_IdeoTracker.IdeoExposureWeight>?> exposure = AccessTools.FieldRefAccess<Pawn_IdeoTracker, List<Pawn_IdeoTracker.IdeoExposureWeight>?>("babyIdeoExposure");
 static bool Prefix(Pawn_IdeoTracker __instance, ref List<Pawn_IdeoTracker.IdeoExposureWeight>? __result) {
  if (!Session.LockstepControllingClock || Session.InSimulation) return true;
  __result = exposure(__instance)?.ToList();
  __result?.Sort();
  return false;
 }
}

/// <summary>The delay before the raid of the ancient signal quest was rolled once, when the game was started: another one on
/// each computer. It is rolled for every quest in the shared simulation.</summary>
[HarmonyPatch(typeof(QuestNode_Root_AncientSignalActivation), "RunInt")]
static class AncientSignalDelayPatch {
 static readonly FieldInfo delay = AccessTools.Field(typeof(QuestNode_Root_AncientSignalActivation), "RaidDelayTicks");
 static void Prefix() { if (Session.LockstepControllingClock) delay.SetValue(null, 60 * Rand.Range(5, 10)); }
}

/// <summary>Counting believers stopped while the window for setting up an ideoligion was open. Only the host has it (the move
/// through the Archonexus), so inside the shared simulation it does not count as open.</summary>
[HarmonyPatch]
static class ConfigureIdeoOpenPatch {
 static bool IsOpen(WindowStack stack) => !Session.InSimulation && stack.IsOpen<Dialog_ConfigureIdeo>();
 static IEnumerable<MethodBase> TargetMethods() => new MethodBase[] {
  AccessTools.Method(typeof(Ideo), nameof(Ideo.RecacheColonistBelieverCount)),
  AccessTools.Method(typeof(FactionIdeosTracker), nameof(FactionIdeosTracker.RecalculateIdeosBasedOnPlayerPawns)),
 };
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) {
  bool done = false;
  foreach (var i in code) {
   if (i.operand is MethodInfo m && m.Name == nameof(WindowStack.IsOpen) && m.IsGenericMethod && m.GetGenericArguments()[0] == typeof(Dialog_ConfigureIdeo)) {
    done = true;
    yield return new CodeInstruction(System.Reflection.Emit.OpCodes.Call, AccessTools.Method(typeof(ConfigureIdeoOpenPatch), nameof(IsOpen))).WithLabels(i.labels).WithBlocks(i.blocks);
    continue;
   }
   yield return i;
  }
  if (!done) Log.Warning("[RimCoop] Could not find the ideoligion window check.");
 }
}

/// <summary>Starting a biosculpter cycle from the pod: the pod remembers who is coming only when the job is accepted at once,
/// and an order sent from the interface never is. The whole start is one shared order.</summary>
[HarmonyPatch(typeof(CompBiosculpterPod), nameof(CompBiosculpterPod.PrepareCycleJob))]
static class BiosculpterStartPatch {
 static bool Prefix(CompBiosculpterPod __instance, Pawn hauler, Pawn biosculptee, CompBiosculpterPod_Cycle cycle, Job job) {
  if (!SharedCalls.Capturing) return true;
  SharedCalls.StartBiosculpting(__instance, hauler, biosculptee, cycle.Props.key, job.def == JobDefOf.CarryToBiosculpterPod);
  return false;
 }
}
}
