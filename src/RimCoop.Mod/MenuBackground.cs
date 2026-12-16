using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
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
  var picture = ContentFinder<Texture2D>.Get(MenuPictures.Texture, false);
  if (picture != null) __instance.overrideBGImage = picture;
 }

 static void Finalizer(UI_BackgroundMain __instance, Texture2D? __state) => __instance.overrideBGImage = __state!;
}

/// <summary>RimCoop's pictures, and their place among the backgrounds in the game's own options.</summary>
static class MenuPictures {
 static readonly string[] Textures = { "RimCoop/MenuBackground", "RimCoop/MenuBackground2" };
 internal static int Chosen => Mathf.Clamp(RimCoopSettings.Current.menuPicture, 0, Textures.Length - 1);
 internal static string Texture => Textures[Chosen];
 static string Name(int n) => CoopUi.T("Settings.Picture" + (n + 1));

 static void Save() { try { RimCoopSettings.Current.Write(); } catch (Exception e) { Log.Warning("[RimCoop] Could not save the chosen background: " + e.Message); } }

 static void Game(ExpansionDef? expansion) {
  RimCoopSettings.Current.menuBackground = false;
  Save();
  if (expansion != null) Prefs.BackgroundImageExpansion = expansion;
  Prefs.RandomBackgroundImage = expansion == null;
  if (UIMenuBackgroundManager.background is UI_BackgroundMain background)
   background.overrideBGImage = (expansion ?? ModLister.AllExpansions.Where(e => e.Status == ExpansionStatus.Active).RandomElement()).BackgroundImage;
 }

 /// <summary>In place of the game's "background image" button: its list, with RimCoop's pictures first.</summary>
 static bool Button(Listing_Standard listing, string label, string button, float share, TextAnchor anchor, string tag, string tooltip, Texture2D icon) {
  bool ours = label == "SetBackgroundImage".Translate().ToString();
  if (ours && RimCoopSettings.Current.menuBackground) button = Name(Chosen);
  if (!listing.ButtonTextLabeledPct(label, button, share, anchor, tag, tooltip, icon)) return false;
  if (!ours) return true;
  var menu = new List<FloatMenuOption>();
  for (int i = 0; i < Textures.Length; i++) {
   int n = i;
   menu.Add(new FloatMenuOption(Name(n), () => { RimCoopSettings.Current.menuPicture = n; RimCoopSettings.Current.menuBackground = true; Save(); }));
  }
  menu.Add(new FloatMenuOption("Random".Translate(), () => Game(null)));
  foreach (var expansion in ModLister.AllExpansions.Where(e => e.Status != ExpansionStatus.NotInstalled)) {
   var chosen = expansion;
   menu.Add(new FloatMenuOption(expansion.label, () => Game(chosen), expansion.Icon, Color.white));
  }
  Find.WindowStack.Add(new FloatMenu(menu));
  return false;
 }

 [HarmonyPatch(typeof(Dialog_Options), "DoUIOptions")]
 static class Options {
  static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) {
   foreach (var instruction in code) {
    if (instruction.operand is MethodInfo method && method.DeclaringType == typeof(Listing_Standard) && method.Name == nameof(Listing_Standard.ButtonTextLabeledPct)) {
     instruction.opcode = OpCodes.Call;
     instruction.operand = AccessTools.Method(typeof(MenuPictures), nameof(Button));
    }
    yield return instruction;
   }
  }
 }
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
 static int drawn = -1;
 static bool failed;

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
  int chosen = MenuPictures.Chosen;
  if (drawn == chosen) return picture;
  var root = LoadedModManager.GetMod<CoopMod>()?.Content.RootDir;
  if (root == null) return null;
  drawn = chosen;
  if (picture != null) UnityEngine.Object.Destroy(picture);
  picture = null;
  // The first has its own copy for loading; the others are read from the file the menu shows.
  string file = chosen == 0 ? Path.Combine(root, "Backgrounds", "Loading.png") : Path.Combine(root, "Textures", MenuPictures.Texture + ".png");
  try {
   var loaded = new Texture2D(2, 2, TextureFormat.RGBA32, false);
   if (loaded.LoadImage(File.ReadAllBytes(file), true)) picture = loaded;
  } catch (Exception e) { Log.Warning("[RimCoop] The loading background could not be read: " + e.Message); }
  return picture;
 }
}
}
