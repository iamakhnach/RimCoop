using System;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>RimCoop's menu picture replaces the classic background (Textures/UI/HeroArt/BGPlanet), but a game with
/// DLCs shows a DLC's own picture. So the classic one is chosen once; later the player's choice in the options stays.</summary>
[StaticConstructorOnStartup]
static class MenuBackground {
 static MenuBackground() {
  try {
   var settings = RimCoopSettings.Current;
   if (settings.menuBackgroundChosen) return;
   Prefs.BackgroundImageExpansion = ExpansionDefOf.Core;
   Prefs.Save();
   settings.menuBackgroundChosen = true;
   settings.Write();
  } catch (Exception e) { Log.Warning("[RimCoop] The menu background could not be chosen: " + e.Message); }
 }
}
}
