using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>
/// More Shader Visuals starts its ripples, sparks and building hit effects from inside the simulation (an explosion,
/// a shot stopped by a shield, a hit on a mech or a wall), and each new effect takes numbers from <see cref="Rand"/>.
/// Whether an effect starts depends on what this computer's video card can draw, so two players could take different
/// amounts. The effects keep their random look, but no longer move the shared sequence.
/// </summary>
[ForMod("assssssqwww.visualtweaks")]
[HarmonyPatch]
static class VisualTweaksEffectRand {
 static readonly string[] Layers = { "ExplosionRippleLayer", "ShieldRippleLayer", "MechSparkLayer", "BuildingImpactLayer" };

 static bool Prepare() => TargetMethods().Any();

 static IEnumerable<MethodBase> TargetMethods() {
  foreach (var name in Layers) {
   var type = AccessTools.TypeByName("VisualTweaks." + name);
   var spawn = type == null ? null : AccessTools.Method(type, "Spawn");
   if (spawn != null) yield return spawn;
  }
 }

 static void Prefix(out bool __state) {
  __state = Session.LockstepControllingClock;
  if (__state) Rand.PushState();
 }

 static void Finalizer(bool __state) {
  if (__state) Rand.PopState();
 }
}
}
