using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoopLink {
/// <summary>"RimCoop Link" in the main menu, under RimCoop's own button.</summary>
[HarmonyPatch(typeof(MainMenuDrawer), nameof(MainMenuDrawer.DoMainMenuControls), new[] { typeof(UnityEngine.Rect), typeof(bool) })]
static class MenuScope {
 internal static bool Inside, Added;
 static void Prefix() { Inside = true; Added = false; }
 static void Finalizer() { Inside = false; }
}

[HarmonyPatch(typeof(OptionListingUtility), nameof(OptionListingUtility.DrawOptionListing))]
static class MenuButton {
 [HarmonyAfter("stickeers.rimcoop"), HarmonyPriority(Priority.Low)]
 static void Prefix(List<ListableOption> optList) {
  if (!MenuScope.Inside || MenuScope.Added || optList == null || optList.Count == 0 || optList.Any(o => o is ListableOption_WebLink)) return;
  MenuScope.Added = true;
  if (Current.ProgramState == ProgramState.Playing) return;
  int coop = optList.FindIndex(o => o.GetType().Name == "ListableOption_Coop");
  optList.Insert(coop >= 0 ? coop + 1 : System.Math.Min(1, optList.Count), new ListableOption("RimCoop Link", LinkWindow.Open));
 }
}

[HarmonyPatch(typeof(Root), nameof(Root.Update))]
static class Pump {
 static void Postfix() => LinkMod.Instance.Update();
}
}
