using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Verse;
using RimWorld;

namespace RimCoop {
/// <summary>
/// The falling structure of Vanilla Gravship Expanded takes its picture the first time it is drawn: a temporary world
/// site and map are generated outside the simulation, only on computers that look at it, and every thing, map and site
/// made later gets other IDs. In co-op the picture is not taken: the structure is not seen falling and appears on impact.
/// </summary>
[ForMod("vanillaexpanded.gravship")]
[HarmonyPatch]
static class GravshipLandingPicture {
 static IEnumerable<MethodBase> TargetMethods() => ModFixes.DeclaredMethods("VanillaGravshipExpanded.LandingStructureBase", "DrawGravship");
 static bool Prefix(object? ___capturedTexture) => !Session.LockstepActive || ___capturedTexture != null;
}

/// <summary>
/// A quest of Vanilla Gravship Expanded that gives a thing opens a cursor for its place on every computer, from the
/// simulation: each player would put it down somewhere else. In co-op it goes where the mod puts it when the cursor is
/// closed without a choice.
/// </summary>
[ForMod("vanillaexpanded.gravship")]
[HarmonyPatch]
static class GravshipQuestSpot {
 internal static bool Placing;
 static IEnumerable<MethodBase> TargetMethods() => ModFixes.DeclaredMethods("VanillaGravshipExpanded.QuestPart_SpawnThingInteractive", "Notify_QuestSignalReceived");
 static void Prefix() => Placing = true;
 static void Finalizer() => Placing = false;
}

[ForMod("vanillaexpanded.gravship")]
[HarmonyPatch]
static class GravshipQuestCursor {
 static IEnumerable<MethodBase> TargetMethods() => AccessTools.GetDeclaredMethods(typeof(Targeter))
  .Where(m => m.Name == nameof(Targeter.BeginTargeting) && m.GetParameters().Any(p => p.Name == "actionWhenFinished" && p.ParameterType == typeof(Action)));
 static bool Prefix(object[] __args) {
  if (!GravshipQuestSpot.Placing || !Session.LockstepActive) return true;
  var finished = __args.OfType<Action>().FirstOrDefault();
  if (finished == null) return true;
  finished(); return false;
 }
}
}
