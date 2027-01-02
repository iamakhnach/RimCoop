using System;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace MinimapPreview {
/// <summary>
/// The mod's start. RimCoop has the same minimap and preview, so beside it this mod steps back: the tile preview
/// is left to RimCoop altogether, and the minimap here shows only while no co-op session runs (RimCoop draws its
/// own only during one, so single player would otherwise have none).
/// </summary>
public sealed class Entry : Mod {
 const string Id = "stickeers.minimappreview";
 static bool rimCoop;
 static Func<bool>? session;

 /// <summary>True while a RimCoop session owns the screen. Also true if RimCoop is there but cannot be asked.</summary>
 internal static bool CoopRunning => rimCoop && (session == null || session());

 // With the Workshop copy of RimCoop beside a local one the game adds "_steam" to the id of one of them.
 static bool RimCoopActive => ModLister.GetActiveModWithIdentifier("stickeers.rimcoop", ignorePostfix: true) != null;

 public Entry(ModContentPack content) : base(content) {
  Config.Current = GetSettings<Config>();
  rimCoop = RimCoopActive;
  try {
   var harmony = new Harmony(Id);
   Type[] patches = { typeof(MiniMapWheelPatch), typeof(MiniMapUpdatePatch), typeof(MiniMapOverlayPatch), typeof(PingDrawPatch), typeof(PingClickPatch), typeof(ReleasePatch) };
   if (rimCoop) {
    // Types of another mod are all loaded by now, whatever the load order.
    var getter = AccessTools.TypeByName("RimCoop.CoopChat") is Type chat ? AccessTools.PropertyGetter(chat, "Active") : null;
    if (getter != null) session = AccessTools.MethodDelegate<Func<bool>>(getter);
    else Log.Warning("[Minimap & Map Preview] This RimCoop version cannot be asked about its session: the minimap stays off.");
    foreach (var type in patches) harmony.CreateClassProcessor(type).Patch();
    Log.Message("[Minimap & Map Preview] RimCoop is active: it provides the tile preview, and the minimap here is for single player.");
   } else harmony.PatchAll(typeof(Entry).Assembly);
  }
  catch (Exception e) { Log.Error("[Minimap & Map Preview] The patches could not be applied: " + e); }
 }

 public override string SettingsCategory() => Ui.T("Name");

 public override void DoSettingsWindowContents(Rect rect) {
  var s = Config.Current;
  float y = rect.y;
  if (rimCoop) y += Ui.Hint(new Rect(rect.x, y, rect.width, 60f), Ui.T("RimCoop")) + 10f;
  Widgets.CheckboxLabeled(new Rect(rect.x, y, 420f, 28f), Ui.T("Settings.ShowMiniMap"), ref s.showMiniMap);
  y += 34f;
  y += MiniMapSettingsWindow.ThemeSwitch(new Rect(rect.x, y, 420f, 30f)) + 4f;
  if (Widgets.ButtonText(new Rect(rect.x, y, 420f, 30f), Ui.T("MM.Open"))) Find.WindowStack.Add(new MiniMapSettingsWindow());
 }
}
}
