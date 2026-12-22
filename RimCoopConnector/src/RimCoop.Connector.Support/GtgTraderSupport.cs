using System;
using System.Collections;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>
/// GTG Trader Core raises a mercenary's price with each one already in the cart and keeps that count in static fields,
/// filled by the trade window. A replayed deal had the counts of whatever each computer's window showed last, so the
/// silver paid differed. Around a replayed deal the count is taken from the deal's own numbers.
/// </summary>
internal static class GtgTraderSupport {
 internal const string PackageId = "Teiwaz.GTGTraderCore";

 internal static void Register() {
  var cart = AccessTools.TypeByName("GTGTraderCore.GTGTC_CartStateManager");
  var locked = cart == null ? null : AccessTools.Field(cart, "LockedMultipliers");
  var population = cart == null ? null : AccessTools.Field(cart, "CachedCartPopulation");
  var refresh = cart == null ? null : AccessTools.Method(cart, "RefreshCartAndInvalidateCaches");
  if (locked == null || population == null || refresh == null) { Log.Warning("[RimCoop] GTG Trader Core has changed: its trade cart is not there."); return; }
  ModHooks.TradeCartForget = () => { (locked.GetValue(null) as IDictionary)?.Clear(); population.SetValue(null, 0f); };
  ModHooks.TradeCartCount = () => refresh.Invoke(null, null);
 }
}
}
