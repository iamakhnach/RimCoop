using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// The way back to the game's own mod window, and the game's own "more actions" menu in the new one — with whatever
/// other mods add to it.
/// </summary>
internal static class ModClassic {
 internal static bool On => RimCoopSettings.Current.modClassic;

 internal static void Set(Page_ModsConfig page, bool classic) {
  RimCoopSettings.Current.modClassic = classic;
  try { RimCoopSettings.Current.Write(); } catch (Exception e) { Log.Warning("[RimCoop] Could not save the mod window settings: " + e.Message); }
  var size = page.InitialSize;
  page.windowRect = new Rect(Mathf.Floor((UI.screenWidth - size.x) / 2f), Mathf.Floor((UI.screenHeight - size.y) / 2f), size.x, size.y);
  AccessTools.Field(typeof(Page_ModsConfig), "modListsDirty")?.SetValue(page, true);
 }

 // ---- the game's "more actions" ----

 // The menu is built inside the game's panel, between its drawing calls, and other mods add their entries there.
 // So a copy of the game's method with their changes is run far off the screen, with that one button pressed.
 static bool copied;
 /// <summary>The copy carries RimCoop's own panel patches too, which stand aside while it runs.</summary>
 internal static bool Capturing { get; private set; }

 [HarmonyPatch(typeof(WidgetRow), nameof(WidgetRow.ButtonText))]
 static class Press {
  static bool Prefix(string label, ref bool __result) {
   if (!Capturing || label != "MoreActions".Translate().ToString()) return true;
   __result = true;
   return false;
  }
 }

 // The panel has its own folder button, so the game's entry for the same (Windows only) is left out of the menu.
 [HarmonyPatch(typeof(WindowStack), nameof(WindowStack.Add))]
 static class NoSecondFolder {
  static void Prefix(Window window) {
   if (!Capturing || !(window is FloatMenu menu) || !(Options?.GetValue(menu) is List<FloatMenuOption> options)) return;
   string folder = "ModFolder".Translate().ToString();
   options.RemoveAll(o => o.Label == folder);
   if (options.Count == 0) options.Add(Nothing());
  }
 }

 static readonly System.Reflection.FieldInfo? Options = AccessTools.Field(typeof(FloatMenu), "options");

 static FloatMenuOption Nothing() => new FloatMenuOption(CoopUi.T("ModList.NoActions"), null);

 [MethodImpl(MethodImplOptions.NoInlining)]
 static void GamePanel(Page_ModsConfig page, Rect r, ModMetaData mod) => throw new NotImplementedException("Replaced by the game's method.");

 internal static void MoreActions(Page_ModsConfig page, ModMetaData mod) {
  var font = Verse.Text.Font; var anchor = Verse.Text.Anchor; var color = GUI.color; bool wrap = Verse.Text.WordWrap;
  try {
   // Made at the first use, when every mod's changes to the panel are in place.
   if (!copied) {
    new Harmony("stickeers.rimcoop.modmenu").CreateReversePatcher(AccessTools.Method(typeof(Page_ModsConfig), "DoModInfo"),
     new HarmonyMethod(AccessTools.Method(typeof(ModClassic), nameof(GamePanel)))).Patch(HarmonyReversePatchType.Snapshot);
    copied = true;
   }
   Capturing = true;
   int windows = Find.WindowStack.Count;
   GamePanel(page, new Rect(-9000f, -9000f, 600f, 700f), mod);
   // The game shows no menu for a mod it has nothing for, as a local mod without settings or a website.
   if (Find.WindowStack.Count == windows)
    Find.WindowStack.Add(new FloatMenu(new List<FloatMenuOption> { Nothing() }));
  } catch (Exception e) {
   Log.Warning("[RimCoop] The game's menu of this mod could not be opened: " + e);
  } finally {
   Capturing = false;
   Verse.Text.Font = font; Verse.Text.Anchor = anchor; GUI.color = color; Verse.Text.WordWrap = wrap;
  }
 }
}
}
