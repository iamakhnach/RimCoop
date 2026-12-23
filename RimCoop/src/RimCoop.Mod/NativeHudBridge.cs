using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using UnityEngine;
using Verse;
using static RimCoop.CoopUi;

namespace RimCoop {
/// <summary>
/// In the shared colony the game's own interface is used for everything. The mod adds one tab to the
/// bottom bar, "Co-op" (Mod/Defs/MainButtonDefs.xml), shown only during a session, with a coloured dot:
/// green when everyone plays the same game, yellow while it is held, red when the connection is lost.
/// </summary>
public sealed class MainButtonWorker_Coop : MainButtonWorker_ToggleTab {
 public override bool Visible => base.Visible && Current.ProgramState == ProgramState.Playing && (Session.Hosting || Session.Connected);
 public override void DoButton(Rect rect) {
  base.DoButton(rect);
  var (text, color) = StageText();
  GUI.color = color;
  GUI.DrawTexture(new Rect(rect.x + 7f, rect.y + rect.height / 2f - 4f, 8f, 8f), BaseContent.WhiteTex);
  GUI.color = Color.white;
  TooltipHandler.TipRegion(rect, text + "\n" + T("PlayersCount", Math.Max(1, Session.Players.Count)));
 }
}

/// <summary>The co-op tab: who is playing, the invitation, what guests may do, and leaving.</summary>
public sealed class MainTabWindow_Coop : MainTabWindow {
 const float PlayerRowH = 47f, SectionHead = 24f, StatsH = 54f;
 Vector2 scroll;

 static float PlayersHeight => SectionHead + 2f * Gap + Math.Max(1, Session.Players.Count) * PlayerRowH;
 static float InviteHeight => SectionHead + 2f * Gap + 34f + 30f + 6f + 34f;
 static float RightsHeight => SectionHead + 2f * Gap + 5 * 30f;
 static float TipsHeight => SectionHead + 2f * Gap + 108f;
 static float ButtonsHeight => ButtonHeight * 2f + 8f;

 public override Vector2 RequestedTabSize {
  get {
   float h = 2f * Margin + 40f + 22f + StatsH + 10f + PlayersHeight + 12f + (Session.Hosting ? InviteHeight + 12f + RightsHeight : TipsHeight) + 16f + ButtonsHeight;
   return new Vector2(480f, Math.Min(h, UI.screenHeight - 35f - 40f));
  }
 }
 public override MainTabWindowAnchor Anchor => MainTabWindowAnchor.Right;

 internal static MainButtonDef? Def => DefDatabase<MainButtonDef>.GetNamedSilentFail("RimCoop_Coop");
 /// <summary>Opens the tab (after hosting a loaded colony, and in QA).</summary>
 internal static void Open() { var def = Def; if (def != null && Find.MainTabsRoot.OpenTab != def) Find.MainTabsRoot.SetCurrentTab(def, false); }

