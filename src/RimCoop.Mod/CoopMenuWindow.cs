using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using RimCoop.Core;
using RimWorld;
using UnityEngine;
using Verse;
using static RimCoop.CoopUi;

namespace RimCoop {
/// <summary>
/// The co-op window a player opens from the main menu: host a game or join a friend's, then the
/// lobby while the host sets up the colony. Closes by itself once the shared colony is loaded.
/// </summary>
public sealed class CoopMenuWindow : Window {
 const int DefaultPort = 30503;
 static string port = DefaultPort.ToString(), code = NewRoomCode();
 static bool joinTab, consoleTab;
 static int consoleMode;
 Vector2 consoleScroll;
 int consoleSeen = -1;
 float copiedAt = -10f;
 string error = "";
 Vector2 saveScroll, chatScroll;
 int chatCount;

 static string JoinAddress { get => RimCoopSettings.Current.lastAddress; set => RimCoopSettings.Current.lastAddress = value; }
 static string JoinPort { get => RimCoopSettings.Current.lastPort; set => RimCoopSettings.Current.lastPort = value; }
 static string JoinCode = "";

 public CoopMenuWindow(bool join = false, bool console = false) {
  if (join) { joinTab = true; consoleTab = false; }
  if (console) consoleTab = true;
  doCloseX = true; doCloseButton = false; forcePause = false; absorbInputAroundWindow = true; closeOnClickedOutside = false;
 }

 bool InLobby => (Session.Hosting && Session.LobbyActive) || (Session.Connected && Session.Lobby != null && Session.CurrentStage == Session.Stage.Lobby);
 public override Vector2 InitialSize => new Vector2(660f, SteamTransport.Available ? 720f : 600f);
 static Vector2 LobbySize => new Vector2(Math.Min(1100f, UI.screenWidth - 40f), Math.Min(720f, UI.screenHeight - 40f));

 static string NewRoomCode() {
  using var rng = RandomNumberGenerator.Create();
  var bytes = new byte[4]; rng.GetBytes(bytes);
  return (BitConverter.ToUInt32(bytes, 0) % 1000000U).ToString("D6");
 }
 static string Digits(string value, int max) => new string((value ?? "").Where(char.IsDigit).Take(max).ToArray());

 public override void DoWindowContents(Rect rect) {
  // The shared colony is loaded: this window has done its job.
  if (!consoleTab && Session.CurrentStage == Session.Stage.Playing && Current.ProgramState == ProgramState.Playing && (Session.Connected || (Session.Hosting && !Session.LobbyActive))) { Close(); return; }
  if (InLobby) {
   var size = LobbySize;
   if (Math.Abs(windowRect.width - size.x) > 1f) windowRect = new Rect((UI.screenWidth - size.x) / 2f, (UI.screenHeight - size.y) / 2f, size.x, size.y);
   if (Session.Hosting) DrawHostLobby(rect); else DrawGuestLobby(rect);
   return;
  }
  if (windowRect.width > InitialSize.x + 1f) windowRect = new Rect((UI.screenWidth - InitialSize.x) / 2f, (UI.screenHeight - InitialSize.y) / 2f, InitialSize.x, InitialSize.y);
  float y = Title(rect, T("WindowTitle"), T("WindowSubtitle"));
  var body = new Rect(rect.x, rect.y + y + 32f, rect.width, rect.height - y - 32f);
  var tabs = new List<TabRecord> {
   new TabRecord(T("TabHost"), () => { joinTab = false; consoleTab = false; error = ""; }, !joinTab && !consoleTab),
   new TabRecord(T("TabJoin"), () => { joinTab = true; consoleTab = false; error = ""; }, joinTab && !consoleTab),
   new TabRecord(T("TabConsole"), () => { consoleTab = true; error = ""; }, consoleTab),
  };
  Widgets.DrawMenuSection(body);
  TabDrawer.DrawTabs(body, tabs, 1, 200f);
  var inner = body.ContractedBy(16f);
  if (!consoleTab && Session.DuplicateWarning.Length > 0) {
   float h = Colored(new Rect(inner.x, inner.y, inner.width, 120f), Session.DuplicateWarning, Warn) + 8f;
   inner = new Rect(inner.x, inner.y + h, inner.width, inner.height - h);
  }
  if (consoleTab) DrawConsole(inner); else if (joinTab) DrawJoin(inner); else DrawHost(inner);
 }

