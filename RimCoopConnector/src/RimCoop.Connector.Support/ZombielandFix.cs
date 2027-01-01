using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>
/// Zombieland has its own Multiplayer support. The symbiant's cached figures could still be counted by one player's
/// inspect pane, which moved the pause until the next count: in the shared game only the simulation counts them.
/// </summary>
[ForMod(ZombielandSymbiantFix.PackageId)]
[HarmonyPatch]
static class ZombielandSymbiantFix {
 internal const string PackageId = "brrainz.zombieland";
 static MethodBase? Target => AccessTools.Method("ZombieLand.ZombieSymbiant:RefreshSymbiosisMetrics");

 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;

 static bool Prefix(bool __0) => __0 || !Session.LockstepControllingClock || Session.InSimulation || MpApi.MpBridge.Executing > 0;
}

/// <summary>
/// A thumper's dust wave that reached its full size was removed once its particles had faded, and they fade by each
/// computer's real time. In the shared game it is removed by game time alone.
/// </summary>
[ForMod(ZombielandSymbiantFix.PackageId)]
[HarmonyPatch]
static class ZombielandThumperFix {
 static MethodBase? Target => AccessTools.Method("ZombieLand.ZombieThumper:Tick");

 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;

 static MethodInfo? alive;

 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
  foreach (var i in instructions) {
   if (i.operand is MethodInfo m && m.Name == "IsAlive" && m.DeclaringType?.Name == "ParticleSystem" && m.GetParameters().Length == 1) {
    alive = m;
    i.opcode = OpCodes.Call;
    i.operand = AccessTools.Method(typeof(ZombielandThumperFix), nameof(Alive));
   }
   yield return i;
  }
 }

 static bool Alive(object particles, bool withChildren) =>
  Session.LockstepControllingClock || (bool)alive!.Invoke(particles, new object[] { withChildren });
}
}
