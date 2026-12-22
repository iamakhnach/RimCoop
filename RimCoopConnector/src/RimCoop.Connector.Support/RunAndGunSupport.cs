using System;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>
/// RunAndGun: its switch and its random choice for fleeing enemies are covered by the button replay and the shared
/// random numbers. What is left is the pause between the shots of a burst fired on the move: the mod does not save it,
/// so a computer that loaded the game in the middle of a burst went on with no pause at all.
/// </summary>
internal static class RunAndGunSupport {
 internal const string PackageId = "MemeGoddess.RunAndGun";
 internal static Type? Cooldown => AccessTools.TypeByName("RunAndGun.Stance_RunAndGun_Cooldown");
}

[ForMod(RunAndGunSupport.PackageId)]
[HarmonyPatch(typeof(Stance_Busy), nameof(Stance_Busy.ExposeData))]
static class RunAndGunBurstPatch {
 static bool Prepare() => RunAndGunSupport.Cooldown is Type t && AccessTools.DeclaredField(t, "ticksBetweenBurst") != null;
 static void Postfix(Stance_Busy __instance) {
  if (__instance.GetType() != RunAndGunSupport.Cooldown) return;
  var field = AccessTools.DeclaredField(__instance.GetType(), "ticksBetweenBurst");
  int ticks = (int)field.GetValue(__instance)!;
  Scribe_Values.Look(ref ticks, "rimcoopTicksBetweenBurst");
  field.SetValue(__instance, ticks);
 }
}
}