 // ---- host ----

 void DrawHost(Rect r) {
  bool inGame = Current.ProgramState == ProgramState.Playing;
  float y = r.y;
  y += Hint(new Rect(r.x, y, r.width, 60f), inGame ? T("HostIntroInGame") : T("HostIntro")) + 14f;

  CopyRow(new Rect(r.x, y, r.width - 110f, 36f), T("RoomCode"), code, big: true);
  if (Widgets.ButtonText(new Rect(r.xMax - 100f, y + 3f, 100f, 30f), T("NewCode"))) code = NewRoomCode();
  y += 40f;
  y += Hint(new Rect(r.x + 132f, y, r.width - 132f, 40f), T("RoomCodeHint")) + 12f;

  GUI.color = Subtle; Widgets.Label(new Rect(r.x, y + 3f, 130f, 24f), T("Port")); GUI.color = Color.white;
  port = Digits(Widgets.TextField(new Rect(r.x + 132f, y, 100f, 28f), port), 5);
  Hint(new Rect(r.x + 244f, y + 3f, r.width - 244f, 40f), T("PortHint"));
  y += 40f;

  GUI.color = Subtle; Widgets.Label(new Rect(r.x, y, r.width, 24f), T("YourAddress")); GUI.color = Color.white;
  y += 26f;
  var addresses = Session.LocalAddresses();
  if (addresses.Count == 0) { y += Colored(new Rect(r.x + 132f, y, r.width - 132f, 40f), T("NoAddress"), Warn) + 6f; }
  foreach (var a in addresses.Take(3)) { CopyRow(new Rect(r.x, y, r.width, 26f), "", a); y += 28f; }
  y += 6f;
  if (SteamTransport.Available) y += Colored(new Rect(r.x, y, r.width, 60f), T("SteamHostHint"), Good) + 8f;
  y += Hint(new Rect(r.x, y, r.width, 80f), T("InternetHint")) + 10f;

  if (error.Length > 0) Colored(new Rect(r.x, r.yMax - ButtonHeight - 50f, r.width, 44f), Session.LocalizeLines(error), Bad);
  if (BigButton(new Rect(r.x + r.width / 2f - 150f, r.yMax - ButtonHeight, 300f, ButtonHeight), inGame ? T("HostColony") : T("OpenLobby"))) {
   if (!int.TryParse(port, out int p) || p < 1024 || p > 65535) { error = T("BadPort"); return; }
   try { Session.Host("0.0.0.0", p, code); error = ""; }
   catch (Exception e) { error = e.Message; }
   if (inGame && Session.Hosting) { Close(); MainTabWindow_Coop.Open(); }
  }
 }

 // ---- console ----

