using System;
using System.Collections.Generic;
using System.Linq;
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

 /// <summary>The face editor changes the head, hair, body and face of the pawn it keeps in a static field: without
 /// this the general window watch never saw that pawn, and the change stayed on one computer.</summary>
 internal static void Register() {
  var selected = AccessTools.TypeByName("FacialAnimation.NL_SelectPartWindow") is { } window ? AccessTools.Field(window, "selectedPawn") : null;
  if (selected == null) { Log.Warning("[RimCoop] [NL] Facial Animation has changed: the face editor is not synchronized."); return; }
  ModWindowWatch.ExtraRoots["FacialAnimation.NL_SelectPartWindow"] = () => {
   if ((selected.GetValue(null) as Pawn ?? Find.Selector?.SingleSelectedThing as Pawn) is not { } pawn) return Enumerable.Empty<object?>();
   return new object?[] { pawn, pawn.story, pawn.style }.Concat(pawn.AllComps);
  };
 }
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
