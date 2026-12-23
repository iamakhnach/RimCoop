using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>A RimWorld of Magic, the living wall: it looks for a target and a path on threads of its own, and the answer
/// arrives at a different tick on every computer. In a shared game the same work is done on the spot.</summary>
[ForMod(TorannMagicSupport.PackageId)]
[HarmonyPatch]
static class TorannMagicThreadPatch {
 static MethodBase? Target => AccessTools.TypeByName("TorannMagic.FlyingObject_LivingWall") is { } t ? AccessTools.DeclaredMethod(t, "TickInterval") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
  var create = AccessTools.Constructor(typeof(Thread), new[] { typeof(ThreadStart) });
  foreach (var i in instructions) {
   if (i.opcode == OpCodes.Newobj && Equals(i.operand, create)) { i.opcode = OpCodes.Call; i.operand = AccessTools.Method(typeof(TorannMagicThreadPatch), nameof(Make)); }
   yield return i;
  }
 }
 public static Thread Make(ThreadStart work) {
  if (!Session.LockstepControllingClock) return new Thread(work);
  work();
  return new Thread(() => { });
 }
}
}