 void DrawConsole(Rect r) {
  // Mode buttons on the left, copy and clear on the right.
  string[] modes = { T("Console.Important"), T("Console.All"), T("Console.Problems") };
  float x = r.x;
  for (int i = 0; i < modes.Length; i++) {
   var b = new Rect(x, r.y, 130f, 28f);
   if (i == consoleMode) { GUI.color = Accent; Widgets.DrawBox(b, 2); GUI.color = Color.white; }
   if (Widgets.ButtonText(b, modes[i])) { consoleMode = i; consoleSeen = -1; }
   x += 134f;
  }
  var list = CoopConsole.Snapshot(consoleMode == 1 ? 0 : consoleMode == 2 ? 2 : 1);
  if (Widgets.ButtonText(new Rect(r.xMax - 190f, r.y, 94f, 28f), T("Console.Copy"))) { GUIUtility.systemCopyBuffer = CoopConsole.AsText(list); copiedAt = Time.realtimeSinceStartup; }
  if (Widgets.ButtonText(new Rect(r.xMax - 92f, r.y, 92f, 28f), T("Console.Clear"))) { CoopConsole.Clear(); list = CoopConsole.Snapshot(0); }
  float top = r.y + 36f;
  var outer = new Rect(r.x, top, r.width, r.yMax - top - 26f);
  Widgets.DrawBoxSolid(outer, new Color(0f, 0f, 0f, 0.25f));
  float textW = outer.width - 16f - 70f;
  float total = 0f;
  var heights = new float[list.Count];
  for (int i = 0; i < list.Count; i++) { heights[i] = Math.Max(22f, Text.CalcHeight(EntryText(list[i]), textW) + 2f); total += heights[i]; }
  var view = new Rect(0f, 0f, outer.width - 16f, Math.Max(total, outer.height));
  bool atBottom = consoleScroll.y >= view.height - outer.height - 40f;
  if (consoleSeen != CoopConsole.Version) { if (atBottom || consoleSeen < 0) consoleScroll.y = float.MaxValue; consoleSeen = CoopConsole.Version; }
  Widgets.BeginScrollView(outer, ref consoleScroll, view);
  float y = 0f;
  if (list.Count == 0) { GUI.color = Subtle; Widgets.Label(new Rect(8f, 4f, view.width - 16f, 40f), T("Console.Empty")); GUI.color = Color.white; }
  for (int i = 0; i < list.Count; i++) {
   var e = list[i];
   GUI.color = Subtle;
   Widgets.Label(new Rect(4f, y, 66f, 22f), e.Time.ToString("HH:mm:ss"));
   GUI.color = e.Level >= 3 ? Bad : e.Level == 2 ? Warn : e.Level == 1 ? Color.white : Subtle;
   Widgets.Label(new Rect(70f, y, textW, heights[i]), EntryText(e));
   GUI.color = Color.white;
   y += heights[i];
  }
  Widgets.EndScrollView();
  GUI.color = Subtle;
  string note = Time.realtimeSinceStartup - copiedAt < 2.5f ? T("Console.Copied") : T("Console.LogFile", CoopLog.FilePath);
  Text.Font = GameFont.Tiny;
  Widgets.Label(new Rect(r.x, r.yMax - 22f, r.width, 22f), note.Truncate(r.width));
  Text.Font = GameFont.Small;
  GUI.color = Color.white;
 }

 static string EntryText(CoopConsole.Entry e) => (e.Category == "HINT" ? "▶ " : "") + e.Text + (e.Count > 1 ? "  (×" + e.Count + ")" : "");

 // ---- join ----

