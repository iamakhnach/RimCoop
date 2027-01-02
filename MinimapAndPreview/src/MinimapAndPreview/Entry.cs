using System;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace MinimapPreview {
/// <summary>The mod's start. RimCoop has the same minimap and preview, so with RimCoop active this mod does nothing,
/// as Mod Window Redux does; RimCoop leaves both out when it compares the players' mods.</summary>
public sealed class Entry : Mod {
 const string Id = "stickeers.minimappreview";

 // With the Workshop copy of RimCoop beside a local one the game adds "_steam" to the id of one of them.
 internal static bool RimCoopActive => ModLister.GetActiveModWithIdentifier("stickeers.rimcoop", ignorePostfix: true) != null;

 public Entry(ModContentPack content) : base(content) {
  Config.Current = GetSettings<Config>();
  try {
   var harmony = new Harmony(Id);
   if (RimCoopActive) {
    // Only this: the game makes the world component by itself, and it must stay out of the save of a co-op game.
    harmony.CreateClassProcessor(typeof(KeepOutOfSavePatch)).Patch();
    Log.Message("[Minimap & Map Preview] RimCoop is active and has the same minimap and preview: this mod does nothing.");
   } else harmony.PatchAll(typeof(Entry).Assembly);
  }
  catch (Exception e) { Log.Error("[Minimap & Map Preview] The patches could not be applied: " + e); }
 }

 public override string SettingsCategory() => Ui.T("Name");

 public override void DoSettingsWindowContents(Rect rect) {
  var s = Config.Current;
  float y = rect.y;
  if (RimCoopActive) { Ui.Hint(new Rect(rect.x, y, rect.width, 60f), Ui.T("RimCoop")); return; }
  Widgets.CheckboxLabeled(new Rect(rect.x, y, 420f, 28f), Ui.T("Settings.ShowMiniMap"), ref s.showMiniMap);
  y += 34f;
  y += MiniMapSettingsWindow.ThemeSwitch(new Rect(rect.x, y, 420f, 30f)) + 4f;
  if (Widgets.ButtonText(new Rect(rect.x, y, 420f, 30f), Ui.T("MM.Open"))) Find.WindowStack.Add(new MiniMapSettingsWindow());
 }
}
}
