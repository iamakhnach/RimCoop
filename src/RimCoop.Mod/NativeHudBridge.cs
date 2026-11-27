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
 public override Vector2 RequestedTabSize => new Vector2(480f, Session.Hosting ? 668f : 424f);
 public override MainTabWindowAnchor Anchor => MainTabWindowAnchor.Right;

 internal static MainButtonDef? Def => DefDatabase<MainButtonDef>.GetNamedSilentFail("RimCoop_Coop");
 /// <summary>Opens the tab (after hosting a loaded colony, and in QA).</summary>
 internal static void Open() { var def = Def; if (def != null && Find.MainTabsRoot.OpenTab != def) Find.MainTabsRoot.SetCurrentTab(def, false); }

 public override void DoWindowContents(Rect rect) {
  if (!Session.Hosting && !Session.Connected) { Close(); return; }
  float y = Title(rect, T("SessionTitle"));
  var (text, color) = StageText();
  Status(new Rect(rect.x, rect.y + y, rect.width, 24f), text, color);
  y += 32f;

  var players = Session.Players;
  float listH = 24f + 20f + Math.Max(1, players.Count) * 28f;
  var list = Section(new Rect(rect.x, rect.y + y, rect.width, listH), T("Players", players.Count));
  for (int i = 0; i < players.Count; i++) PlayerRow(new Rect(list.x, list.y + i * 28f, list.width, 28f), players[i], i % 2 == 1);
  y += listH + 10f;

  if (Session.Hosting) {
   float inviteH = 24f + 20f + 3 * 28f;
   var invite = Section(new Rect(rect.x, rect.y + y, rect.width, inviteH), T("InviteFriends"));
   var addresses = Session.LocalAddresses();
   CopyRow(new Rect(invite.x, invite.y, invite.width, 26f), T("Address"), addresses.FirstOrDefault() ?? "—");
   CopyRow(new Rect(invite.x, invite.y + 28f, invite.width, 26f), T("Port"), Session.HostPort.ToString());
   CopyRow(new Rect(invite.x, invite.y + 56f, invite.width, 26f), T("RoomCode"), Session.HostCode);
   y += inviteH + 10f;

   float rightsH = 24f + 20f + 5 * 30f;
   var rights = Section(new Rect(rect.x, rect.y + y, rect.width, rightsH), T("GuestsMay"));
   var l = new Listing_Standard();
   l.Begin(rights);
   l.CheckboxLabeled(T("AllowSpeed"), ref Session.AllowControl, T("AllowSpeedTip"));
   l.CheckboxLabeled(T("AllowOrders"), ref Session.AllowOrders, T("AllowOrdersTip"));
   l.CheckboxLabeled(T("AllowColony"), ref Session.AllowBuild, T("AllowColonyTip"));
   bool pause = RimCoopSettings.Current.pauseForDecisions;
   l.CheckboxLabeled(T("PauseForDecisions"), ref pause, T("PauseForDecisionsTip"));
   if (pause != RimCoopSettings.Current.pauseForDecisions) { RimCoopSettings.Current.pauseForDecisions = pause; RimCoopSettings.Current.Write(); }
   var devRow = l.GetRect(28f);
   Widgets.Label(devRow.LeftHalf(), T("Dev.Access"));
   if (Widgets.ButtonText(devRow.RightHalf(), DevTools.AccessLabel(RimCoopSettings.Current.devTools))) {
    RimCoopSettings.Current.devTools = (RimCoopSettings.Current.devTools + 1) % 3;
    RimCoopSettings.Current.Write();
   }
   TooltipHandler.TipRegion(devRow, T("Dev.AccessTip"));
   l.End();
  } else {
   Hint(new Rect(rect.x, rect.y + y, rect.width, 60f), T("GuestHint"));
  }

  var devButton = new Rect(rect.x, rect.yMax - ButtonHeight * 3f - 16f, rect.width, ButtonHeight);
  if (DevTools.CanUse && Widgets.ButtonText(devButton, T("Dev.Open"))) Find.WindowStack.Add(new DevToolsWindow());
  var console = new Rect(rect.x, rect.yMax - ButtonHeight * 2f - 8f, rect.width, ButtonHeight);
  if (Widgets.ButtonText(console, T("Console.Open"))) Find.WindowStack.Add(new CoopMenuWindow(false, true));
  var leave = new Rect(rect.x, rect.yMax - ButtonHeight, rect.width, ButtonHeight);
  if (Session.Hosting) {
   if (Widgets.ButtonText(leave, T("StopHosting")))
    Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(T("StopHostingConfirm"), () => { Session.Stop(); Close(); }, true));
  } else if (Widgets.ButtonText(leave, T("LeaveSession"))) {
   Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(T("LeaveSessionConfirm"), () => { Session.Stop(); Close(); GenScene.GoToMainMenu(); }, true));
  }
 }
}

/// <summary>
/// "Co-op" in the main menu's own button list, just above "Quit to OS". The menu builds its list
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
  string label = Session.Hosting && Session.LobbyActive ? T("MainMenuLobby", Session.Players.Count) : Session.Connected ? T("MainMenuConnected") : T("MainMenuButton");
  var option = new ListableOption(label, () => { if (Find.WindowStack.WindowOfType<CoopMenuWindow>() == null) Find.WindowStack.Add(new CoopMenuWindow()); }, null);
  optList.Insert(Math.Max(0, optList.Count - 1), option);
 }
}
}