 void DrawJoin(Rect r) {
  bool inGame = Current.ProgramState == ProgramState.Playing;
  float y = r.y;
  bool busy = Session.Busy || Session.CurrentStage == Session.Stage.Retrying || (Session.Connected && !InLobby);
  if (SteamTransport.Available) y = DrawSteamFriends(new Rect(r.x, y, r.width, 150f), busy || inGame) + 10f;
  y += Hint(new Rect(r.x, y, r.width, 60f), T(SteamTransport.Available ? "JoinIntroSteam" : "JoinIntro")) + 16f;

  GUI.color = Subtle; Widgets.Label(new Rect(r.x, y + 3f, 150f, 24f), T("HostAddress")); GUI.color = Color.white;
  JoinAddress = Widgets.TextField(new Rect(r.x + 152f, y, r.width - 152f, 28f), JoinAddress ?? "").Trim();
  y += 36f;
  GUI.color = Subtle; Widgets.Label(new Rect(r.x, y + 3f, 150f, 24f), T("Port")); GUI.color = Color.white;
  JoinPort = Digits(Widgets.TextField(new Rect(r.x + 152f, y, 100f, 28f), JoinPort ?? ""), 5);
  y += 36f;
  GUI.color = Subtle; Widgets.Label(new Rect(r.x, y + 3f, 150f, 24f), T("RoomCode")); GUI.color = Color.white;
  Text.Font = GameFont.Medium;
  JoinCode = Digits(Widgets.TextField(new Rect(r.x + 152f, y, 140f, 34f), JoinCode), 6);
  Text.Font = GameFont.Small;
  y += 46f;
  y += Hint(new Rect(r.x, y, r.width, 60f), T("SameModsHint")) + 10f;

  if (busy) {
   var (text, color) = StageText();
   Status(new Rect(r.x, y, r.width, 24f), text, color);
   y += 26f;
   if (Session.JoinDetail.Length > 0 && Session.CurrentStage != Session.Stage.Retrying) {
    if (Session.JoinFraction >= 0f) { Widgets.FillableBar(new Rect(r.x + 16f, y, r.width - 16f, 14f), Session.JoinFraction); y += 20f; }
    y += Colored(new Rect(r.x + 16f, y, r.width - 16f, 96f), Session.JoinDetail, Session.JoinStalled ? Warn : Subtle) + 4f;
   }
   if (Session.CurrentStage == Session.Stage.Retrying && Session.Status.Length > 0) Hint(new Rect(r.x + 16f, y, r.width - 16f, 60f), Session.Localize(Session.Status));
  } else if (error.Length > 0) Colored(new Rect(r.x, y, r.width, 44f), Session.LocalizeLines(error), Bad);
  else if (Session.JoinRefused.Length > 0) {
   bool fixable = Session.ModDiff != null && Session.HostModList != null;
   float bottom = r.yMax - ButtonHeight - 10f - (fixable ? 40f : 0f);
   Colored(new Rect(r.x, y, r.width, bottom - y), T("JoinRefused") + "\n" + RefusalText(), Bad);
   if (fixable && Widgets.ButtonText(new Rect(r.x, bottom, Math.Min(r.width, 420f), 34f), T("ModSync.Open")))
    Find.WindowStack.Add(new Dialog_ModSync(Session.HostModList!, Session.ModDiff!));
  }

  var button = new Rect(r.x + r.width / 2f - 150f, r.yMax - ButtonHeight, 300f, ButtonHeight);
  if (inGame) { Hint(new Rect(r.x, button.y - 30f, r.width, 28f), T("JoinFromMenu")); BigButton(button, T("Join"), false); return; }
  if (busy) { if (BigButton(button, T("Cancel"))) Session.Stop(); return; }
  if (!BigButton(button, T("Join"))) return;
  if ((JoinAddress ?? "").Length == 0) { error = T("NeedAddress"); return; }
  bool steam = SteamTransport.TryParseAddress(JoinAddress!, out _);
  int p = 0;
  if (!steam && (!int.TryParse(JoinPort, out p) || p < 1024 || p > 65535)) { error = T("BadPort"); return; }
  if (JoinCode.Length != 6) { error = T("NeedCode"); return; }
  try { RimCoopSettings.Current.Write(); Session.Join(JoinAddress!, p, JoinCode); error = ""; }
  catch (Exception e) { error = e.Message; }
 }

 static string RefusalText() {
  var lines = Session.JoinRefused.Split('\n');
  return Session.Localize(lines[0]) + (lines.Length > 1 ? "\n" + string.Join("\n", lines.Skip(1)) : "");
 }

 // ---- Steam friends ----

 static List<SteamTransport.Friend> friends = new List<SteamTransport.Friend>();
 static float friendsAt = -100f;
 static List<SteamTransport.Friend> SteamFriendsNow() {
  if (Time.realtimeSinceStartup - friendsAt > 2f) { friendsAt = Time.realtimeSinceStartup; friends = SteamTransport.Friends(); }
  return friends;
 }

