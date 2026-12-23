using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>
/// More Faction Interaction seeds the date of a faction's first visit with the object's GetHashCode, which is a
/// different number on every computer. The seed now comes from the faction's id alone.
/// </summary>
[ForMod("Mlie.MoreFactionInteraction")]
[HarmonyPatch]
static class MoreFactionInteractionSeedPatch {
 static MethodBase? Method => AccessTools.PropertyGetter(AccessTools.TypeByName("MoreFactionInteraction.MapComponent_GoodWillTrader"), "NextFactionInteraction");
 static bool Prepare() => AccessTools.TypeByName("MoreFactionInteraction.MapComponent_GoodWillTrader") != null && Method != null;
 static MethodBase TargetMethod() => Method!;

 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
  foreach (var instruction in instructions) {
   if (instruction.operand is MethodInfo { Name: nameof(GetHashCode), DeclaringType: var type } && type == typeof(object))
    instruction.operand = AccessTools.Method(typeof(MoreFactionInteractionSeedPatch), nameof(Salt));
   if (instruction.operand is MethodInfo { Name: nameof(Salt) }) instruction.opcode = System.Reflection.Emit.OpCodes.Call;
   yield return instruction;
  }
 }

 static int Salt(object _) => Find.World.info.Seed;
}
}