 public override void DoWindowContents(Rect rect) {
  if (!Session.Hosting && !Session.Connected) { Close(); return; }
  float y = rect.y;
  // Title on the left, the state as a badge on the right.
  Text.Font = GameFont.Medium;
  string title = T("SessionTitle");
  float titleW = Text.CalcSize(title).x + 12f;
  Widgets.Label(new Rect(rect.x, y, titleW, 34f), title);
  Text.Font = GameFont.Small;
  var (text, color) = StageText();
  StatusBadge(new Rect(rect.x + titleW, y + 4f, rect.width - titleW, 26f), text, color);
  y += 40f;
  GUI.color = Subtle;
  Text.Font = GameFont.Tiny;
  string who = Session.Hosting ? T("SessionYouHost") : T("SessionYouGuest", Session.Players.FirstOrDefault(p => p.Host)?.Name ?? T("RoleHost"));
  Widgets.Label(new Rect(rect.x, y, rect.width, 18f), who.Truncate(rect.width));
  Text.Font = GameFont.Small; GUI.color = Color.white;
  y += 22f;
  Stats(new Rect(rect.x, y, rect.width, StatsH));
  y += StatsH + 10f;

  // The sections scroll when the screen is too low for all of them.
  float by = rect.yMax - ButtonsHeight;
  var area = new Rect(rect.x, y, rect.width, by - 10f - y);
  float contentH = PlayersHeight + 12f + (Session.Hosting ? InviteHeight + 12f + RightsHeight : TipsHeight);
  bool scrolls = contentH > area.height;
  float x0 = area.x, w0 = area.width;
  if (scrolls) { Widgets.BeginScrollView(area, ref scroll, new Rect(0f, 0f, area.width - 16f, contentH)); x0 = 0f; w0 = area.width - 16f; y = 0f; }
  var players = Session.Players;
  var list = Section(new Rect(x0, y, w0, PlayersHeight), T("Players", players.Count));
  for (int i = 0; i < players.Count; i++) Player(new Rect(list.x, list.y + i * PlayerRowH, list.width, PlayerRowH), players[i], i);
  y += PlayersHeight + 12f;

  if (Session.Hosting) {
   var invite = Section(new Rect(x0, y, w0, InviteHeight), T("InviteFriends"));
   string ip = Session.LocalAddresses().FirstOrDefault() ?? "—";
   CopyRow(new Rect(invite.x, invite.y, invite.width, 34f), T("Address"), ip + ":" + Session.HostPort, big: true);
   CopyRow(new Rect(invite.x, invite.y + 36f, invite.width, 30f), T("RoomCode"), Session.HostCode, big: true);
   if (PrimaryButton(new Rect(invite.x, invite.yMax - 32f, invite.width, 32f), T("CopyInvite"))) {
    string inviteText = T("InviteText", ip, Session.HostPort + " · " + Session.HostCode);
    GUIUtility.systemCopyBuffer = inviteText;
    Messages.Message(T("Copied", inviteText), MessageTypeDefOf.SilentInput, false);
   }
   y += InviteHeight + 12f;

   var rights = Section(new Rect(x0, y, w0, RightsHeight), T("GuestsMay"));
   var l = new Listing_Standard();
   l.Begin(rights);
   l.CheckboxLabeled(T("AllowSpeed"), ref Session.AllowControl, T("AllowSpeedTip"));
   l.CheckboxLabeled(T("AllowOrders"), ref Session.AllowOrders, T("AllowOrdersTip"));
   l.CheckboxLabeled(T("AllowColony"), ref Session.AllowBuild, T("AllowColonyTip"));
   Session.KeepPermissions();
   bool pause = RimCoopSettings.Current.pauseForDecisions;
   l.CheckboxLabeled(T("PauseForDecisions"), ref pause, T("PauseForDecisionsTip"));
   if (pause != RimCoopSettings.Current.pauseForDecisions) { RimCoopSettings.Current.pauseForDecisions = pause; RimCoopSettings.Current.Write(); }
   var devRow = l.GetRect(28f);
   Widgets.Label(devRow.LeftHalf(), T("Dev.Access"));
   if (!RimCoopSettings.Current.cheats) { GUI.color = Subtle; Widgets.Label(devRow.RightHalf(), T("CheatsOffShort")); GUI.color = Color.white; }
   else if (Widgets.ButtonText(devRow.RightHalf(), DevTools.AccessLabel(RimCoopSettings.Current.devTools))) {
    RimCoopSettings.Current.devTools = (RimCoopSettings.Current.devTools + 1) % 3;
    RimCoopSettings.Current.Write();
   }
   TooltipHandler.TipRegion(devRow, T("Dev.AccessTip"));
   l.End();
  } else {
   var tips = Section(new Rect(x0, y, w0, TipsHeight), T("SessionTips"));
   float th = Hint(new Rect(tips.x, tips.y, tips.width, 60f), T("GuestHint"));
   GUI.color = Subtle;
   Widgets.Label(new Rect(tips.x, tips.y + th + 6f, tips.width, 24f), T("SessionTipKeys").Truncate(tips.width));
   GUI.color = Color.white;
   if (Widgets.ButtonText(new Rect(tips.x, tips.yMax - 28f, tips.width, 28f), T("ChatOpen")))
    CoopChat.OpenPanel();
  }
  if (scrolls) Widgets.EndScrollView();

  // Bottom: the tools side by side, leaving on a row of its own in red.
  bool dev = DevTools.CanUse;
  bool squads = Session.LockstepInputActive && Current.ProgramState == ProgramState.Playing;
  int buttons = 1 + (dev ? 1 : 0) + (squads ? 1 : 0);
  float part = (rect.width - 8f * (buttons - 1)) / buttons, bx = rect.x;
  if (dev) {
   // The cheats themselves are on the screen (DevPanelWindow); the tab only switches the panel.
   var cell = new Rect(bx, by, part, ButtonHeight);
   Panel(cell);
   Widgets.DrawHighlightIfMouseover(cell);
   bool panel = RimCoopSettings.Current.devPanel;
   TooltipHandler.TipRegion(cell, T("Dev.PanelTip"));
   Text.Anchor = TextAnchor.MiddleLeft;
   Widgets.CheckboxLabeled(cell.ContractedBy(8f, 0f), T("Dev.Panel"), ref panel);
   Text.Anchor = TextAnchor.UpperLeft;
   if (panel != RimCoopSettings.Current.devPanel) { RimCoopSettings.Current.devPanel = panel; RimCoopSettings.Current.Write(); }
   bx += part + 8f;
  }
  if (squads) {
   if (Widgets.ButtonText(new Rect(bx, by, part, ButtonHeight), T("Squad.Open")) && !Find.WindowStack.IsOpen<SquadWindow>()) Find.WindowStack.Add(new SquadWindow());
   bx += part + 8f;
  }
  var console = new Rect(bx, by, part, ButtonHeight);
  if (Widgets.ButtonText(console, T("Console.Open"))) Find.WindowStack.Add(new CoopMenuWindow(false, true));
  var leave = new Rect(rect.x, rect.yMax - ButtonHeight, rect.width, ButtonHeight);
  bool clicked = DangerButton(leave, Session.Hosting ? T("StopHosting") : T("LeaveSession"));
  if (clicked && Session.Hosting)
   Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(T("StopHostingConfirm"), () => { Session.Stop(); Close(); }, true));
  else if (clicked)
   Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(T("LeaveSessionConfirm"), () => { Session.Stop(); Close(); GenScene.GoToMainMenu(); }, true));
 }

 /// <summary>Four figures at a glance: players, speed, ticks a second, desyncs.</summary>
 static void Stats(Rect r) {
  var speed = Find.TickManager.CurTimeSpeed;
  var (desyncs, _) = CoopLog.SyncCounts;
  float w = (r.width - 18f) / 4f;
  void Tile(int i, string label, string value, Color color) {
   var tile = new Rect(r.x + i * (w + 6f), r.y, w, r.height);
   Panel(tile);
   Text.Anchor = TextAnchor.UpperCenter;
   Text.Font = GameFont.Medium; GUI.color = color;
   Widgets.Label(new Rect(tile.x, tile.y + 4f, tile.width, 30f), value);
   Text.Font = GameFont.Tiny; GUI.color = Subtle;
   Widgets.Label(new Rect(tile.x, tile.y + 33f, tile.width, 18f), label.Truncate(tile.width - 4f));
   GUI.color = Color.white; Text.Font = GameFont.Small; Text.Anchor = TextAnchor.UpperLeft;
  }
  Tile(0, T("Stat.Players"), Math.Max(1, Session.Players.Count).ToString(), Color.white);
  Tile(1, T("Stat.Speed"), speed == TimeSpeed.Paused ? "II" : "×" + (int)speed, speed == TimeSpeed.Paused ? Warn : Color.white);
  Tile(2, T("Stat.Tps"), Session.TicksPerSecond.ToString("F0"), Color.white);
  Tile(3, T("Stat.Desyncs"), desyncs.ToString(), desyncs == 0 ? Good : Warn);
 }

 /// <summary>The session state as a framed badge with a coloured dot, right-aligned.</summary>
 static void StatusBadge(Rect area, string text, Color color) {
  float w = Math.Min(area.width, Text.CalcSize(text).x + 30f);
  var r = new Rect(area.xMax - w, area.y, w, area.height);
  Widgets.DrawBoxSolid(r, new Color(color.r, color.g, color.b, 0.10f));
  GUI.color = new Color(color.r, color.g, color.b, 0.6f); Widgets.DrawBox(r);
  GUI.color = color;
  GUI.DrawTexture(new Rect(r.x + 9f, r.center.y - 4f, 8f, 8f), BaseContent.WhiteTex);
  Text.Anchor = TextAnchor.MiddleLeft;
  Widgets.Label(new Rect(r.x + 22f, r.y, r.width - 26f, r.height), text.Truncate(r.width - 26f));
  Text.Anchor = TextAnchor.UpperLeft;
  GUI.color = Color.white;
 }

 /// <summary>A player: the colour of their cursor on the map, name, role with the ping coloured by quality, state.</summary>
 static void Player(Rect r, RosterEntry p, int index) {
  const float firstLine = 27f;
  var row = new Rect(r.x, r.y, r.width, r.height - 3f);
  Widgets.DrawBoxSolid(row, new Color(0f, 0f, 0f, 0.24f));
  Widgets.DrawBoxSolid(new Rect(row.x, row.y, 3f, row.height), Squads.PlayerColor(p.Name, index));
  GUI.color = Squads.PlayerColor(p.Name, index);
  GUI.DrawTexture(new Rect(r.x + 6f, r.y + firstLine / 2f - 5f, 10f, 10f), BaseContent.WhiteTex);
  GUI.color = Color.white;
  Text.Anchor = TextAnchor.MiddleLeft;
  string name = p.Name + (p.You ? " " + T("You") : "");
  Widgets.Label(new Rect(r.x + 24f, r.y, r.width * 0.46f - 24f, firstLine), name.Truncate(r.width * 0.46f - 24f));
  GUI.color = Subtle;
  Widgets.Label(new Rect(r.x + r.width * 0.47f, r.y, r.width * 0.16f, firstLine), p.Host ? T("RoleHost") : T("RoleGuest"));
  if (ShowLink(p)) {
   GUI.color = p.PingMs == 0 ? Subtle : p.PingMs < 150 ? Good : p.PingMs < 300 ? Warn : Bad;
   var ping = new Rect(r.x + r.width * 0.59f, r.y, r.width * 0.19f, firstLine);
   Widgets.Label(ping, p.PingMs > 0 ? T("PingMs", p.PingMs) : "—");
   GUI.color = Subtle;
   Text.Font = GameFont.Tiny;
   string? tickGap = null;
   string? tickDetails = null;
   if (!p.Host && p.State == RosterState.Playing && p.Link.StepAckMs >= 0
       && (!p.You || Session.LocalQueuedTicks.HasValue)) {
    int gap = p.Link.TickBacklog;
    tickGap = gap switch {
     > 0 => T("Net.GuestBehind", gap),
     < 0 => T("Net.HostBehind", -(long)gap),
     _ => T("Net.NoTickGap"),
    };
    tickDetails = tickGap + "\n" + T("Net.ConfirmedGapTip");
   }
   if (p.You && Session.LocalQueuedTicks is int queued) {
    string queue = T("Net.LocalTickQueue", queued);
    tickDetails = tickDetails == null ? queue : tickDetails + "\n" + queue;
    tickGap = tickGap == null ? queue : tickGap + " · " + queue;
   }
   TooltipHandler.TipRegion(r, LinkDetails(p.Link, tickDetails));
   string summary = tickGap ?? LinkRate(p.Link);
   float rateWidth = r.width - 30f - (Session.CanKick(p) ? 84f : 0f);
   Widgets.Label(new Rect(r.x + 24f, r.y + firstLine, rateWidth, r.height - firstLine), summary.Truncate(rateWidth));
   Text.Font = GameFont.Small;
  }
  var (state, color) = p.State switch {
   RosterState.Playing => (T("StatePlaying"), Good),
   RosterState.Loading => (T("StateLoading"), Warn),
   RosterState.InLobby => (T("StateInLobby"), Good),
   _ => (T("StateConnecting"), Warn),
  };
  GUI.color = color;
  Text.Anchor = TextAnchor.MiddleRight;
  Widgets.Label(new Rect(r.x + r.width * 0.76f, r.y, r.width * 0.24f - 6f, firstLine), state);
  Text.Anchor = TextAnchor.UpperLeft;
  GUI.color = Color.white;
  if (Session.CanKick(p)) {
   Text.Font = GameFont.Tiny;
   if (Widgets.ButtonText(new Rect(r.xMax - 78f, r.y + firstLine, 72f, r.height - firstLine - 1f), T("Kick.Button"))) Session.AskKick(index, p.Name);
   Text.Font = GameFont.Small;
  }
 }
}