 /// <summary>Friends hosting a co-op session right now, each with a Join button. Returns the y below.</summary>
 float DrawSteamFriends(Rect r, bool disabled) {
  var hosting = SteamFriendsNow().Where(f => f.Hosting).Take(3).ToList();
  float height = 34f + Math.Max(1, hosting.Count) * 32f;
  var box = Section(new Rect(r.x, r.y, r.width, height), T("SteamFriendsHosting"));
  float y = box.y;
  if (hosting.Count == 0) { Hint(new Rect(box.x, y + 4f, box.width, 28f), T("SteamNoneHosting")); return box.yMax; }
  foreach (var f in hosting) {
   Widgets.Label(new Rect(box.x + 4f, y + 5f, box.width - 150f, 24f), f.Name.Truncate(box.width - 160f));
   if (Widgets.ButtonText(new Rect(box.xMax - 140f, y, 140f, 28f), T("Join"), active: !disabled) && !disabled) {
    JoinAddress = SteamTransport.AddressPrefix + f.Id; JoinCode = f.Code;
    try { RimCoopSettings.Current.Write(); Session.Join(JoinAddress, 0, f.Code); error = ""; } catch (Exception e) { error = e.Message; }
   }
   y += 32f;
  }
  return box.yMax;
 }

 /// <summary>The host's invitation through Steam: a menu of friends, each gets a message with a Join button.</summary>
 static void InviteSteamFriend() {
  var list = SteamTransport.Friends().Where(f => !f.Hosting).ToList();
  if (list.Count == 0) { Messages.Message(T("SteamNoFriends"), MessageTypeDefOf.RejectInput, false); return; }
  var options = list.Take(40).Select(f => new FloatMenuOption(f.Name + (f.InRimWorld ? " · RimWorld" : ""), () => {
   bool sent = SteamTransport.Invite(f.Id);
   Messages.Message(sent ? T("SteamInvited", f.Name) : T("SteamInviteFailed"), sent ? MessageTypeDefOf.SilentInput : MessageTypeDefOf.RejectInput, false);
  })).ToList();
  Find.WindowStack.Add(new FloatMenu(options));
 }

 // ---- lobby ----

 void DrawHostLobby(Rect rect) {
  var state = Session.Lobby;
  Title(rect, T("LobbyTitle"), T("LobbyHostSubtitle"));
  if (Widgets.ButtonText(new Rect(rect.xMax - 160f, rect.y, 150f, 32f), T("CloseLobby")))
   Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(T("CloseLobbyConfirm"), Session.Stop, true));
  var shareRect = new Rect(rect.xMax - 460f, rect.y + 4f, 290f, 24f);
  Widgets.CheckboxLabeled(shareRect, T("ScreenShareCheckbox"), ref Session.ShareSetupScreen);
  TooltipHandler.TipRegion(shareRect, T("ScreenShareTip"));
  float top = rect.y + 70f, h = rect.height - 70f, left = 340f;

  // Invite and players.
  float inviteHeight = SteamTransport.Available ? 226f : 190f;
  var invite = Section(new Rect(rect.x, top, left, inviteHeight), T("InviteFriends"));
  float y = invite.y;
  CopyRow(new Rect(invite.x, y, invite.width, 36f), T("RoomCode"), state?.Code ?? code, big: true); y += 40f;
  var addresses = Session.LocalAddresses();
  CopyRow(new Rect(invite.x, y, invite.width, 26f), T("Address"), addresses.FirstOrDefault() ?? "—"); y += 28f;
  CopyRow(new Rect(invite.x, y, invite.width, 26f), T("Port"), (state?.Port ?? 0).ToString()); y += 30f;
  string inviteText = T("InviteText", addresses.FirstOrDefault() ?? "?", (state?.Port ?? 0) + " · " + (state?.Code ?? ""));
  if (Widgets.ButtonText(new Rect(invite.x, y, invite.width, 28f), T("CopyInvite"))) { GUIUtility.systemCopyBuffer = inviteText; Messages.Message(T("Copied", inviteText), MessageTypeDefOf.SilentInput, false); }
  if (SteamTransport.Available && Widgets.ButtonText(new Rect(invite.x, y + 34f, invite.width, 28f), T("SteamInvite"))) InviteSteamFriend();
  DrawPlayers(new Rect(rect.x, top + inviteHeight + 10f, left, h - inviteHeight - 10f));

