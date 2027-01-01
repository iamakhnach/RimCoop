using System;
using System.Collections.Generic;
using RimCoop.Core;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>The mod's page of the game's settings: every personal and host setting in one scrolling list of sections.</summary>
internal static class SettingsPanel {
 static Vector2 scroll;
 static float height = 400f;
 static int tab;
 static readonly Dictionary<string, float> cards = new Dictionary<string, float>();
 static float cardTop, cardWidth;

 static string T(string key) => CoopUi.T(key);

 // A card's frame uses the height measured in the previous frame.
 static void Begin(ref float y, string key) {
  cardTop = y;
  if (cards.TryGetValue(key, out float h)) CoopUi.Panel(new Rect(0f, y, cardWidth, h));
  CoopUi.CardTitle(new Rect(0f, y, cardWidth, 0f), T(key));
  y += CoopUi.CardHead + 8f;
 }

 static void End(ref float y, string key) {
  y += 4f;
  cards[key] = y - cardTop;
  y += 10f;
 }

 static void Check(Rect r, ref float y, string label, string tip, ref bool value) {
  Text.Font = GameFont.Small;
  var row = new Rect(r.x, y, r.width, 28f);
  Widgets.DrawHighlightIfMouseover(row);
  Widgets.CheckboxLabeled(row, T(label), ref value);
  y += 30f;
  if (tip.Length > 0) y += CoopUi.Hint(new Rect(r.x, y, r.width - 40f, 120f), T(tip)) + 10f;
 }

 /// <summary>A name on the left and a button that opens the choices on the right.</summary>
 static void Choice(Rect r, ref float y, string label, string value, Func<List<FloatMenuOption>> options) {
  Widgets.Label(new Rect(r.x, y + 3f, r.width * 0.4f, 24f), T(label));
  if (Widgets.ButtonText(new Rect(r.x + r.width * 0.4f, y, r.width * 0.6f, 28f), value)) Find.WindowStack.Add(new FloatMenu(options()));
  y += 34f;
 }