/// <summary>
/// "Co-op" in the main menu's own button list, right after "Load game" (high in the list) and framed in green. The menu builds its list
/// every frame and draws it with OptionListingUtility.DrawOptionListing; the first such call inside
/// MainMenuDrawer.DoMainMenuControls is that list (the second one holds the web links).
/// </summary>
[HarmonyPatch(typeof(MainMenuDrawer), nameof(MainMenuDrawer.DoMainMenuControls), new[] { typeof(Rect), typeof(bool) })]
static class MainMenuScope {
 internal static bool Inside, Added;
 static void Prefix() { Inside = true; Added = false; }
 static void Finalizer() { Inside = false; }
}

[HarmonyPatch(typeof(OptionListingUtility), nameof(OptionListingUtility.DrawOptionListing))]
static class MainMenuCoopOption {
 static void Prefix(List<ListableOption> optList) {
  if (!MainMenuScope.Inside || MainMenuScope.Added || optList == null || optList.Count == 0 || optList.Any(o => o is ListableOption_WebLink)) return;
  MainMenuScope.Added = true;
  // In a running game the bottom bar already has the co-op tab; the pause menu gets no extra button.
  if (Current.ProgramState != ProgramState.Playing) {
   string label = Session.Hosting && Session.LobbyActive ? T("MainMenuLobby", Session.Players.Count) : Session.Connected ? T("MainMenuConnected") : T("MainMenuButton");
   var option = new ListableOption_Coop(label, () => { if (Find.WindowStack.WindowOfType<CoopMenuWindow>() == null) Find.WindowStack.Add(new CoopMenuWindow()); });
   string load = "LoadGame".Translate();
   int at = optList.FindIndex(o => o.label == load);
   optList.Insert(at >= 0 ? at + 1 : Math.Min(2, optList.Count), option);
  }
  if (Current.ProgramState == ProgramState.Playing && !Session.InCoopSession && Prefs.DevMode && DevTools.CanUse)
   optList.Insert(Math.Max(0, optList.Count - 1), new ListableOption(T("Dev.Open"), DevToolsWindow.Open, null));
 }
}

/// <summary>The co-op button of the main menu: the game's own button with a green frame.</summary>
sealed class ListableOption_Coop : ListableOption {
 internal ListableOption_Coop(string label, Action action) : base(label, action, null) { }
 public override float DrawOption(Vector2 pos, float width) {
  float height = Mathf.Max(Text.CalcHeight(label, width), minHeight);
  float result = base.DrawOption(pos, width);
  var color = GUI.color;
  GUI.color = Good;
  Widgets.DrawBox(new Rect(pos.x, pos.y, width, height), 2);
  GUI.color = color;
  return result;
 }
}
}
