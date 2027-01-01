using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>Transpiler helper: one call in a method swapped for another.</summary>
internal static class IlSwap {
 internal static IEnumerable<CodeInstruction> Replace(IEnumerable<CodeInstruction> instructions, MethodInfo original, MethodInfo replacement, string where) {
  int replaced = 0;
  foreach (var i in instructions) {
   if ((i.opcode == OpCodes.Callvirt || i.opcode == OpCodes.Call) && i.operand is MethodInfo m && m == original) {
    var call = new CodeInstruction(OpCodes.Call, replacement);
    call.labels.AddRange(i.labels); call.blocks.AddRange(i.blocks);
    replaced++;
    yield return call;
    continue;
   }
   yield return i;
  }
  if (replaced != 1) Log.Warning("[RimCoop] Call replacement: expected one " + original.Name + " call in " + where + ", found " + replaced + ".");
 }
}
}
