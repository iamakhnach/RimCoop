using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>RimCoop's picture in the main menu, over whatever background the game's options choose. It is put in only
/// while the game draws, so with the setting off the game shows its own choice. Hovering a DLC icon still previews it.</summary>
[HarmonyPatch(typeof(UI_BackgroundMain), nameof(UI_BackgroundMain.BackgroundOnGUI))]
static class MenuBackgroundPatch {
 static void Prefix(UI_BackgroundMain __instance, out Texture2D? __state) {
  __state = __instance.overrideBGImage;
  if (!RimCoopSettings.Current.menuBackground) return;
  var picture = ContentFinder<Texture2D>.Get("RimCoop/MenuBackground", false);
  if (picture != null) __instance.overrideBGImage = picture;
 }

 static void Finalizer(UI_BackgroundMain __instance, Texture2D? __state) => __instance.overrideBGImage = __state!;
}
}