  // The colony to play.
  float mx = rect.x + left + 16f, mw = (rect.width - left - 16f) * 0.52f;
  var choose = Section(new Rect(mx, top, mw, h), T("ChooseColony"));
  y = choose.y;
  if (BigButton(new Rect(choose.x, y, choose.width, ButtonHeight), T("NewColony"))) { Session.CreateNewLobbyGame(); Close(); }
  y += ButtonHeight + 12f;
  GUI.color = Subtle; Widgets.Label(new Rect(choose.x, y, choose.width, 24f), T("OrLoadSave")); GUI.color = Color.white;
  y += 26f;
  var saves = Session.LobbySaves();
  var list = new Rect(choose.x, y, choose.width, choose.yMax - y - ButtonHeight - 12f);
  var view = new Rect(0f, 0f, list.width - 16f, Math.Max(list.height, saves.Count * 32f));
  Widgets.BeginScrollView(list, ref saveScroll, view);
  for (int i = 0; i < saves.Count; i++) {
   var row = new Rect(0f, i * 32f, view.width, 30f);
   bool selected = saves[i] == state?.Save;
   if (selected) Widgets.DrawHighlightSelected(row); else if (i % 2 == 1) Widgets.DrawLightHighlight(row);
   Widgets.DrawHighlightIfMouseover(row);
   Widgets.Label(new Rect(row.x + 6f, row.y + 4f, row.width * 0.62f, 24f), saves[i].Truncate(row.width * 0.62f));
   GUI.color = Subtle;
   Text.Anchor = TextAnchor.UpperRight;
   Widgets.Label(new Rect(row.x + row.width * 0.62f, row.y + 4f, row.width * 0.38f - 6f, 24f), SaveDate(saves[i]));
   Text.Anchor = TextAnchor.UpperLeft;
   GUI.color = Color.white;
   if (Widgets.ButtonInvisible(row)) { Session.SelectLobbySave(saves[i]); Click(); }
  }
  if (saves.Count == 0) Hint(new Rect(6f, 4f, view.width - 12f, 60f), T("NoSaves"));
  Widgets.EndScrollView();
  bool picked = !string.IsNullOrEmpty(state?.Save);
  if (BigButton(new Rect(choose.x, choose.yMax - ButtonHeight, choose.width, ButtonHeight), picked ? T("LoadSave", state!.Save) : T("PickSave"), picked)) Session.LoadLobbySave();

  DrawChat(new Rect(mx + mw + 16f, top, rect.xMax - mx - mw - 16f, h), state);
 }

