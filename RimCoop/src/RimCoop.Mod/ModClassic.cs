using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace RimCoop {
/// <summary>
/// The way back to the game's own mod window, and the game's own "more actions" menu in the new one — with whatever
/// other mods add to it.
/// </summary>
internal static class ModClassic {
 internal static bool On => RimCoopSettings.Current.modClassic;

 /// <summary>The design of the mod window: 0 RimCoop's square (the default), 1 RimCoop's rounded, 2 the classic one,
 /// 3 the game's own window without RimCoop's.</summary>
 internal static int Style => On ? 3 : RimCoopSettings.Current.modOurClassic ? 2 : ModTheme.Round ? 1 : 0;

 /// <summary>Chooses the design; an open mod window changes at once.</summary>
 internal static void SetStyle(int style) {
  var settings = RimCoopSettings.Current;
  if (style != 3) { settings.modRound = style == 1; settings.modOurClassic = style == 2; }
  if (Find.WindowStack?.WindowOfType<Page_ModsConfig>() is Page_ModsConfig page && (style == 3) != On) { Set(page, style == 3); return; }
  settings.modClassic = style == 3;
  try { settings.Write(); } catch (Exception e) { Log.Warning("[RimCoop] Could not save the mod window settings: " + e.Message); }
 }

 internal static string StyleLabel(int style) => CoopUi.T("ModList.Style." + style);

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

 // What the panel already has as a button is left out of the menu. A menu left with one entry is not needed: the
 // panel shows that entry as its button (Known), found by running the copy unseen (Peek).
 [HarmonyPatch(typeof(WindowStack), nameof(WindowStack.Add))]
 static class Menu {
  static bool Prefix(Window window) {
   if (!Capturing || !(window is FloatMenu menu) || !(Options?.GetValue(menu) is List<FloatMenuOption> options)) return true;
   var shown = new List<string> { "ModFolder".Translate(), "WorkshopPage".Translate(), "Unsubscribe".Translate() };
   if (websiteShown) shown.Add("ModWebsite".Translate());
   options.RemoveAll(o => shown.Contains(o.Label));
   captured = options.ToList();
   if (peeking) return false;
   if (options.Count == 0) options.Add(Nothing());
   return true;
  }
 }

 [HarmonyPatch(typeof(SoundStarter), nameof(SoundStarter.PlayOneShotOnCamera))]
 static class Silent {
  static bool Prefix() => !peeking;
 }

 static readonly System.Reflection.FieldInfo? Options = AccessTools.Field(typeof(FloatMenu), "options");

 static FloatMenuOption Nothing() => new FloatMenuOption(CoopUi.T("ModList.NoActions"), null);

 static bool peeking, websiteShown, peekFailed;
 static List<FloatMenuOption>? captured, known;
 static ModMetaData? knownMod;
 static float knownAt;

 /// <summary>The menu's entries for this mod as last seen, or null while they are not known.</summary>
 internal static List<FloatMenuOption>? Known(ModMetaData mod) => knownMod == mod ? known : null;

 /// <summary>Looks what the menu holds, at most once a second. Call after the panel's own buttons are drawn.</summary>
 internal static void Peek(Page_ModsConfig page, ModMetaData mod, bool hasWebsite) {
  if (peekFailed || Event.current.type != EventType.Repaint) return;
  if (knownMod == mod && Time.realtimeSinceStartup - knownAt < 1f) return;
  peeking = true;
  try { known = Run(page, mod, hasWebsite); }
  finally { peeking = false; }
  peekFailed = known == null;
  knownMod = mod; knownAt = Time.realtimeSinceStartup;
 }

 static bool IsLink(string? url) => url != null && (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase));

 [MethodImpl(MethodImplOptions.NoInlining)]
 static void GamePanel(Page_ModsConfig page, Rect r, ModMetaData mod) => throw new NotImplementedException("Replaced by the game's method.");

 internal static void MoreActions(Page_ModsConfig page, ModMetaData mod, bool hasWebsite) {
  // The game shows no menu for a mod it has nothing for, as a local mod without settings or a website.
  if (Run(page, mod, hasWebsite) is { Count: 0 } && Find.WindowStack.WindowOfType<FloatMenu>() == null)
   Find.WindowStack.Add(new FloatMenu(new List<FloatMenuOption> { Nothing() }));
 }

 static List<FloatMenuOption>? Run(Page_ModsConfig page, ModMetaData mod, bool hasWebsite) {
  var font = Verse.Text.Font; var anchor = Verse.Text.Anchor; var color = GUI.color; bool wrap = Verse.Text.WordWrap;
  try {
   // Made at the first use, when every mod's changes to the panel are in place.
   if (!copied) {
    new Harmony("stickeers.rimcoop.modmenu").CreateReversePatcher(AccessTools.Method(typeof(Page_ModsConfig), "DoModInfo"),
     new HarmonyMethod(AccessTools.Method(typeof(ModClassic), nameof(GamePanel)))).Patch(HarmonyReversePatchType.Snapshot);
    copied = true;
   }
   // A website that is no link (an About.xml with "none" there) leads nowhere: left out as the shown one is.
   Capturing = true; websiteShown = hasWebsite || !IsLink(mod.Url); captured = null;
   GamePanel(page, new Rect(-9000f, -9000f, 600f, 700f), mod);
   return captured ?? new List<FloatMenuOption>();
  } catch (Exception e) {
   Log.Warning("[RimCoop] The game's menu of this mod could not be opened: " + e);
   return null;
  } finally {
   Capturing = false;
   Verse.Text.Font = font; Verse.Text.Anchor = anchor; GUI.color = color; Verse.Text.WordWrap = wrap;
  }
 }
}
}
