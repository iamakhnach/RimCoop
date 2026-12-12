using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimCoop {
// The hauling work giver removes candidates from its working list by index.
// On equal distances the original loop picks the first entry, which can depend
// on the map lister's insertion order. Leave the list intact for other callers.
[ForMod("memegoddess.pickupandhaul")]
[HarmonyPatch]
static class PickUpAndHaulClosestThingPatch {
 static MethodBase? Target() => AccessTools.Method(
  AccessTools.TypeByName("PickUpAndHaul.WorkGiver_HaulToInventory"), "FindClosestThing",
  new[] { typeof(List<Thing>), typeof(IntVec3), typeof(int).MakeByRefType() });

 static bool Prepare() => Target() != null;
 static MethodBase TargetMethod() => Target()!;

 static bool Prefix(List<Thing> __0, IntVec3 __1, ref int __2, ref Thing? __result) {
  if (!Session.InSimulation) return true;
  __2 = -1;
  __result = null;
  int bestDistance = int.MaxValue;
  for (int i = 0; i < __0.Count; i++) {
   var candidate = __0[i];
   int distance = (__1 - candidate.Position).LengthHorizontalSquared;
   if (__result != null && (distance > bestDistance ||
       (distance == bestDistance && candidate.thingIDNumber >= __result.thingIDNumber))) continue;
   __result = candidate;
   __2 = i;
   bestDistance = distance;
  }
  return false;
 }
}

// The unload driver sorts a saved HashSet by category and def name. Equal
// stacks can otherwise be picked in the iteration order of that set. Keep
// the driver's inventory lookup and cleanup logic and change only its sort.
[ForMod("memegoddess.pickupandhaul")]
[HarmonyPatch]
static class PickUpAndHaulUnloadOrderPatch {
 // The method was renamed (and also picks the destination) in the mod's 1.7 build; older builds keep the old name.
 static MethodBase? Target() => AccessTools.TypeByName("PickUpAndHaul.JobDriver_UnloadYourHauledInventory") is Type driver
  ? AccessTools.GetDeclaredMethods(driver).FirstOrDefault(m => m.Name == "FirstUnloadableThingWithDestination" || m.Name == "FirstUnloadableThing")
  : null;

 static bool Prepare() => Target() != null;
 static MethodBase TargetMethod() => Target()!;

 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
  var replace = AccessTools.Method(typeof(PickUpAndHaulUnloadOrderPatch), nameof(ThenByDefName));
  int matches = 0;
  foreach (var instruction in instructions) {
   if (instruction.operand is MethodInfo method && method.DeclaringType == typeof(Enumerable) &&
       method.Name == nameof(Enumerable.ThenBy) && method.GetParameters().Length == 2 &&
       method.ReturnType == typeof(IOrderedEnumerable<Thing>) &&
       method.GetParameters()[1].ParameterType == typeof(Func<Thing, string>)) {
    instruction.operand = replace;
    matches++;
   }
   yield return instruction;
  }
  if (matches == 0) Log.Warning("[RimCoop] Could not identify the Pick Up And Haul unload sort.");
 }

 static IOrderedEnumerable<Thing> ThenByDefName(IOrderedEnumerable<Thing> items, Func<Thing, string> name) {
  if (!Session.InSimulation) return items.ThenBy(name);
  return items.ThenBy(name, StringComparer.Ordinal).ThenBy(thing => thing.thingIDNumber);
 }
}

/// <summary>Pick Up And Haul adds each picked-up stack's share of the capacity to the load: rounded the same way.</summary>
[ForMod("memegoddess.pickupandhaul")]
[HarmonyPatch]
static class PickUpAndHaulEncumbrancePatch {
 static System.Reflection.MethodBase? Target() => AccessTools.Method(AccessTools.TypeByName("PickUpAndHaul.WorkGiver_HaulToInventory"), "AddedEncumberance");
 static bool Prepare() => Target() != null;
 static System.Reflection.MethodBase TargetMethod() => Target()!;
 static void Postfix(ref float __result) { if (CrossPlatformMass.Active) __result = CrossPlatformMass.Fraction(__result); }
}
}