 void DrawGuestLobby(Rect rect) {
  var state = Session.Lobby!;
  string host = Session.Players.FirstOrDefault(p => p.Host)?.Name ?? T("RoleHost");
  Title(rect, T("LobbyTitle"), T("LobbyGuestSubtitle", host));
  if (Widgets.ButtonText(new Rect(rect.xMax - 160f, rect.y, 150f, 32f), T("Leave"))) Session.Stop();
  float top = rect.y + 70f, h = rect.height - 70f, side = Math.Min(340f, rect.width * 0.3f);
  float mw = rect.width - side - 16f;
  string what = !string.IsNullOrEmpty(state.Save) ? T("HostPickedSave", state.Save) : state.Page.Length > 0 ? T("HostIsOn", state.Page) : T("HostChoosing");
  var page = Section(new Rect(rect.x, top, mw, h), what);
  float bx = page.xMax;
  if (LobbyScreenView.HasImage) { bx -= 170f; if (Widgets.ButtonText(new Rect(bx, top - 4f, 170f, 26f), T("HostScreenFull"))) LobbyScreenView.OpenFull(); }
  if (SetupMirror.CanShow(state)) { bx -= 206f; if (Widgets.ButtonText(new Rect(bx, top - 4f, 200f, 26f), T("SetupMirrorOpen"))) SetupMirror.Resume(); }
  if (!LobbyScreenView.Draw(page)) {
   float y = page.y + 8f;
   y += Hint(new Rect(page.x + 8f, y, page.width - 16f, 60f), T("HostSetsUp")) + 12f;
   if (state.Summary.Length > 0) Widgets.Label(new Rect(page.x + 8f, y, page.width - 16f, page.yMax - y), Session.LocalizeLines(state.Summary));
  }
  float sx = rect.x + mw + 16f;
  DrawPlayers(new Rect(sx, top, side, 200f));
  DrawChat(new Rect(sx, top + 210f, side, h - 210f), state);
 }

 static string SaveDate(string save) {
  try {
   var file = GenFilePaths.AllSavedGameFiles.FirstOrDefault(f => Path.GetFileNameWithoutExtension(f.Name) == save);
   return file == null ? "" : file.LastWriteTime.ToString("g");
  } catch { return ""; }
 }

 void DrawPlayers(Rect r) {
  var players = Session.Players;
  var inner = Section(r, T("Players", players.Count));
  float y = inner.y;
  for (int i = 0; i < players.Count && y + 28f <= inner.yMax; i++) { PlayerRow(new Rect(inner.x, y, inner.width, 28f), players[i], i % 2 == 1); y += 28f; }
  if (players.Count <= 1 && y + 40f < inner.yMax) Hint(new Rect(inner.x + 6f, y + 6f, inner.width - 12f, 50f), T("WaitingForFriends"));
 }

 void DrawChat(Rect r, LobbyState? state) {
  var inner = Section(r, T("Chat"));
  var lines = state?.Chat ?? new List<LobbyLine>();
  var area = new Rect(inner.x, inner.y, inner.width, inner.height - 38f);
  float width = area.width - 16f, total = 0f;
  foreach (var l in lines) total += Text.CalcHeight(l.Text, width) + 22f;
  var view = new Rect(0f, 0f, width, Math.Max(area.height, total));
  if (lines.Count != chatCount) { chatCount = lines.Count; chatScroll.y = Math.Max(0f, total - area.height); }
  Widgets.BeginScrollView(area, ref chatScroll, view);
  float y = 0f;
  if (lines.Count == 0) Hint(new Rect(0f, 0f, width, 60f), T("ChatEmpty"));
  foreach (var l in lines) {
   GUI.color = Accent; Widgets.Label(new Rect(0f, y, width, 22f), l.Author); GUI.color = Color.white;
   float th = Text.CalcHeight(l.Text, width);
   Widgets.Label(new Rect(0f, y + 20f, width, th), l.Text);
   y += th + 22f;
  }
  Widgets.EndScrollView();
  var input = new Rect(inner.x, inner.yMax - 30f, inner.width - 90f, 30f);
  GUI.SetNextControlName("RimCoopChat");
  string text = Widgets.TextField(input, Session.LobbyInput);
  bool enter = Event.current.type == EventType.KeyDown && (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter) && GUI.GetNameOfFocusedControl() == "RimCoopChat";
  if (Widgets.ButtonText(new Rect(inner.xMax - 84f, inner.yMax - 30f, 84f, 30f), T("Send")) || enter) {
   Session.SendLobbyChat(text); text = "";
   if (enter) Event.current.Use();
  }
  Session.LobbyInput = text;
 }
}
}
