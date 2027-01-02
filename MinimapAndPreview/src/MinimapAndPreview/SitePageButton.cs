using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace MinimapPreview {
/// <summary>The preview button of the starting site page of a new game (in a running game it is a world map button,
/// <see cref="MapRerollButtonPatch"/>). At the top of the screen, clear of the page's own buttons.</summary>
[HarmonyPatch(typeof(Page_SelectStartingSite), nameof(Page_SelectStartingSite.ExtraOnGUI))]
static class SitePageButtonPatch {
 static void Postfix() {
  var tile = Find.WorldInterface?.SelectedTile ?? PlanetTile.Invalid;
  var r = new Rect(UI.screenWidth / 2f - 110f, 10f, 220f, 34f);
  if (Widgets.ButtonText(r, Ui.T("SetupTilePreview"), active: tile.Valid) && tile.Valid) MapReroll.OpenPreview(tile);
  if (!tile.Valid) TooltipHandler.TipRegion(r, Ui.T("SetupTilePreviewNoTile"));
 }
}
}
