using System;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>
/// Vanilla Trading Expanded draws a table of a thousand random contract markups when the game is launched (and when
/// its settings are saved), and contracts made in the shared game read it: every computer had its own table. The table
/// is now drawn from a fixed seed, so equal settings give equal tables.
/// </summary>
internal static class TradingMarkupFix {
 internal const string PackageId = "VanillaExpanded.VanillaTradingExpanded";
 const int Seed = 0x52434D4B;

 internal static void Register() {
  try {
   var init = AccessTools.Method("VanillaTradingExpanded.Utils:InitMarkupValues") ?? throw new MissingMethodException("VanillaTradingExpanded.Utils.InitMarkupValues");
   new Harmony("stickeers.rimcoop.tradingmarkup").Patch(init,
    prefix: new HarmonyMethod(typeof(TradingMarkupFix), nameof(Push)), finalizer: new HarmonyMethod(typeof(TradingMarkupFix), nameof(Pop)));
   // The mod may have drawn its table already, before the patch.
   init.Invoke(null, null);
  } catch (Exception e) { Log.Warning("[RimCoop] Vanilla Trading Expanded: contract markups are not the same for all players: " + e); }
 }

 static void Push() => Rand.PushState(Seed);
 static void Pop() => Rand.PopState();
}
}