 internal static void Draw(Rect rect) {
  var settings = RimCoopSettings.Current;
  var labels = new[] { T("Settings.Player"), T("Settings.Game"), T("Settings.Host"), T("Settings.Cheats") };
  int clicked = CoopUi.Tabs(new Rect(rect.x, rect.y, rect.width, 34f), labels, tab);
  if (clicked >= 0) { tab = clicked; scroll = Vector2.zero; height = 0f; GUI.FocusControl(null); }

  // The dialog's own "Close" is drawn here instead, in one row with the other two buttons and the same size.
  var dialog = Find.WindowStack.currentlyDrawnWindow as Dialog_ModSettings;
  if (dialog != null && dialog.doCloseButton) dialog.doCloseButton = false;
  if (dialog != null && !dialog.doCloseButton && !ModSettingsWindows.DrawingVanilla) rect.height += Window.CloseButSize.y;
  const float footer = 38f;
  var outer = new Rect(rect.x, rect.y + 44f, rect.width, rect.height - 44f - footer - 10f);
  var view = new Rect(0f, 0f, outer.width - (height > outer.height ? 16f : 0f), Math.Max(height, outer.height));
  Widgets.BeginScrollView(outer, ref scroll, view);
  cardWidth = view.width;
  var r = new Rect(CoopUi.CardPad, 0f, view.width - 2f * CoopUi.CardPad, 0f);
  float y = 0f;

  if (tab == 0) {
   Begin(ref y, "Settings.Player");
   Widgets.Label(new Rect(r.x, y + 3f, r.width * 0.4f, 24f), T("SettingsName"));
   settings.playerName = RosterWire.CleanName(Widgets.TextField(new Rect(r.x + r.width * 0.4f, y, r.width * 0.6f, 28f), settings.playerName));
   y += 32f;
   y += CoopUi.Hint(new Rect(r.x + r.width * 0.4f, y, r.width * 0.6f, 60f), CoopUi.T("SettingsNameHint", Session.PlayerName)) + 10f;
   Check(r, ref y, "JoinRememberHosts", "JoinRememberHostsTip", ref settings.rememberHosts);
   End(ref y, "Settings.Player");

   Begin(ref y, "Settings.Screen");
   Check(r, ref y, "Settings.ShowCursors", "Settings.ShowCursorsTip", ref settings.showCursors);
   Check(r, ref y, "Settings.ShowStrip", "Settings.ShowStripTip", ref settings.showPlayerStrip);
   Check(r, ref y, "Settings.ShowMiniMap", "Settings.ShowMiniMapTip", ref settings.showMiniMap);
   y += MiniMapSettingsWindow.ThemeSwitch(new Rect(r.x, y, r.width, 30f)) + 4f;
   if (Widgets.ButtonText(new Rect(r.x, y, r.width, 30f), T("MM.Open"))) Find.WindowStack.Add(new MiniMapSettingsWindow());
   y += 40f;
   BatteryCharge.Refresh();
   if (BatteryCharge.Present) Check(r, ref y, "Settings.ShowBatteryCharge", "Settings.ShowBatteryChargeTip", ref settings.showBatteryCharge);
   Check(r, ref y, "Settings.MenuBackground", "Settings.MenuBackgroundTip", ref settings.menuBackground);
   Check(r, ref y, "Settings.PrettyConsole", "Settings.PrettyConsoleTip", ref settings.prettyConsole);
   if (settings.prettyConsole) Choice(r, ref y, "Settings.ConsoleTheme", T("Log.Theme." + LogConsole.Themes[Mathf.Clamp(settings.consoleTheme, 0, 1)]), () => {
    var options = new List<FloatMenuOption>();
    for (int theme = 0; theme < LogConsole.Themes.Length; theme++) { int chosen = theme; options.Add(new FloatMenuOption(T("Log.Theme." + LogConsole.Themes[chosen]), () => settings.consoleTheme = chosen)); }
    return options;
   });
   Choice(r, ref y, "Settings.ModStyle", ModClassic.StyleLabel(ModClassic.Style), () => {
    var options = new List<FloatMenuOption>();
    for (int style = 0; style < 4; style++) { int chosen = style; options.Add(new FloatMenuOption(ModClassic.StyleLabel(style), () => ModClassic.SetStyle(chosen))); }
    return options;
   });
   y += CoopUi.Hint(new Rect(r.x, y, r.width, 80f), T("Settings.ModStyleTip")) + 6f;
   End(ref y, "Settings.Screen");
  } else if (tab == 1) {
   Begin(ref y, "Settings.Game");
   Check(r, ref y, "PauseForDecisions", "PauseForDecisionsTip", ref settings.pauseForDecisions);
   Check(r, ref y, "SaveForEveryone", "SaveForEveryoneTip", ref settings.saveForEveryone);
   if (ModHooks.EditorPresent?.Invoke() == true) Check(r, ref y, "Edit.Setting", "Edit.SettingTip", ref settings.guestEditors);
   Check(r, ref y, "Settings.DesyncLogs", "Settings.DesyncLogsTip", ref settings.desyncLogs);
   Check(r, ref y, "Settings.SilentRepair", "Settings.SilentRepairTip", ref settings.silentRepair);
   settings.frameTickBudgetMs = Widgets.HorizontalSlider(new Rect(r.x, y, r.width, 28f), settings.frameTickBudgetMs, 6f, 16f,
    label: CoopUi.T("Lockstep.FrameBudget", settings.frameTickBudgetMs.ToString("F0")), roundTo: 1f);
   y += 38f;
   End(ref y, "Settings.Game");
  } else if (tab == 2) {
   y += CoopUi.Hint(new Rect(r.x, y, r.width, 60f), T("Settings.HostNote")) + 8f;
   Begin(ref y, "Host.Ways");
   Check(r, ref y, "Host.ViaSteam", "", ref settings.allowSteam);
   if (settings.allowSteam) Choice(r, ref y, "Settings.SteamVisibility", CoopMenuWindow.VisibilityLabel(settings.steamVisibility), () => {
    var options = new List<FloatMenuOption>();
    foreach (int v in new[] { SteamTransport.VisibleJoin, SteamTransport.VisibleAsk, SteamTransport.InviteOnly }) {
     int chosen = v;
     options.Add(new FloatMenuOption(CoopMenuWindow.VisibilityLabel(v), () => { settings.steamVisibility = chosen; if (chosen == SteamTransport.VisibleAsk) settings.askNewGuests = true; }));
    }
    return options;
   });
   Check(r, ref y, "Host.ViaIp", "", ref settings.allowIp);
   if (!settings.allowSteam && !settings.allowIp) settings.allowIp = true;   // at least one way stays on
   End(ref y, "Host.Ways");

   Begin(ref y, "Host.Admission");
   Check(r, ref y, "Host.AutoKnown", "", ref settings.autoAdmitKnown);
   Check(r, ref y, "Host.AskNew", "Host.AskNewHint", ref settings.askNewGuests);
   Check(r, ref y, "Host.HideSetup", "Host.HideSetupHint", ref settings.hideSetup);
   End(ref y, "Host.Admission");
  } else {
   Begin(ref y, "Settings.Cheats");
   bool cheats = settings.cheats;
   Check(r, ref y, "Cheats", "CheatsTip", ref cheats);
   if (cheats != settings.cheats) DevTools.SetCheats(cheats);
  if (cheats) Check(r, ref y, "Dev.Panel", "Dev.PanelTip", ref settings.devPanel);
   Choice(r, ref y, "Settings.DevAccess", DevTools.AccessLabel(settings.devTools), () => {
    var options = new List<FloatMenuOption>();
    foreach (int v in new[] { DevTools.Off, DevTools.HostOnly, DevTools.Everyone }) {
     int chosen = v;
     options.Add(new FloatMenuOption(DevTools.AccessLabel(v), () => settings.devTools = chosen));
    }
    return options;
   });
   y += CoopUi.Hint(new Rect(r.x, y, r.width, 80f), T("Settings.DevAccessTip")) + 6f;
   End(ref y, "Settings.Cheats");
  }
  height = y;
  Widgets.EndScrollView();

  float bottom = rect.yMax - footer, w = (rect.width - 30f) / 4f;
  if (Widgets.ButtonText(new Rect(rect.x, bottom, w, footer), T("OpenCoop"))) Find.WindowStack.Add(new CoopMenuWindow());
  if (Widgets.ButtonText(new Rect(rect.x + w + 10f, bottom, w, footer), T("Guide.Open"))) WelcomeWindow.Open();
  var logs = new Rect(rect.x + 2f * (w + 10f), bottom, w, footer);
  TooltipHandler.TipRegion(logs, T("OpenLogsTip"));
  if (Widgets.ButtonText(logs, T("OpenLogs"))) CoopLog.OpenFolder();
  if (dialog != null && Widgets.ButtonText(new Rect(rect.xMax - w, bottom, w, footer), "CloseButton".Translate())) dialog.Close();
  Text.Font = GameFont.Tiny; Text.Anchor = TextAnchor.MiddleRight; GUI.color = CoopUi.Subtle;
  Widgets.Label(new Rect(rect.xMax - 240f, rect.y - 34f, 210f, 24f), CoopUi.T("Settings.Version", Core.Wire.Version));
  GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft; Text.Font = GameFont.Small;
 }
}
}
