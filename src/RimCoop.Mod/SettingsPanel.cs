using System;
using System.Collections.Generic;
using RimCoop.Core;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>The mod's page of the game's settings: every personal and host setting in one scrolling list of sections.</summary>
internal static class SettingsPanel {
 static Vector2 scroll;
 static float height = 900f;
 static readonly Color Accent = new Color(0.55f, 0.8f, 1f);

 static string T(string key) => CoopUi.T(key);

 static void Section(Rect r, ref float y, string key) {
  y += 6f;
  GUI.color = Accent;
  Text.Font = GameFont.Medium;
  Widgets.Label(new Rect(r.x, y, r.width, 30f), T(key));
  Text.Font = GameFont.Small;
  GUI.color = Color.white;
  y += 32f;
  Widgets.DrawLineHorizontal(r.x, y - 2f, r.width, Widgets.SeparatorLineColor);
  y += 6f;
 }

 static void Check(Rect r, ref float y, string label, string tip, ref bool value) {
  Text.Font = GameFont.Small;
  Widgets.CheckboxLabeled(new Rect(r.x, y, r.width, 28f), T(label), ref value, placeCheckboxNearText: true);
  y += 30f;
  if (tip.Length > 0) y += CoopUi.Hint(new Rect(r.x + 28f, y, r.width - 28f, 80f), T(tip)) + 10f;
 }

 internal static void Draw(Rect rect) {
  var settings = RimCoopSettings.Current;
  var outer = new Rect(rect.x, rect.y, rect.width, rect.height);
  var view = new Rect(0f, 0f, outer.width - 18f, Math.Max(height, outer.height));
  Widgets.BeginScrollView(outer, ref scroll, view);
  var r = new Rect(0f, 0f, Math.Min(view.width, 680f), 0f);
  float y = 0f;
  y += CoopUi.Hint(new Rect(0f, y, r.width, 40f), T("SettingsIntro")) + 8f;

  Section(r, ref y, "Settings.Player");
  Widgets.Label(new Rect(0f, y + 3f, 220f, 24f), T("SettingsName"));
  settings.playerName = RosterWire.CleanName(Widgets.TextField(new Rect(230f, y, r.width - 230f, 28f), settings.playerName));
  y += 32f;
  y += CoopUi.Hint(new Rect(230f, y, r.width - 230f, 40f), CoopUi.T("SettingsNameHint", Session.PlayerName)) + 10f;
  Check(r, ref y, "JoinRememberHosts", "JoinRememberHostsTip", ref settings.rememberHosts);

  Section(r, ref y, "Settings.Screen");
  Check(r, ref y, "Settings.ShowCursors", "Settings.ShowCursorsTip", ref settings.showCursors);
  Check(r, ref y, "Settings.ShowStrip", "Settings.ShowStripTip", ref settings.showPlayerStrip);
  Check(r, ref y, "Settings.ShowBatteryCharge", "Settings.ShowBatteryChargeTip", ref settings.showBatteryCharge);

  Section(r, ref y, "Settings.Game");
  Check(r, ref y, "PauseForDecisions", "PauseForDecisionsTip", ref settings.pauseForDecisions);
  Check(r, ref y, "SaveForEveryone", "SaveForEveryoneTip", ref settings.saveForEveryone);
  Check(r, ref y, "Settings.DesyncLogs", "Settings.DesyncLogsTip", ref settings.desyncLogs);
  var frameBudget = new Rect(r.x, y, r.width, 28f);
  settings.frameTickBudgetMs = Widgets.HorizontalSlider(frameBudget, settings.frameTickBudgetMs, 6f, 16f,
   label: CoopUi.T("Lockstep.FrameBudget", settings.frameTickBudgetMs.ToString("F0")), roundTo: 1f);
  y += 38f;

  Section(r, ref y, "Settings.Host");
  y += CoopUi.Hint(new Rect(0f, y, r.width, 40f), T("Settings.HostNote")) + 8f;
  Check(r, ref y, "Host.ViaSteam", "", ref settings.allowSteam);
  if (settings.allowSteam) {
   Widgets.Label(new Rect(28f, y + 3f, 180f, 24f), T("Settings.SteamVisibility"));
   if (Widgets.ButtonText(new Rect(210f, y, r.width - 210f, 28f), CoopMenuWindow.VisibilityLabel(settings.steamVisibility))) {
    var options = new List<FloatMenuOption>();
    foreach (int v in new[] { SteamTransport.VisibleJoin, SteamTransport.VisibleAsk, SteamTransport.InviteOnly }) {
     int chosen = v;
     options.Add(new FloatMenuOption(CoopMenuWindow.VisibilityLabel(v), () => { settings.steamVisibility = chosen; if (chosen == SteamTransport.VisibleAsk) settings.askNewGuests = true; }));
    }
    Find.WindowStack.Add(new FloatMenu(options));
   }
   y += 34f;
  }
  Check(r, ref y, "Host.ViaIp", "", ref settings.allowIp);
  if (!settings.allowSteam && !settings.allowIp) settings.allowIp = true;   // at least one way stays on
  Check(r, ref y, "Host.AutoKnown", "", ref settings.autoAdmitKnown);
  Check(r, ref y, "Host.AskNew", "Host.AskNewHint", ref settings.askNewGuests);
  Check(r, ref y, "Host.HideSetup", "Host.HideSetupHint", ref settings.hideSetup);

  Section(r, ref y, "Settings.Cheats");
  bool cheats = settings.cheats;
  Check(r, ref y, "Cheats", "CheatsTip", ref cheats);
  if (cheats != settings.cheats) DevTools.SetCheats(cheats);
  Widgets.Label(new Rect(0f, y + 3f, 220f, 24f), T("Settings.DevAccess"));
  if (Widgets.ButtonText(new Rect(230f, y, r.width - 230f, 28f), DevTools.AccessLabel(settings.devTools))) {
   var options = new List<FloatMenuOption>();
   foreach (int v in new[] { DevTools.Off, DevTools.HostOnly, DevTools.Everyone }) {
    int chosen = v;
    options.Add(new FloatMenuOption(DevTools.AccessLabel(v), () => settings.devTools = chosen));
   }
   Find.WindowStack.Add(new FloatMenu(options));
  }
  y += 34f;
  y += CoopUi.Hint(new Rect(0f, y, r.width, 40f), T("Settings.DevAccessTip")) + 10f;

  Section(r, ref y, "Settings.Tools");
  if (Widgets.ButtonText(new Rect(0f, y, 300f, 36f), T("OpenCoop"))) Find.WindowStack.Add(new CoopMenuWindow());
  if (Widgets.ButtonText(new Rect(310f, y, 300f, 36f), T("OpenLogs"))) CoopLog.OpenFolder();
  y += 42f;
  y += CoopUi.Hint(new Rect(0f, y, r.width, 60f), T("OpenLogsTip")) + 10f;
  Text.Font = GameFont.Tiny;
  GUI.color = Widgets.SeparatorLabelColor;
  Widgets.Label(new Rect(0f, y, r.width, 20f), CoopUi.T("Settings.Version", Core.Wire.Version));
  GUI.color = Color.white;
  Text.Font = GameFont.Small;
  y += 28f;
  height = y;
  Widgets.EndScrollView();
 }
}
}
