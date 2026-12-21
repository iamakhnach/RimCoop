using System;
using System.Runtime.CompilerServices;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// One line in the log that says whether Harmony on this computer keeps the result of a patched method that
/// returns a large struct. On a Steam Deck (native Linux) such a copy once handed its caller a broken value
/// (see <see cref="PatchSafety.ReturnsStruct"/>), and the shared math rewrites some methods of this kind, so a
/// player's log has to answer this. Diagnostics only: nothing else depends on the result.
/// </summary>
internal static class PlatformCheck {
 // Larger than two registers, so it comes back through a hidden pointer, like FleckCreationData.
 struct Large { public long A, B, C, D, E; }

 [MethodImpl(MethodImplOptions.NoInlining)]
 static Large Probe(long seed) => new Large { A = seed, B = seed + 1, C = seed + 2, D = seed + 3, E = seed + 4 };

 static IEnumerable<CodeInstruction> Unchanged(IEnumerable<CodeInstruction> instructions) => instructions;

 internal static void Run() {
  string result;
  try {
   // Patched before its first call, so no caller has compiled the original in.
   new Harmony("stickeers.rimcoop.platformcheck").Patch(AccessTools.Method(typeof(PlatformCheck), nameof(Probe)),
    transpiler: new HarmonyMethod(typeof(PlatformCheck), nameof(Unchanged)));
   var v = Probe(40);
   result = v.A == 40 && v.B == 41 && v.C == 42 && v.D == 43 && v.E == 44 ? "ok" : "BROKEN";
  } catch (Exception e) { result = "failed (" + e.GetBaseException().GetType().Name + ")"; }
  Log.Message("[RimCoop] Platform: " + Application.platform + ", " + SystemInfo.operatingSystem + "; patched struct return: " + result +
   "; shared math rewrote " + CrossPlatformMath.StructReturns + " methods returning a struct.");
 }
}
}
