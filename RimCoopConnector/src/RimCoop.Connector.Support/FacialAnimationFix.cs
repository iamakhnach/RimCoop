using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>
/// [NL] Facial Animation picks a pawn's face, eye colour and odd eye at random when the pawn is first drawn (and again
/// after a change of gender or genes): each player saw another face. In co-op those picks are made on a random stream
/// seeded by the pawn, so they are the same for everyone and the shared stream is left alone.
/// </summary>
internal static class FacialAnimationFix {
 internal const string PackageId = "Nals.FacialAnimation";
 internal static readonly MethodInfo? Nodes = AccessTools.TypeByName("FacialAnimation.DrawFaceGraphicsComp") is { } type
  ? AccessTools.DeclaredMethod(type, "CompRenderNodes") : null;
}

[ForMod(FacialAnimationFix.PackageId)]
[HarmonyPatch]
static class FacialAnimationFacePatch {
 static bool Prepare() => FacialAnimationFix.Nodes != null;
 static MethodBase TargetMethod() => FacialAnimationFix.Nodes!;
 static void Prefix(ThingComp __instance, out bool __state) {
  __state = Session.LockstepControllingClock && __instance.parent != null;
  if (__state) Rand.PushState(Gen.HashCombineInt(__instance.parent!.thingIDNumber, 0x46414345));
 }
 static void Finalizer(bool __state) { if (__state) Rand.PopState(); }
}
}
