using System;
using System.IO;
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
  if (!RimCoopSettings.Current.menuBackground || LoadingBackgroundPatch.Drawing) return;
  var picture = ContentFinder<Texture2D>.Get("RimCoop/MenuBackground", false);
  if (picture != null) __instance.overrideBGImage = picture;
 }

 static void Finalizer(UI_BackgroundMain __instance, Texture2D? __state) => __instance.overrideBGImage = __state!;
}

/// <summary>RimCoop's own loading screen in place of the game's boxes (<see cref="LoadingPanel"/>), over RimCoop's picture.
/// Not drawn while the game starts (<see cref="LoadingPanel.StartupDone"/>): the game's own screen stays there. If the panel
/// cannot be drawn, the game's own is.</summary>
[PatchEarly]
[HarmonyPatch(typeof(LongEventHandler), nameof(LongEventHandler.LongEventsOnGUI))]
[StaticConstructorOnStartup]
static class LoadingBackgroundPatch {
 internal static bool Drawing;
 static Texture2D? picture;
 static bool tried, failed;

 static bool Prefix() {
  if (failed || !RimCoopSettings.Current.menuBackground || !LoadingPanel.Usable || !LoadingPanel.StartupDone || !LoadingPanel.HasEvent || LoadingPanel.Hidden) return true;
  // While the data is loaded again there is no language yet, and the panel's words would only fill the log.
  if (LanguageDatabase.activeLanguage == null) return true;
  try { LoadingPanel.Draw(); return false; }
  catch (Exception e) {
   failed = true;
   Log.Warning("[RimCoop] The loading screen could not be drawn, the game's own is used: " + e);
   return true;
  }
 }

 /// <summary>The menu's background under RimCoop's picture (the game's own drawing of it).</summary>
 internal static void DrawBackground() {
  var texture = Picture();
  // The game makes it at the first loading box; made here so the first frame has the picture too.
  UIMenuBackgroundManager.background ??= new UI_BackgroundMain();
  if (UIMenuBackgroundManager.background is not UI_BackgroundMain background) return;
  var before = background.overrideBGImage;
  if (texture != null) background.overrideBGImage = texture;
  Drawing = true;
  try { background.BackgroundOnGUI(); }
  finally { background.overrideBGImage = before; Drawing = false; }
 }

 static Texture2D? Picture() {
  if (tried) return picture;
  var root = LoadedModManager.GetMod<CoopMod>()?.Content.RootDir;
  if (root == null) return null;
  tried = true;
  try {
   var loaded = new Texture2D(2, 2, TextureFormat.RGBA32, false);
   if (loaded.LoadImage(File.ReadAllBytes(Path.Combine(root, "Backgrounds", "Loading.png")), true)) picture = loaded;
  } catch (Exception e) { Log.Warning("[RimCoop] The loading background could not be read: " + e.Message); }
  return picture;
 }
}
}
