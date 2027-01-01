using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>[sbz] Fridge walks a hash set of fridges when it lists goods for orbital trade, and that order can differ
/// between the host and a guest who joined later: in co-op the list is sorted.</summary>
[ForMod("sbz.NeatStorageFridge")]
[HarmonyPatch(typeof(TradeUtility), nameof(TradeUtility.AllLaunchableThingsForTrade))]
static class FridgeTradeOrderPatch {
 [HarmonyPriority(Priority.Last)]
 static void Postfix(ref IEnumerable<Thing> __result) {
  if (Session.LockstepControllingClock) __result = __result.OrderBy(t => t.thingIDNumber).ToList();
 }
}
}
