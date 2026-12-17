using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace ModWindowRedux {
/// <summary>Mod Window Redux: a new window for the game's Mods page. The window of RimCoop is the same one, so the two
/// do not run together: with RimCoop active this mod stays out of the way.</summary>
public sealed class ReduxMod : Mod {
 internal const string Id = "stickeers.modwindowredux";
 internal static bool Running;

 public ReduxMod(ModContentPack content) : base(content) {
  Config.Current = GetSettings<Config>();
  if (ModsConfig.IsActive("stickeers.rimcoop")) {
   Log.Warning("[Mod Window Redux] RimCoop is active: its mod window is the same one, so this mod does nothing. Turn one of them off.");
   return;
  }
  try { new Harmony(Id).PatchAll(typeof(ReduxMod).Assembly); Running = true; }
  catch (Exception e) { Log.Error("[Mod Window Redux] The patches could not be applied, the game's own window stays: " + e); }
 }

 public override string SettingsCategory() => "Mod Window Redux";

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
  list.End();
 }
}
}
