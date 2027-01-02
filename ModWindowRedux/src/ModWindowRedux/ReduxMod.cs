using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace ModWindowRedux {
/// <summary>Mod Window Redux: a new window for the game's Mods page and a new console. RimCoop has both, so the two
/// may both be switched on: with RimCoop active this mod does nothing.</summary>
public sealed class ReduxMod : Mod {
 internal const string Id = "stickeers.modwindowredux";
 internal static bool Running;

 // With the Workshop copy of RimCoop beside a local one the game adds "_steam" to the id of one of them.
 internal static bool RimCoopActive => ModLister.GetActiveModWithIdentifier("stickeers.rimcoop", ignorePostfix: true) != null;

 public ReduxMod(ModContentPack content) : base(content) {
  Config.Current = GetSettings<Config>();
  if (RimCoopActive) {
   Log.Message("[Mod Window Redux] RimCoop is active and has its own mod window and console: this mod does nothing.");
   return;
  }
  LogAutoOpen.Apply();
  try { new Harmony(Id).PatchAll(typeof(ReduxMod).Assembly); Running = true; }
  catch (Exception e) { Log.Error("[Mod Window Redux] The patches could not be applied, the game's own window stays: " + e); }
 }

 public override string SettingsCategory() => Ui.T("Name");

 public override void DoSettingsWindowContents(Rect rect) {
  var list = new Listing_Standard();
  list.Begin(rect);
  if (!Running) list.Label(Ui.T("Off"));
  var current = Config.Current;
  if (list.ButtonTextLabeled(Ui.T("Settings.Style"), ModClassic.StyleLabel(ModClassic.Style))) {
   var options = new List<FloatMenuOption>();
   for (int style = 0; style < 3; style++) { int chosen = style; options.Add(new FloatMenuOption(ModClassic.StyleLabel(style), () => ModClassic.SetStyle(chosen))); }
   Find.WindowStack.Add(new FloatMenu(options));
  }
  list.Label(Ui.T("Settings.StyleTip"));
  list.Gap(8f);
  list.CheckboxLabeled(Ui.T("Settings.Previews"), ref current.modPreviews, Ui.T("Settings.PreviewsTip"));
  list.CheckboxLabeled(Ui.T("Settings.Compact"), ref current.modCompact, Ui.T("Settings.CompactTip"));
  list.Gap(8f);
  list.CheckboxLabeled(Ui.T("Settings.Console"), ref current.prettyConsole, Ui.T("Settings.ConsoleTip"));
  if (current.prettyConsole && list.ButtonTextLabeled(Ui.T("Settings.ConsoleTheme"), Ui.T("Log.Theme." + LogConsole.Themes[Mathf.Clamp(current.consoleTheme, 0, 1)]))) {
   var options = new List<FloatMenuOption>();
   for (int theme = 0; theme < LogConsole.Themes.Length; theme++) { int chosen = theme; options.Add(new FloatMenuOption(Ui.T("Log.Theme." + LogConsole.Themes[chosen]), () => current.consoleTheme = chosen)); }
   Find.WindowStack.Add(new FloatMenu(options));
  }
  list.End();
 }
}
}
