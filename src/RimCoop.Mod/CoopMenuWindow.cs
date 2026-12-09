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
 Vector2 saveScroll;
 readonly LobbyChatView lobbyChat = new LobbyChatView("RimCoopChat");

 static string JoinAddress { get => RimCoopSettings.Current.lastAddress; set => RimCoopSettings.Current.lastAddress = value; }
 static string JoinPort { get => RimCoopSettings.Current.lastPort; set => RimCoopSettings.Current.lastPort = value; }
 static string JoinCode = "";

 /// <summary>Opens a lobby with the menu's port and a new room code (continuing a colony whose host is gone).</summary>
 internal static void HostAgain() {
  code = NewRoomCode();
  int p = int.TryParse(port, out var chosen) && chosen >= 1024 && chosen <= 65535 ? chosen : DefaultPort;
  Session.Host("0.0.0.0", p, code);
 }

 public CoopMenuWindow(bool join = false, bool console = false) {
  if (join) { joinTab = true; consoleTab = false; }
  if (console) consoleTab = true;
  doCloseX = true; doCloseButton = false; forcePause = false; absorbInputAroundWindow = true; closeOnClickedOutside = false; closeOnAccept = false;
 }

 bool InLobby => (Session.Hosting && Session.LobbyActive) || (Session.Connected && Session.Lobby != null && Session.CurrentStage == Session.Stage.Lobby);
 public override Vector2 InitialSize => new Vector2(680f, Math.Min(UI.screenHeight - 40f, 900f));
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

 Vector2 hostScroll;
 float hostHeight = 800f;

 /// <summary>The address friends type for joining by IP: the host's own one if typed, else the first one found.</summary>
 internal static string InviteAddress() {
  string own = (RimCoopSettings.Current.customAddress ?? "").Trim();
  return own.Length > 0 ? own : Session.LocalAddresses().FirstOrDefault() ?? "";
 }

 internal static string VisibilityLabel(int v) => T(v == SteamTransport.VisibleJoin ? "Host.SteamJoin" : v == SteamTransport.VisibleAsk ? "Host.SteamAsk" : "Host.SteamInvite");

 void DrawHost(Rect r) {
  var cfg = RimCoopSettings.Current;
  bool inGame = Current.ProgramState == ProgramState.Playing;
  bool steamUp = SteamTransport.Available;
  var outer = new Rect(r.x, r.y, r.width, r.height - ButtonHeight - 58f);
  var view = new Rect(0f, 0f, outer.width - 16f, Math.Max(outer.height, hostHeight));
  Widgets.BeginScrollView(outer, ref hostScroll, view);
  float w = view.width, y = 0f;
  bool before = cfg.allowSteam, beforeIp = cfg.allowIp, beforeAuto = cfg.autoAdmitKnown, beforeAsk = cfg.askNewGuests;
  int beforeVis = cfg.steamVisibility; string beforeAddr = cfg.customAddress;

  y += Hint(new Rect(0f, y, w, 60f), inGame ? T("HostIntroInGame") : T("HostIntro")) + 12f;
  CopyRow(new Rect(0f, y, w - 110f, 36f), T("RoomCode"), code, big: true);
  if (Widgets.ButtonText(new Rect(w - 100f, y + 3f, 100f, 30f), T("NewCode"))) code = NewRoomCode();
  y += 40f;
  y += Hint(new Rect(132f, y, w - 132f, 40f), T("RoomCodeHint")) + 12f;

  // How friends connect.
  GUI.color = Accent; Widgets.Label(new Rect(0f, y, w, 24f), T("Host.Ways")); GUI.color = Color.white; y += 26f;
  var steamRow = new Rect(0f, y, 260f, 28f);
  bool steamOn = cfg.allowSteam && steamUp;
  Widgets.CheckboxLabeled(steamRow, T("Host.ViaSteam"), ref steamOn, disabled: !steamUp, placeCheckboxNearText: true);
  if (steamUp) cfg.allowSteam = steamOn;
  if (!steamUp) Colored(new Rect(270f, y + 3f, w - 270f, 24f), T("Host.SteamOff"), Subtle);
  else if (cfg.allowSteam) {
   if (Widgets.ButtonText(new Rect(270f, y, w - 270f, 28f), VisibilityLabel(cfg.steamVisibility))) {
    var options = new List<FloatMenuOption>();
    foreach (int v in new[] { SteamTransport.VisibleJoin, SteamTransport.VisibleAsk, SteamTransport.InviteOnly }) {
     int chosen = v;
     options.Add(new FloatMenuOption(VisibilityLabel(v), () => { cfg.steamVisibility = chosen; if (chosen == SteamTransport.VisibleAsk) cfg.askNewGuests = true; }));
    }
    Find.WindowStack.Add(new FloatMenu(options));
   }
  }
  y += 30f;
  if (steamUp && cfg.allowSteam) y += Hint(new Rect(24f, y, w - 24f, 60f), T(cfg.steamVisibility == SteamTransport.VisibleJoin ? "Host.SteamJoinHint" : cfg.steamVisibility == SteamTransport.VisibleAsk ? "Host.SteamAskHint" : "Host.SteamInviteHint")) + 8f;

  Widgets.CheckboxLabeled(new Rect(0f, y, 260f, 28f), T("Host.ViaIp"), ref cfg.allowIp, placeCheckboxNearText: true);
  y += 32f;
  if (cfg.allowIp) {
   float x = 24f, iw = w - 24f;
   GUI.color = Subtle; Widgets.Label(new Rect(x, y + 3f, 106f, 24f), T("Port")); GUI.color = Color.white;
   port = Digits(Widgets.TextField(new Rect(x + 108f, y, 100f, 28f), port), 5);
   Hint(new Rect(x + 220f, y + 3f, iw - 220f, 40f), T("PortHint"));
   y += 36f;
   GUI.color = Subtle; Widgets.Label(new Rect(x, y, iw, 24f), T("YourAddress")); GUI.color = Color.white;
   y += 26f;
   var addresses = Session.LocalAddresses();
   if (addresses.Count == 0) y += Colored(new Rect(x + 108f, y, iw - 108f, 40f), T("NoAddress"), Warn) + 6f;
   foreach (var a in addresses.Take(3)) { CopyRow(new Rect(x, y, iw, 26f), JoinHelpers.KindText(JoinHelpers.Classify(a)), a); y += 28f; }
   GUI.color = Subtle; Widgets.Label(new Rect(x, y + 3f, 130f, 24f), T("Host.OwnAddress")); GUI.color = Color.white;
   string typed = Widgets.TextField(new Rect(x + 132f, y, iw - 132f - 30f, 28f), cfg.customAddress ?? "").Trim();
   if (typed.Length <= 120) cfg.customAddress = typed;
   if (cfg.customAddress.Length > 0) CopyButton(new Rect(x + iw - 24f, y + 3f, 22f, 22f), cfg.customAddress);
   y += 30f;
   var kind = JoinHelpers.Classify(JoinHelpers.SplitPort(cfg.customAddress).Item1);
   if (kind != JoinHelpers.Kind.Empty) { Text.Font = GameFont.Tiny; Colored(new Rect(x + 132f, y, iw - 132f, 20f), JoinHelpers.KindText(kind), JoinHelpers.KindColor(kind)); Text.Font = GameFont.Small; y += 20f; }
   y += Hint(new Rect(x, y, iw, 80f), T("Host.OwnAddressHint")) + 8f;
  }
  if (!cfg.allowIp && !(cfg.allowSteam && steamUp)) y += Colored(new Rect(0f, y, w, 40f), T("Host.NoWay"), Bad) + 8f;
  y += 6f;

  // Who enters.
  GUI.color = Accent; Widgets.Label(new Rect(0f, y, w, 24f), T("Host.Admission")); GUI.color = Color.white; y += 26f;
  Widgets.CheckboxLabeled(new Rect(0f, y, w, 28f), T("Host.AutoKnown"), ref cfg.autoAdmitKnown, placeCheckboxNearText: true);
  y += 28f;
  int knownCount = HostAdmission.KnownCount;
  float kh = Hint(new Rect(24f, y + 2f, w - 24f - 150f, 40f), T("Host.KnownCount", knownCount));
  if (knownCount > 0 && Widgets.ButtonText(new Rect(w - 140f, y, 140f, 26f), T("Host.ForgetKnown")))
   Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(T("Host.ForgetKnownConfirm", knownCount), HostAdmission.ForgetAll, true));
  y += Math.Max(28f, kh + 4f);
  Widgets.CheckboxLabeled(new Rect(0f, y, w, 28f), T("Host.AskNew"), ref cfg.askNewGuests, placeCheckboxNearText: true);
  y += 28f;
  y += Hint(new Rect(24f, y, w - 24f, 60f), T(cfg.askNewGuests ? "Host.AskNewHint" : "Host.NoAskHint")) + 8f;
  if (cfg.steamVisibility == SteamTransport.VisibleAsk && cfg.allowSteam && steamUp && !cfg.askNewGuests) y += Colored(new Rect(0f, y, w, 40f), T("Host.AskNeeded"), Warn) + 6f;
  bool hideBefore = cfg.hideSetup;
  Widgets.CheckboxLabeled(new Rect(0f, y, w, 28f), T("Host.HideSetup"), ref cfg.hideSetup, placeCheckboxNearText: true);
  y += 28f;
  y += Hint(new Rect(24f, y, w - 24f, 60f), T("Host.HideSetupHint")) + 8f;
  if (hideBefore != cfg.hideSetup) try { cfg.Write(); } catch { }
  hostHeight = y + 10f;
  Widgets.EndScrollView();

  if (before != cfg.allowSteam || beforeIp != cfg.allowIp || beforeAuto != cfg.autoAdmitKnown || beforeAsk != cfg.askNewGuests || beforeVis != cfg.steamVisibility || beforeAddr != cfg.customAddress)
   try { cfg.Write(); } catch { }

  bool canHost = cfg.allowIp || (cfg.allowSteam && steamUp);
  if (error.Length > 0) Colored(new Rect(r.x, r.yMax - ButtonHeight - 50f, r.width, 44f), Session.LocalizeLines(error), Bad);
  if (BigButton(new Rect(r.x + r.width / 2f - 150f, r.yMax - ButtonHeight, 300f, ButtonHeight), inGame ? T("HostColony") : T("OpenLobby"), canHost)) {
   int p = DefaultPort;
   if (cfg.allowIp && (!int.TryParse(port, out p) || p < 1024 || p > 65535)) { error = T("BadPort"); return; }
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
  for (int i = 0; i < list.Count; i++) { heights[i] = Math.Max(22f, Text.CalcHeight(EntryText(list[i]), textW) + 2f) + GapAbove(list, i) + GapBelow(list, i); total += heights[i]; }
  var view = new Rect(0f, 0f, outer.width - 16f, Math.Max(total, outer.height));
  bool atBottom = consoleScroll.y >= view.height - outer.height - 40f;
  if (consoleSeen != CoopConsole.Version) { if (atBottom || consoleSeen < 0) consoleScroll.y = float.MaxValue; consoleSeen = CoopConsole.Version; }
  Widgets.BeginScrollView(outer, ref consoleScroll, view);
  float y = 0f;
  // Nothing to show here (no RimCoop problems on the "Problems" tab, or no lines at all): say plainly that all is well.
  if (list.Count == 0) { GUI.color = Good; Widgets.Label(new Rect(8f, 4f, view.width - 16f, 40f), "✓ " + T("Console.AllGood")); GUI.color = Color.white; }
  // Desync lines that follow one another are one block: a faint purple background, space above and below the whole block.
  float blockTop = -1f;
  for (int i = 0; i < list.Count; i++) {
   var e = list[i];
   // Errors and desyncs stand apart: their own colour and space around them.
   float above = GapAbove(list, i), below = GapBelow(list, i);
   if (e.Category == "DESYNC" && blockTop < 0f) blockTop = y + above;
   GUI.color = Subtle;
   Widgets.Label(new Rect(4f, y + above, 66f, 22f), e.Time.ToString("HH:mm:ss"));
   GUI.color = e.Category == "ERROR" ? ErrorRed : e.Category == "DESYNC" ? DesyncPurple : e.Level >= 3 ? Bad : e.Level == 2 ? Warn : e.Level == 1 ? Color.white : Subtle;
   Widgets.Label(new Rect(70f, y + above, textW, heights[i] - above - below), EntryText(e));
   GUI.color = Color.white;
   y += heights[i];
   if (blockTop >= 0f && below > 0f) {
    Widgets.DrawBoxSolid(new Rect(0f, blockTop - 4f, view.width, y - below - blockTop + 8f), new Color(DesyncPurple.r, DesyncPurple.g, DesyncPurple.b, 0.12f));
    blockTop = -1f;
   }
  }
  Widgets.EndScrollView();
  GUI.color = Subtle;
  string note = Time.realtimeSinceStartup - copiedAt < 2.5f ? T("Console.Copied") : T("Console.LogFile", CoopLog.FilePath);
  Text.Font = GameFont.Tiny;
  Widgets.Label(new Rect(r.x, r.yMax - 22f, r.width, 22f), note.Truncate(r.width));
  Text.Font = GameFont.Small;
  GUI.color = Color.white;
 }

 static readonly Color ErrorRed = new Color(1f, 0.25f, 0.25f), DesyncPurple = new Color(0.78f, 0.5f, 1f);
 const float StandGap = 8f;
 static bool Stands(CoopConsole.Entry e) => e.Category == "ERROR" || e.Category == "DESYNC";
 static bool SameBlock(CoopConsole.Entry a, CoopConsole.Entry b) => a.Category == "DESYNC" && b.Category == "DESYNC";
 static float GapAbove(List<CoopConsole.Entry> l, int i) => Stands(l[i]) && !(i > 0 && SameBlock(l[i - 1], l[i])) ? StandGap : 0f;
 static float GapBelow(List<CoopConsole.Entry> l, int i) => Stands(l[i]) && !(i + 1 < l.Count && SameBlock(l[i], l[i + 1])) ? StandGap : 0f;

 static string EntryText(CoopConsole.Entry e) => (e.Category == "HINT" ? "▶ " : "") + e.Text + (e.Count > 1 ? "  (×" + e.Count + ")" : "");

 // ---- join ----

 void DrawJoin(Rect r) {
  bool inGame = Current.ProgramState == ProgramState.Playing;
  float y = r.y;
  bool busy = Session.Busy || Session.CurrentStage == Session.Stage.Retrying || (Session.Connected && !InLobby);
  if (SteamTransport.Available) y = DrawSteamFriends(new Rect(r.x, y, r.width, 150f), busy || inGame) + 10f;
  y += Hint(new Rect(r.x, y, r.width, 60f), T(SteamTransport.Available ? "JoinIntroSteam" : "JoinIntro")) + 10f;

  // An invitation copied from the host (or any message with an address and a code).
  var paste = new Rect(r.x, y, 230f, 30f);
  TooltipHandler.TipRegion(paste, T("JoinPasteTip"));
  if (Widgets.ButtonText(paste, T("JoinPaste")) && !busy) PasteInvite();
  if (pasteNote.Length > 0) Colored(new Rect(paste.xMax + 10f, y + 5f, r.width - paste.width - 10f, 24f), pasteNote.Truncate(r.width - paste.width - 10f), pasteNoteColor);
  y += 38f;

  var recent = JoinHelpers.RecentHosts();
  if (recent.Count > 0) {
   GUI.color = Subtle; Widgets.Label(new Rect(r.x, y, r.width, 24f), T("JoinRecent")); GUI.color = Color.white;
   y += 24f;
   for (int i = 0; i < recent.Count && i < 3; i++) {
    var h = recent[i];
    var row = new Rect(r.x, y, r.width, 26f);
    if (i % 2 == 1) Widgets.DrawLightHighlight(row);
    Widgets.DrawHighlightIfMouseover(row);
    string label = h.Address + (SteamTransport.TryParseAddress(h.Address, out _) ? "" : ":" + h.Port);
    Widgets.Label(new Rect(row.x + 6f, row.y + 3f, row.width * 0.5f, 24f), label.Truncate(row.width * 0.5f));
    GUI.color = Subtle;
    Widgets.Label(new Rect(row.x + row.width * 0.5f, row.y + 3f, row.width * 0.5f - 130f, 24f), (h.When == DateTime.MinValue ? "" : h.When.ToString("g")).Truncate(row.width * 0.5f - 130f));
    GUI.color = Color.white;
    // A click on the row fills the fields; "Join" goes in at once: a host that knows this player lets it in
    // without the code (or asks its player), the code typed below is sent too.
    var fill = new Rect(row.x, row.y, row.width - 130f, row.height);
    TooltipHandler.TipRegion(fill, T("JoinRecentFill"));
    if (Widgets.ButtonInvisible(fill) && !busy) { JoinAddress = h.Address; JoinPort = h.Port; pasteNote = ""; JoinHelpers.ResetProbe(); error = ""; }
    var go = new Rect(row.xMax - 124f, row.y + 1f, 96f, 24f);
    TooltipHandler.TipRegion(go, T("JoinRecentGoTip"));
    if (Widgets.ButtonText(go, T("Join"), active: !busy && !inGame) && !busy && !inGame) {
     JoinAddress = h.Address; JoinPort = h.Port; pasteNote = ""; JoinHelpers.ResetProbe(); error = "";
     bool viaSteam = SteamTransport.TryParseAddress(h.Address, out _);
     try {
      RimCoopSettings.Current.Write();
      Session.Join(h.Address, viaSteam || !int.TryParse(h.Port, out int hp) ? 0 : hp, JoinCode);
      if (RimCoopSettings.Current.rememberHosts) JoinHelpers.Remember(h.Address, h.Port);
     } catch (Exception e) { error = e.Message; }
    }
    var remove = new Rect(row.xMax - 24f, row.y + 2f, 22f, 22f);
    TooltipHandler.TipRegion(remove, T("JoinRecentForget"));
    if (Widgets.ButtonImage(remove, TexButton.Delete)) JoinHelpers.Forget(h);
    y += 28f;
   }
   y += 6f;
  }

  const float labelW = 150f;
  GUI.color = Subtle; Widgets.Label(new Rect(r.x, y + 3f, labelW, 24f), T("HostAddress")); GUI.color = Color.white;
  string typed = Widgets.TextField(new Rect(r.x + labelW + 2f, y, r.width - labelW - 2f, 28f), JoinAddress ?? "").Trim();
  if (typed != JoinAddress) { JoinAddress = typed; JoinHelpers.ResetProbe(); }
  y += 30f;
  var (address, portInAddress) = JoinHelpers.SplitPort(JoinAddress ?? "");
  var kind = JoinHelpers.Classify(address);
  bool steam = kind == JoinHelpers.Kind.Steam;
  if (kind != JoinHelpers.Kind.Empty) {
   string note = JoinHelpers.KindText(kind) + (portInAddress != null ? " · " + T("JoinPortFromAddress", portInAddress) : "");
   Text.Font = GameFont.Tiny;
   Colored(new Rect(r.x + labelW + 4f, y, r.width - labelW - 4f, 20f), note.Truncate(r.width - labelW - 4f), JoinHelpers.KindColor(kind));
   Text.Font = GameFont.Small;
  }
  y += 22f;
  if (!steam) {
   GUI.color = Subtle; Widgets.Label(new Rect(r.x, y + 3f, labelW, 24f), T("Port")); GUI.color = Color.white;
   if (portInAddress != null) { GUI.color = Subtle; Widgets.Label(new Rect(r.x + labelW + 2f, y + 3f, 100f, 24f), portInAddress); GUI.color = Color.white; }
   else {
    string port = Digits(Widgets.TextField(new Rect(r.x + labelW + 2f, y, 100f, 28f), JoinPort ?? ""), 5);
    if (port != JoinPort) { JoinPort = port; JoinHelpers.ResetProbe(); }
    if (JoinPort != JoinHelpers.DefaultPort.ToString() && Widgets.ButtonText(new Rect(r.x + labelW + 110f, y, 110f, 28f), T("JoinPortDefault", JoinHelpers.DefaultPort))) { JoinPort = JoinHelpers.DefaultPort.ToString(); JoinHelpers.ResetProbe(); }
   }
   y += 36f;
  }
  string effectivePort = portInAddress ?? JoinPort ?? "";
  GUI.color = Subtle; Widgets.Label(new Rect(r.x, y + 3f, labelW, 24f), T("RoomCode")); GUI.color = Color.white;
  Text.Font = GameFont.Medium;
  JoinCode = Digits(Widgets.TextField(new Rect(r.x + labelW + 2f, y, 140f, 34f), JoinCode), 6);
  Text.Font = GameFont.Small;
  Hint(new Rect(r.x + labelW + 152f, y, r.width - labelW - 152f, 40f), T("JoinCodeOptional"));
  y += 42f;
  var remember = new Rect(r.x, y, r.width, 26f);
  Widgets.CheckboxLabeled(remember, T("JoinRememberHosts"), ref RimCoopSettings.Current.rememberHosts, placeCheckboxNearText: true);
  TooltipHandler.TipRegion(remember, T("JoinRememberHostsTip"));
  y += 30f;

  // What is still missing, in one line; the join button works once nothing is.
  string problem = kind == JoinHelpers.Kind.Empty ? T("NeedAddress")
   : kind == JoinHelpers.Kind.Bad ? T("Addr.Bad")
   : !steam && !JoinHelpers.ValidPort(effectivePort) ? T("BadPort")
   : JoinCode.Length != 0 && JoinCode.Length != 6 ? T("NeedCode") : "";

  // Does the host answer at all? (Address and port only: the code and the mods are checked when joining.)
  if (!steam) {
   bool canProbe = kind != JoinHelpers.Kind.Empty && kind != JoinHelpers.Kind.Bad && JoinHelpers.ValidPort(effectivePort) && !busy;
   var check = new Rect(r.x, y, 200f, 28f);
   TooltipHandler.TipRegion(check, T("JoinCheckTip"));
   if (Widgets.ButtonText(check, T("JoinCheck"), active: canProbe) && canProbe) JoinHelpers.StartProbe(address, int.Parse(effectivePort));
   string target = address + ":" + effectivePort;
   var area = new Rect(check.xMax + 10f, y, r.width - check.width - 10f, 60f);
   switch (JoinHelpers.ProbeState) {
    case JoinHelpers.Probe.Checking: Status(new Rect(area.x, y + 2f, area.width, 24f), T("JoinChecking", JoinHelpers.ProbeTarget), Warn); y += 34f; break;
    case JoinHelpers.Probe.Answers when JoinHelpers.ProbeTarget == target: Status(new Rect(area.x, y + 2f, area.width, 24f), T("JoinCheckOk", target), Good); y += 34f; break;
    case JoinHelpers.Probe.Silent when JoinHelpers.ProbeTarget == target: y += Math.Max(34f, Colored(new Rect(area.x, y + 4f, area.width, 80f), T("JoinCheckFail", target), Bad) + 8f); break;
    default: y += 34f; break;
   }
  }
  y += Hint(new Rect(r.x, y, r.width, 60f), T("SameModsHint")) + 8f;

  if (busy) {
   var (text, color) = StageText();
   var scene = Session.JoinStage switch {
    Session.JoinStep.Downloading => LoadingMascot.Scene.Transfer,
    Session.JoinStep.Loading => LoadingMascot.Scene.Restore,
    _ => LoadingMascot.Scene.Signal,
   };
   const float mascotWidth = 76f;
   float statusWidth = r.width - mascotWidth - 8f;
   float mascotHeight = Mathf.Clamp(r.yMax - ButtonHeight - y - 4f, 0f, 58f);
   LoadingMascot.Draw(new Rect(r.xMax - mascotWidth, y, mascotWidth, mascotHeight), scene);
   Status(new Rect(r.x, y, statusWidth, 24f), text, color);
   y += 26f;
   if (Session.JoinDetail.Length > 0 && Session.CurrentStage != Session.Stage.Retrying) {
    if (Session.JoinFraction >= 0f) { Widgets.FillableBar(new Rect(r.x + 16f, y, statusWidth - 16f, 14f), Session.JoinFraction); y += 20f; }
    y += Colored(new Rect(r.x + 16f, y, statusWidth - 16f, 96f), Session.JoinDetail, Session.JoinStalled ? Warn : Subtle) + 4f;
   }
   if (Session.CurrentStage == Session.Stage.Retrying && Session.Status.Length > 0) Hint(new Rect(r.x + 16f, y, statusWidth - 16f, 60f), Session.Localize(Session.Status));
  } else if (error.Length > 0) Colored(new Rect(r.x, y, r.width, 44f), Session.LocalizeLines(error), Bad);
  else if (Session.JoinRefused.Length > 0) {
   bool fixable = Session.ModDiff != null && Session.HostModList != null;
   float bottom = r.yMax - ButtonHeight - 10f - (fixable ? 40f : 0f);
   Colored(new Rect(r.x, y, r.width, bottom - y), T("JoinRefused") + "\n" + RefusalText(), Bad);
   if (fixable && Widgets.ButtonText(new Rect(r.x, bottom, Math.Min(r.width, 420f), 34f), T("ModSync.Open")))
    Find.WindowStack.Add(new Dialog_ModSync(Session.HostModList!, Session.ModDiff!));
  } else if (problem.Length > 0 && kind != JoinHelpers.Kind.Empty) Colored(new Rect(r.x, r.yMax - ButtonHeight - 28f, r.width, 24f), problem, Subtle);

  var button = new Rect(r.x + r.width / 2f - 150f, r.yMax - ButtonHeight, 300f, ButtonHeight);
  bool enter = joinOnEnter; joinOnEnter = false;
  if (inGame) { Hint(new Rect(r.x, button.y - 30f, r.width, 28f), T("JoinFromMenu")); BigButton(button, T("Join"), false); return; }
  if (busy) { if (BigButton(button, T("Cancel"))) Session.Stop(); return; }
  if (!BigButton(button, T("Join"), problem.Length == 0) && !(enter && problem.Length == 0)) return;
  int p = 0;
  if (!steam) p = int.Parse(effectivePort);
  try {
   JoinAddress = address; if (!steam) JoinPort = effectivePort;
   RimCoopSettings.Current.Write();
   Session.Join(address, p, JoinCode); error = ""; pasteNote = "";
   if (RimCoopSettings.Current.rememberHosts) JoinHelpers.Remember(address, steam ? "" : effectivePort);
  }
  catch (Exception e) { error = e.Message; }
 }

 // Enter on the join tab joins (the window does not close on Enter).
 bool joinOnEnter;
 public override void OnAcceptKeyPressed() {
  if (joinTab && !consoleTab && !InLobby) { joinOnEnter = true; Event.current?.Use(); }
 }

 string pasteNote = "";
 Color pasteNoteColor = Color.white;

 void PasteInvite() {
  var invite = JoinHelpers.ParseInvite(GUIUtility.systemCopyBuffer ?? "");
  if (invite == null) { pasteNote = T("JoinPasteNothing"); pasteNoteColor = Bad; return; }
  JoinAddress = invite.Address;
  if (invite.Port.Length > 0) JoinPort = invite.Port;
  if (invite.Code.Length > 0) JoinCode = invite.Code;
  JoinHelpers.ResetProbe(); error = "";
  pasteNote = invite.Code.Length > 0 ? T("JoinPasted") : T("JoinPastedNoCode");
  pasteNoteColor = invite.Code.Length > 0 ? Good : Warn;
  Click();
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

 /// <summary>What a friend is doing, as shown beside their name.</summary>
 static string FriendState(SteamTransport.Friend f) {
  switch (f.State) {
   case "HostLobby": return T("FriendState.HostLobby");
   case "GuestLobby": return T("FriendState.GuestLobby");
   case "GuestLoading": return T("FriendState.GuestLoading");
   case "HostColony": case "GuestColony": case "Solo": return T("FriendState.InGame");
   default: return T("FriendState.InRimWorld");
  }
 }

 static Vector2 friendsScroll;

 /// <summary>Friends in RimWorld and what they are doing; those hosting have a Join button. Returns the y below.</summary>
 float DrawSteamFriends(Rect r, bool disabled) {
  var playing = SteamFriendsNow().Where(f => f.InRimWorld).ToList();
  float height = 34f + Math.Max(1, Math.Min(3, playing.Count)) * 32f;
  var box = Section(new Rect(r.x, r.y, r.width, height), T("SteamFriendsHosting"));
  if (playing.Count == 0) { Hint(new Rect(box.x, box.y + 4f, box.width, 28f), T("SteamNoneHosting")); return box.yMax; }
  // Three rows are visible; the rest are reached by scrolling.
  var outer = new Rect(box.x, box.y, box.width, Math.Min(3, playing.Count) * 32f);
  var view = new Rect(0f, 0f, outer.width - (playing.Count > 3 ? 16f : 0f), playing.Count * 32f);
  Widgets.BeginScrollView(outer, ref friendsScroll, view);
  float y = 0f;
  foreach (var f in playing) {
   float nameWidth = (view.width - 150f) * 0.5f;
   Widgets.Label(new Rect(4f, y + 5f, nameWidth - 8f, 24f), f.Name.Truncate(nameWidth - 8f));
   GUI.color = Subtle;
   Widgets.Label(new Rect(nameWidth, y + 5f, nameWidth, 24f), FriendState(f).Truncate(nameWidth));
   GUI.color = Color.white;
   if (f.Hosting && Widgets.ButtonText(new Rect(view.width - 140f, y, 140f, 28f), T("Join"), active: !disabled) && !disabled) {
    JoinAddress = SteamTransport.AddressPrefix + f.Id; JoinCode = f.Code;
    try { RimCoopSettings.Current.Write(); Session.Join(JoinAddress, 0, f.Code); error = ""; } catch (Exception e) { error = e.Message; }
   }
   y += 32f;
  }
  Widgets.EndScrollView();
  return box.yMax;
 }

 /// <summary>The host's invitation through Steam: a menu of friends, each gets a message with a Join button.</summary>
 static void InviteSteamFriend() {
  var list = SteamTransport.Friends().Where(f => !f.Hosting).ToList();
  if (list.Count == 0) { Messages.Message(T("SteamNoFriends"), MessageTypeDefOf.RejectInput, false); return; }
  var options = list.Take(40).Select(f => new FloatMenuOption(f.Name + (f.InRimWorld ? " · " + FriendState(f) : ""), () => {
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
  float top = rect.y + 70f, h = rect.height - 70f, left = 340f;

  // Invite and players.
  float inviteHeight = SteamTransport.Available ? 226f : 190f;
  var invite = Section(new Rect(rect.x, top, left, inviteHeight), T("InviteFriends"));
  float y = invite.y;
  CopyRow(new Rect(invite.x, y, invite.width, 36f), T("RoomCode"), state?.Code ?? code, big: true); y += 40f;
  string address = InviteAddress();
  if (RimCoopSettings.Current.allowIp) {
   CopyRow(new Rect(invite.x, y, invite.width, 26f), T("Address"), address.Length > 0 ? address : "—"); y += 28f;
   CopyRow(new Rect(invite.x, y, invite.width, 26f), T("Port"), (state?.Port ?? 0).ToString()); y += 30f;
   string inviteText = T("InviteText", address.Length > 0 ? address : "?", (state?.Port ?? 0) + " · " + (state?.Code ?? ""));
   if (Widgets.ButtonText(new Rect(invite.x, y, invite.width, 28f), T("CopyInvite"))) { GUIUtility.systemCopyBuffer = inviteText; Messages.Message(T("Copied", inviteText), MessageTypeDefOf.SilentInput, false); }
  } else { Hint(new Rect(invite.x, y, invite.width, 56f), T("Host.IpOffNote")); y += 58f; }
  if (SteamTransport.Available && RimCoopSettings.Current.allowSteam && Widgets.ButtonText(new Rect(invite.x, y + 34f, invite.width, 28f), T("SteamInvite"))) InviteSteamFriend();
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
  string what = !string.IsNullOrEmpty(state.Save) ? T("HostPickedSave", state.Save) : state.PageType.Length > 0 && state.Page.Length > 0 ? T("HostIsOn", state.Page) : T("HostChoosing");
  var page = Section(new Rect(rect.x, top, mw, h), what);
  if (SetupMirror.CanShow(state) && Widgets.ButtonText(new Rect(page.xMax - 200f, top - 4f, 200f, 26f), T("SetupMirrorOpen"))) SetupMirror.Resume();
  if (state.PageType.Length == 0) DrawHostChoiceCopy(page, state);
  else {
   float y = page.y + 8f;
   y += Hint(new Rect(page.x + 8f, y, page.width - 16f, 60f), T("HostSetsUp")) + 12f;
   if (state.Summary.Length > 0) Widgets.Label(new Rect(page.x + 8f, y, page.width - 16f, page.yMax - y), Session.LocalizeLines(state.Summary));
  }
  float sx = rect.x + mw + 16f;
  DrawPlayers(new Rect(sx, top, side, 200f));
  DrawChat(new Rect(sx, top + 210f, side, h - 210f), state);
 }

 Vector2 hostSavesScroll;

 /// <summary>Guest: the host's "choose the colony" panel as the host sees it — new colony or a save, the host's pick highlighted. Only the host chooses.</summary>
 void DrawHostChoiceCopy(Rect r, LobbyState state) {
  float y = r.y;
  y += Hint(new Rect(r.x, y, r.width, 40f), T("HostChoiceCopyHint")) + 8f;
  BigButton(new Rect(r.x, y, r.width, ButtonHeight), T("NewColony"), false);
  y += ButtonHeight + 12f;
  GUI.color = Subtle; Widgets.Label(new Rect(r.x, y, r.width, 24f), T("OrLoadSave")); GUI.color = Color.white;
  y += 26f;
  var saves = (state.Saves ?? "").Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(l => { int t = l.IndexOf('\t'); return t < 0 ? (l, "") : (l.Substring(0, t), l.Substring(t + 1)); }).ToList();
  var list = new Rect(r.x, y, r.width, r.yMax - y - ButtonHeight - 12f);
  var view = new Rect(0f, 0f, list.width - 16f, Math.Max(list.height, saves.Count * 32f));
  Widgets.BeginScrollView(list, ref hostSavesScroll, view);
  for (int i = 0; i < saves.Count; i++) {
   var row = new Rect(0f, i * 32f, view.width, 30f);
   bool selected = saves[i].Item1 == state.Save;
   if (selected) Widgets.DrawHighlightSelected(row); else if (i % 2 == 1) Widgets.DrawLightHighlight(row);
   Widgets.Label(new Rect(row.x + 6f, row.y + 4f, row.width * 0.62f, 24f), saves[i].Item1.Truncate(row.width * 0.62f));
   GUI.color = Subtle; Text.Anchor = TextAnchor.UpperRight;
   Widgets.Label(new Rect(row.x + row.width * 0.62f, row.y + 4f, row.width * 0.38f - 6f, 24f), saves[i].Item2);
   Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white;
  }
  if (saves.Count == 0) Hint(new Rect(6f, 4f, view.width - 12f, 60f), T("NoSaves"));
  Widgets.EndScrollView();
  bool picked = !string.IsNullOrEmpty(state.Save);
  BigButton(new Rect(r.x, r.yMax - ButtonHeight, r.width, ButtonHeight), picked ? T("LoadSave", state.Save) : T("PickSave"), false);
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
  string text = Session.LobbyInput;
  lobbyChat.Draw(new Rect(inner.x, inner.y, inner.width, inner.height - 38f), new Rect(inner.x, inner.yMax - 30f, inner.width, 30f), (IList<LobbyLine>?)state?.Chat ?? new List<LobbyLine>(), ref text);
  Session.LobbyInput = text;
 }
}
}
