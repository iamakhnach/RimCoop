using System;
using System.Linq;
using HarmonyLib;
using Verse;

namespace RimCoop;

/// <summary>
/// Enabling RimCoop enables Harmony and puts it first. Works while RimCoop is loaded; a game started with RimCoop
/// but without Harmony is handled by RimCoop.Start.
/// </summary>
[HarmonyPatch(typeof(ModsConfig), nameof(ModsConfig.SetActive), new[] { typeof(string), typeof(bool) })]
internal static class HarmonyWithRimCoop {
 internal const string Harmony = "brrainz.harmony";

 static void Postfix(string modIdentifier, bool active) {
  if (!active || !modIdentifier.StartsWith("stickeers.rimcoop", StringComparison.OrdinalIgnoreCase)) return;
  var mod = ModLister.GetModWithIdentifier(Harmony, true);
  if (mod == null) return;
  if (!mod.Active) ModsConfig.SetActive(mod, true);
  int at = ModsConfig.ActiveModsInLoadOrder.ToList().FindIndex(m => m.SamePackageId(Harmony, true));
  if (at > 0) ModsConfig.TryReorder(at, 0, out _);
 }
}
