using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// Shared decisions in co-op, the way co-op games usually handle them:
///
/// - A window the game opens by itself (an incident offer, naming the colony or a newborn) does not pop
///   up on anyone's screen. Every player gets an entry in the decisions panel and opens it when they
///   want; the first answer in the shared queue decides, later answers are refused, and the other
///   players' windows close with a message saying who chose what.
/// - Soft lock: while a player has a shared window open (such a decision, a letter, trade, comms), the
///   other players see "X is answering…". It is not a real lock: closing the window clears it.
/// - Nothing pauses the game for everyone silently. With the host's "pause for decisions" setting on,
///   the shared clock stops while a decision waits or someone answers one, and everyone sees why.
///
/// Presence goes through the shared queue like any command but never touches the simulation.
/// </summary>
internal static class Decisions {
 sealed class RefEq : IEqualityComparer<Window> { public bool Equals(Window a, Window b) => ReferenceEquals(a, b); public int GetHashCode(Window o) => RuntimeHelpers.GetHashCode(o); }

 internal sealed class Pending { public string Key = ""; public Window Window = null!; public string Label = ""; }
 internal sealed class Presence { public string Player = "", Label = "", Scope = ""; public bool Local; }

 static readonly List<Pending> pending = new List<Pending>();
 static readonly Dictionary<string, Presence> presence = new Dictionary<string, Presence>();
 static readonly Dictionary<Window, string> announced = new Dictionary<Window, string>(new RefEq());
 static readonly List<string> outbox = new List<string>();
 static readonly Dictionary<string, string> names = new Dictionary<string, string>();
 static Game? game;

 /// <summary>The session ended: nothing keeps the old game's windows.</summary>
 internal static void Release() { game = null; pending.Clear(); presence.Clear(); announced.Clear(); outbox.Clear(); }

 static void Check() {
  if (ReferenceEquals(game, Current.Game)) return;
  game = Current.Game; pending.Clear(); presence.Clear(); announced.Clear(); outbox.Clear();
 }

 internal static IReadOnlyList<Pending> PendingList { get { Check(); return pending; } }
 internal static IEnumerable<KeyValuePair<string, Presence>> Present { get { Check(); return presence; } }
 internal static bool AnyWaiting { get { Check(); return pending.Count > 0 || presence.Count > 0; } }

 /// <summary>This player's name as others see it.</summary>
 internal static string PlayerName => Session.PlayerName;

 /// <summary>The name a player sent with their commands, by command scope.</summary>
 internal static string NameOf(string scope, string fallback = "Another player") => names.TryGetValue(scope, out var n) ? n : fallback;
 internal static void NoteName(string scope, string name) { if (!string.IsNullOrEmpty(scope) && !string.IsNullOrEmpty(name)) names[scope] = name; }

 // ---- pending windows (simulation) ----

 internal static void AddPending(Window window, string key, string label) {
  Check();
  pending.RemoveAll(p => p.Key == key);
  pending.Add(new Pending { Key = key, Window = window, Label = label });
#if RIMCOOP_QA
  Log.Message("[RimCoop QA DECISION] pending " + key + " '" + label + "'");
#endif
 }

 internal static bool IsPending(string key) { Check(); return pending.Any(p => p.Key == key); }
 internal static Pending? PendingFor(Window window) { Check(); return pending.FirstOrDefault(p => ReferenceEquals(p.Window, window)); }

 /// <summary>The decision is answered or gone: drop it and close this player's window for it.</summary>
 internal static void Resolve(string key, bool closeWindow = true) {
  Check();
  foreach (var p in pending.Where(p => p.Key == key).ToList()) {
   pending.Remove(p);
   if (closeWindow && Find.WindowStack.IsOpen(p.Window)) p.Window.Close(false);
  }
  presence.Remove(key);
#if RIMCOOP_QA
  Log.Message("[RimCoop QA DECISION] resolved " + key);
#endif
 }

 /// <summary>A naming window is typed into, so one player at a time holds it; the first in the shared queue wins.</summary>
 static bool Exclusive(string key) => key.StartsWith("name:", StringComparison.Ordinal) || key.StartsWith("pawnname:", StringComparison.Ordinal);

 /// <summary>Another player holds this window: it cannot be opened here until they close it.</summary>
 internal static bool TakenByAnother(string key) => Exclusive(key) && PresenceOf(key) is { Local: false };
 /// <summary>This player has read an information window: it leaves their panel only; the others keep theirs.</summary>
 internal static void Forget(Window window) { Check(); pending.RemoveAll(p => ReferenceEquals(p.Window, window)); }

 internal static void Open(Pending p) {
  if (Find.WindowStack.IsOpen(p.Window) || TakenByAnother(p.Key)) return;
  Find.WindowStack.Add(p.Window);
 }

 // ---- presence (soft lock) ----

 /// <summary>A window opened on this player's screen.</summary>
 internal static void OnOpened(Window window) {
  if (!Session.LockstepInputActive) return;
  Check();
  var key = DialogSync.KeyOf(window, out string label);
  if (key == null || announced.ContainsKey(window)) return;
  announced[window] = key;
  outbox.Add("open\n" + key + "\n" + label);
 }

 internal static void OnClosed(Window window) {
  if (!announced.TryGetValue(window, out var key)) return;
  announced.Remove(window);
  if (Session.LockstepInputActive) outbox.Add("close\n" + key);
 }

 /// <summary>Called every frame: sends presence changes and keeps the panel open while it has entries.</summary>
 internal static void Update() {
  if (Current.ProgramState != ProgramState.Playing || Current.Game == null || !Session.LockstepControllingClock) return;
  Check();
  if (outbox.Count > 0 && EditWatch.Active) {
   foreach (var text in outbox) DialogSync.SubmitPresence(text);
   outbox.Clear();
  }
  if (Find.WindowStack == null) return;
  bool show = pending.Count > 0 || presence.Values.Any(p => !p.Local);
  if (show && !Find.WindowStack.IsOpen<CoopDecisionsWindow>()) Find.WindowStack.Add(new CoopDecisionsWindow());
 }

 internal static string? ApplyPresence(Intent c) {
  Check();
  NoteName(c.Scope, c.Def);
  var parts = (c.Option ?? "").Split('\n');
  if (parts.Length < 2) return "Invalid presence";
  // The host's notice that a player left: nothing of theirs stays open or waited for.
  if (parts[0] == "gone") {
   if (Session.IsHostScope(c.Scope)) Leave(parts[1]);
   return null;
  }
  string key = parts[1];
  if (parts[0] == "open") {
   // Stale: the decision was answered before this player's window was announced.
   if (key.StartsWith("sim:", StringComparison.Ordinal) && !IsPending(key) && !DialogSync.SimDialogOpenable(key)) return null;
   if (key.StartsWith("box:", StringComparison.Ordinal) && !IsPending(key)) return null;
   // Two players pressed "open" together: the second one's window closes again.
   if (Exclusive(key) && presence.TryGetValue(key, out var held) && held.Scope != c.Scope) {
    if (Session.IsLocalScope(c.Scope))
     foreach (var p2 in pending.Where(p => p.Key == key && Find.WindowStack.IsOpen(p.Window)).ToList()) {
      p2.Window.Close(false);
      Messages.Message(CoopUi.T("IsAnswering", held.Player), MessageTypeDefOf.RejectInput, false);
     }
    return null;
   }
   presence[key] = new Presence { Player = c.Def, Label = parts.Length > 2 ? parts[2] : "", Scope = c.Scope, Local = Session.IsLocalScope(c.Scope) };
  } else if (presence.TryGetValue(key, out var p) && p.Scope == c.Scope) presence.Remove(key);
#if RIMCOOP_QA
  Log.Message("[RimCoop QA DECISION] presence " + parts[0] + " " + key + " by '" + c.Def + "' local=" + Session.IsLocalScope(c.Scope));
#endif
  return null;
 }

 static void Leave(string scope) {
  foreach (var key in presence.Where(p => p.Value.Scope == scope).Select(p => p.Key).ToList()) presence.Remove(key);
  Session.ForgetCommander(scope);
  SharedTrade.OwnerLeft(scope);
 }

 internal static Presence? PresenceOf(string key) { Check(); return presence.TryGetValue(key, out var p) ? p : null; }

 /// <summary>Host: the shared clock waits for decisions (host setting).</summary>
 internal static bool HoldsClock => RimCoopSettings.Current.pauseForDecisions && AnyWaiting;
}

/// <summary>Host settings of RimCoop that are saved with the game's mod settings.</summary>
public sealed class RimCoopSettings : ModSettings {
 internal static RimCoopSettings Current = new RimCoopSettings();
 /// <summary>Stop the shared game while a decision waits or a player answers one (off: the game goes on).</summary>
 public bool pauseForDecisions;
 /// <summary>Host: guests may edit the running colony with Character Editor (GuestEdit.cs).</summary>
 public bool guestEditors = true;
 /// <summary>Host: what guests are allowed to do; kept for the next session.</summary>
 public bool guestsMaySpeed = true, guestsMayOrderPawns = true, guestsMayOrderColony = true;
 /// <summary>Host: when the host saves (autosave or from the menu), every guest keeps the same save as its
 /// own separate co-op autosave (on by default; off: the game is saved only on the host).</summary>
 public bool saveForEveryone = true;
 public float frameTickBudgetMs = 8;
 /// <summary>Host: who may use RimCoop's developer tools (DevTools: 0 off, 1 the host only, 2 every player).</summary>
 public int devTools = DevTools.HostOnly;
 /// <summary>Cheats (RimCoop's developer tools and god mode) for this player. Off: the tools are hidden and,
 /// on the host, every player's cheat commands are refused, whatever <see cref="devTools"/> says.</summary>
 public bool cheats = true;
 /// <summary>The name other players see ("" uses the Steam name).</summary>
 public string playerName = "";
 /// <summary>The last host this player joined.</summary>
 public string lastAddress = "", lastPort = "30503";
 /// <summary>"address|port|code" to join again after a restart for the host's mods ("" none).</summary>
 public string pendingJoin = "";
 /// <summary>Hosts this player joined, newest first: "address|port|UTC ticks" per line (at most 5).</summary>
 public string recentHosts = "";
 internal int devToolsPage;
 /// <summary>This player only: the cheat panel on the screen, its place, and the cheats pinned to it.</summary>
 public bool devPanel, devPanelFolded;
 public float devPanelX = 220f, devPanelY = 70f;
 public List<string> devPins = new List<string>();
 /// <summary>This player only, the mod window: preview pictures in the rows, and the order of the disabled list.</summary>
 public bool modPreviews = true;
 /// <summary>The game's own mod window instead of RimCoop's.</summary>
 public bool modClassic;
 public bool modOurClassic;
 /// <summary>RimCoop's mod window with rounded corners (off: square).</summary>
 public bool modRound;
 /// <summary>One line per mod in the mod window.</summary>
 public bool modCompact;
 /// <summary>The player's marks on mods, by package id.</summary>
 public List<string> modFavorites = new List<string>();
 public Dictionary<string, string> modTags = new Dictionary<string, string>(), modNotes = new Dictionary<string, string>();
 public int modSort;
 /// <summary>Host: friends can join through Steam / by IP address (at least one stays on).</summary>
 public bool allowSteam = true, allowIp = true;
 /// <summary>Host: who sees the session in Steam (SteamTransport.VisibleJoin, VisibleAsk, InviteOnly).</summary>
 public int steamVisibility = SteamTransport.VisibleJoin;
 /// <summary>Host: an address typed by the host for invitations (external IP, a domain, a virtual LAN), "" none.</summary>
 public string customAddress = "";
 /// <summary>Host: players let in before enter without the room code; the host is asked before a new player enters.</summary>
 public bool autoAdmitKnown = true, askNewGuests = true;
 /// <summary>Host: guests do not see the colony being created (scenario, storyteller, planet, pawns); they get a waiting screen instead.</summary>
 public bool hideSetup;
 /// <summary>Host: players let in before, "key|name|UTC ticks" per line, newest first.</summary>
 public string knownGuests = "";
 /// <summary>This player's permanent key, made once: the hosts that let this player in recognize it by it.</summary>
 public string guestKey = "";
 /// <summary>Guest: the identity of each host joined by address, "address:port|fingerprint" per line, newest first.</summary>
 public string hostKeys = "";
 /// <summary>Guest: hosts this player was warned about and chose to join, "address:port" per line, newest first.</summary>
 public string warnedHosts = "";
 /// <summary>Guest: hosts joined by address are remembered for one-click joining.</summary>
 public bool rememberHosts = true;
 /// <summary>This player only: other players' cursors and selection frames on the map, and the strip with their names.</summary>
 public bool showCursors = true, showPlayerStrip = true;
 public bool showBatteryCharge = true;
 /// <summary>This player only: the minimap, its size and zoom, and its place (from the right and top edges).</summary>
 public bool showMiniMap = true, miniMapCollapsed;
 public int miniMapSize = 1, miniMapZoom;
 public float miniMapRight = 12f, miniMapTop = 40f;
 // The picture width set by dragging the corner; 0 means the S, M or L chosen by the button.
 public float miniMapSide;
 public bool miniMapAnimals = true;
 /// <summary>This player only: which parts of the minimap show (every one on by default), only the picture, the map style, the markers and the panel.</summary>
 public bool mmTitle = true, mmBtnSettings = true, mmBtnSize = true, mmBtnBare = true, mmBtnCollapse = true, mmStats = true, mmTools = true, mmToolZoom = true, mmToolEnemy = true, mmToolPing = true, mmToolAnimals = true, mmPlayers = true, mmNorth = true, mmReadout = true, mmCameraFrame = true, mmHoverFrame = true, mmInset = true, mmShade = true, mmColonists = true, mmEnemies = true, mmOthers = true, mmFires = true, mmCursors = true, mmPings = true, miniMapBare;
 public int miniMapStyle, mmFrameStyle, mmMarkerStyle;
 /// <summary>This player only: the minimap's design, 0 classic, 1 tactical.</summary>
 public int miniMapTheme;
 public float mmMarkerScale = 1f, mmPanelAlpha = 1f;
 /// <summary>This computer: keep a desync log and write it to files when the games differ.</summary>
 public bool desyncLogs = true;
 /// <summary>Host: copy small differences to the guest instead of reloading everyone.</summary>
 public bool silentRepair = true;
 /// <summary>This player only: RimCoop's picture as the main menu background.</summary>
 public bool menuBackground = true;
 /// <summary>Which of RimCoop's pictures: 0 the first, 1 the second.</summary>
 public int menuPicture;
 /// <summary>This player only: the game's debug log window drawn by RimCoop.</summary>
 public bool prettyConsole = true;
 /// <summary>This player only: the console's theme, 0 the game's buttons and colours, 1 those of the mod window.</summary>
 public int consoleTheme = 1;
 /// <summary>Whether an error may open the console by itself (LogAutoOpen).</summary>
 public bool consoleAutoOpen = true;
 /// <summary>This player only: whether the guide opens on every start (that it was read is the file RimCoop_GuideRead.txt).</summary>
 public bool welcomeEveryStart;
 public override void ExposeData() {
  Scribe_Values.Look(ref modPreviews,"modPreviews",true);
  Scribe_Values.Look(ref modSort,"modSort",0);
  Scribe_Values.Look(ref modClassic,"modClassic",false);
  Scribe_Values.Look(ref modOurClassic,"modOurClassic",false);
  Scribe_Values.Look(ref modRound,"modRound",false);
  Scribe_Values.Look(ref modCompact,"modCompact",false);
  Scribe_Collections.Look(ref modFavorites, "modFavorites", LookMode.Value);
  Scribe_Collections.Look(ref modTags, "modTags", LookMode.Value, LookMode.Value);
  Scribe_Collections.Look(ref modNotes, "modNotes", LookMode.Value, LookMode.Value);
  modFavorites ??= new List<string>();
  modTags ??= new Dictionary<string, string>();
  modNotes ??= new Dictionary<string, string>();
  Scribe_Values.Look(ref desyncLogs, "desyncLogs", true);
  Scribe_Values.Look(ref silentRepair, "silentRepair", true);
  Scribe_Values.Look(ref menuBackground, "menuBackground", true);
  Scribe_Values.Look(ref menuPicture, "menuPicture", 0);
  Scribe_Values.Look(ref prettyConsole, "prettyConsole", true);
  Scribe_Values.Look(ref consoleTheme, "consoleTheme", 1);
  Scribe_Values.Look(ref consoleAutoOpen, "consoleAutoOpen", true);
  Scribe_Values.Look(ref welcomeEveryStart, "welcomeEveryStart", false);
  Scribe_Values.Look(ref pauseForDecisions, "pauseForDecisions", false);
  Scribe_Values.Look(ref guestEditors, "guestEditors", true);
  Scribe_Values.Look(ref guestsMaySpeed, "guestsMaySpeed", true);
  Scribe_Values.Look(ref guestsMayOrderPawns, "guestsMayOrderPawns", true);
  Scribe_Values.Look(ref guestsMayOrderColony, "guestsMayOrderColony", true);
  Scribe_Values.Look(ref saveForEveryone, "saveForEveryone", true);
  Scribe_Values.Look(ref frameTickBudgetMs, "frameTickBudgetMs", 8f);
  Scribe_Values.Look(ref devTools, "devTools", DevTools.HostOnly);
  Scribe_Values.Look(ref cheats, "cheats", true);
  Scribe_Values.Look(ref devToolsPage, "devToolsPage", 0);
  Scribe_Values.Look(ref devPanel, "devPanel", false);
  Scribe_Values.Look(ref devPanelFolded, "devPanelFolded", false);
  Scribe_Values.Look(ref devPanelX, "devPanelX", 220f);
  Scribe_Values.Look(ref devPanelY, "devPanelY", 70f);
  Scribe_Collections.Look(ref devPins, "devPins", LookMode.Value);
  devPins ??= new List<string>();
  Scribe_Values.Look(ref playerName, "playerName", "");
  Scribe_Values.Look(ref lastAddress, "lastAddress", "");
  Scribe_Values.Look(ref lastPort, "lastPort", "30503");
  Scribe_Values.Look(ref pendingJoin, "pendingJoin", "");
  Scribe_Values.Look(ref recentHosts, "recentHosts", "");
  Scribe_Values.Look(ref allowSteam, "allowSteam", true);
  Scribe_Values.Look(ref allowIp, "allowIp", true);
  Scribe_Values.Look(ref steamVisibility, "steamVisibility", SteamTransport.VisibleJoin);
  Scribe_Values.Look(ref customAddress, "customAddress", "");
  Scribe_Values.Look(ref autoAdmitKnown, "autoAdmitKnown", true);
  Scribe_Values.Look(ref askNewGuests, "askNewGuests", true);
  Scribe_Values.Look(ref hideSetup, "hideSetup", false);
  Scribe_Values.Look(ref knownGuests, "knownGuests", "");
  Scribe_Values.Look(ref guestKey, "guestKey", "");
  Scribe_Values.Look(ref hostKeys, "hostKeys", "");
  Scribe_Values.Look(ref warnedHosts, "warnedHosts", "");
  Scribe_Values.Look(ref rememberHosts, "rememberHosts", true);
  Scribe_Values.Look(ref showCursors, "showCursors", true);
  Scribe_Values.Look(ref showPlayerStrip, "showPlayerStrip", true);
  Scribe_Values.Look(ref showBatteryCharge, "showBatteryCharge", true);
  Scribe_Values.Look(ref showMiniMap, "showMiniMap", true);
  Scribe_Values.Look(ref miniMapCollapsed, "miniMapCollapsed", false);
  Scribe_Values.Look(ref miniMapSize, "miniMapSize", 1);
  Scribe_Values.Look(ref miniMapZoom, "miniMapZoom", 0);
  Scribe_Values.Look(ref miniMapRight, "miniMapRight", 12f);
  Scribe_Values.Look(ref miniMapTop, "miniMapTop", 40f);
  Scribe_Values.Look(ref miniMapSide, "miniMapSide", 0f);
  Scribe_Values.Look(ref miniMapAnimals, "miniMapAnimals", true);
  Scribe_Values.Look(ref mmTitle, "mmTitle", true);
  Scribe_Values.Look(ref mmBtnSettings, "mmBtnSettings", true);
  Scribe_Values.Look(ref mmBtnSize, "mmBtnSize", true);
  Scribe_Values.Look(ref mmBtnBare, "mmBtnBare", true);
  Scribe_Values.Look(ref mmBtnCollapse, "mmBtnCollapse", true);
  Scribe_Values.Look(ref mmStats, "mmStats", true);
  Scribe_Values.Look(ref mmTools, "mmTools", true);
  Scribe_Values.Look(ref mmToolZoom, "mmToolZoom", true);
  Scribe_Values.Look(ref mmToolEnemy, "mmToolEnemy", true);
  Scribe_Values.Look(ref mmToolPing, "mmToolPing", true);
  Scribe_Values.Look(ref mmToolAnimals, "mmToolAnimals", true);
  Scribe_Values.Look(ref mmPlayers, "mmPlayers", true);
  Scribe_Values.Look(ref mmNorth, "mmNorth", true);
  Scribe_Values.Look(ref mmReadout, "mmReadout", true);
  Scribe_Values.Look(ref mmCameraFrame, "mmCameraFrame", true);
  Scribe_Values.Look(ref mmHoverFrame, "mmHoverFrame", true);
  Scribe_Values.Look(ref mmInset, "mmInset", true);
  Scribe_Values.Look(ref mmShade, "mmShade", true);
  Scribe_Values.Look(ref mmColonists, "mmColonists", true);
  Scribe_Values.Look(ref mmEnemies, "mmEnemies", true);
  Scribe_Values.Look(ref mmOthers, "mmOthers", true);
  Scribe_Values.Look(ref mmFires, "mmFires", true);
  Scribe_Values.Look(ref mmCursors, "mmCursors", true);
  Scribe_Values.Look(ref mmPings, "mmPings", true);
  Scribe_Values.Look(ref miniMapBare, "miniMapBare", false);
  Scribe_Values.Look(ref miniMapTheme, "miniMapTheme", 0);
  Scribe_Values.Look(ref miniMapStyle, "miniMapStyle", 0);
  Scribe_Values.Look(ref mmFrameStyle, "mmFrameStyle", 0);
  Scribe_Values.Look(ref mmMarkerStyle, "mmMarkerStyle", 0);
  Scribe_Values.Look(ref mmMarkerScale, "mmMarkerScale", 1f);
  Scribe_Values.Look(ref mmPanelAlpha, "mmPanelAlpha", 1f);
 }
}

/// <summary>The decisions panel: decisions the game asks the colony, and who is answering what.</summary>
public sealed class CoopDecisionsWindow : Window {
 const float Row = 28f, Width = 380f;
 public CoopDecisionsWindow() {
  doCloseX = false; closeOnCancel = false; closeOnAccept = false; closeOnClickedOutside = false;
  absorbInputAroundWindow = false; preventCameraMotion = false; forcePause = false; draggable = true;
  layer = WindowLayer.GameUI; soundAppear = null; soundClose = null; doWindowBackground = true;
 }

 int Rows => Decisions.PendingList.Count + Decisions.Present.Count(p => !p.Value.Local && !Decisions.IsPending(p.Key));
 public override Vector2 InitialSize => new Vector2(Width, 60f + Math.Max(1, Rows) * Row);
 protected override void SetInitialSizeAndPosition() {
  // Right side, below the learning helper and above the letters.
  windowRect = new Rect(UI.screenWidth - Width - 10f, Math.Min(250f, UI.screenHeight * 0.28f), InitialSize.x, InitialSize.y).Rounded();
 }

 public override void DoWindowContents(Rect rect) {
  if (Current.Game == null || Rows == 0) { Close(false); return; }
  float wanted = 60f + Rows * Row;
  if (Math.Abs(windowRect.height - wanted) > 1f) windowRect.height = wanted;
  Text.Font = GameFont.Small;
  bool held = Session.Hosting && Decisions.HoldsClock;
  GUI.color = CoopUi.Accent;
  Widgets.Label(new Rect(0f, 0f, rect.width, 24f), held ? CoopUi.T("DecisionsHeld") : CoopUi.T("Decisions"));
  GUI.color = Color.white;
  float y = 28f;
  foreach (var p in Decisions.PendingList.ToList()) {
   var who = Decisions.PresenceOf(p.Key);
   string note = who != null && !who.Local ? "  — " + CoopUi.T("IsAnswering", who.Player) : "";
   Widgets.Label(new Rect(0f, y + 3f, rect.width - 76f, Row), (Session.Localize(p.Label) + note).Truncate(rect.width - 80f));
   if (!Find.WindowStack.IsOpen(p.Window) && !Decisions.TakenByAnother(p.Key) && Widgets.ButtonText(new Rect(rect.width - 70f, y, 70f, Row - 4f), CoopUi.T("Open"))) Decisions.Open(p);
   y += Row;
  }
  // Another player's window: the row opens a copy of it (to watch, or the shared trade window).
  foreach (var e in Decisions.Present.Where(e => !e.Value.Local && !Decisions.IsPending(e.Key)).ToList()) {
   var row = new Rect(0f, y, rect.width, Row);
   if (Mouse.IsOver(row)) Widgets.DrawHighlight(row);
   GUI.color = new Color(0.75f, 0.75f, 0.75f);
   Widgets.Label(new Rect(0f, y + 3f, rect.width - 80f, Row), CoopUi.T("AnsweringWhat", e.Value.Player, Session.Localize(e.Value.Label)).Truncate(rect.width - 84f));
   GUI.color = Color.white;
   TooltipHandler.TipRegion(row, CoopUi.T("DecisionWatchTip", e.Value.Player));
   bool button = Widgets.ButtonText(new Rect(rect.width - 76f, y, 76f, Row - 4f), CoopUi.T("DecisionWatch"));
   if ((button || Widgets.ButtonInvisible(row)) && !DialogSync.ShowAnswering(e.Key, e.Value.Player))
    Messages.Message(CoopUi.T("DecisionWatchNone"), MessageTypeDefOf.RejectInput, false);
   y += Row;
  }
 }
}

[HarmonyPatch(typeof(WindowStack), nameof(WindowStack.Add))]
static class DecisionOpenedPatch {
 static void Postfix(WindowStack __instance, Window window) {
  if (window != null && Session.LockstepControllingClock && __instance.IsOpen(window)) Decisions.OnOpened(window);
 }
}

[HarmonyPatch(typeof(WindowStack), nameof(WindowStack.TryRemove), new[] { typeof(Window), typeof(bool) })]
static class DecisionClosedPatch {
 static void Postfix(Window window, bool __result) { if (__result && window != null) Decisions.OnClosed(window); }
}

/// <summary>
/// A copy of the game's dialog that another player is answering, to watch: the same dialog this player's game
/// holds (unseen) for that decision, drawn without taking clicks or keys. It follows the other player's
/// choices (they reach every peer's dialog) and closes when they finish.
/// </summary>
internal sealed class Dialog_WatchDecision : Window {
 const float Banner = 30f;
 readonly Window target;
 readonly string key, player;
 internal Dialog_WatchDecision(Window target, string key, string player) {
  this.target = target; this.key = key; this.player = player;
  doCloseX = true; closeOnCancel = true; closeOnAccept = false; closeOnClickedOutside = false;
  absorbInputAroundWindow = false; preventCameraMotion = false; forcePause = false; draggable = true;
 }
 public override Vector2 InitialSize { get { var size = target.InitialSize; return new Vector2(size.x, size.y + Banner); } }

 public override void DoWindowContents(Rect rect) {
  if (Decisions.PresenceOf(key) == null && !Decisions.IsPending(key) && !DialogSync.IsResolvedSim(key)) { Close(false); return; }
  var banner = new Rect(rect.x, rect.y, rect.width - 30f, Banner - 6f);
  Widgets.DrawBoxSolid(banner, new Color(0.08f, 0.08f, 0.08f, 0.9f));
  GUI.color = CoopUi.Warn; Widgets.DrawBox(banner);
  Text.Font = GameFont.Small; Text.Anchor = TextAnchor.MiddleCenter;
  Widgets.Label(banner, CoopUi.T("DecisionWatching", player).Truncate(banner.width - 8f));
  Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white;
  var inner = new Rect(rect.x, rect.y + Banner, rect.width, rect.height - Banner);
  var ev = Event.current;
  bool swallow = ev != null && (ev.type == EventType.MouseDown || ev.type == EventType.MouseUp || ev.type == EventType.MouseDrag || ev.type == EventType.KeyDown || ev.type == EventType.KeyUp);
  if (swallow) ev!.type = EventType.Ignore;
  try { Widgets.BeginGroup(inner); target.DoWindowContents(inner.AtZero()); }
  catch (Exception e) { Log.ErrorOnce("[RimCoop] Could not draw the copy of " + key + ": " + e.Message, key.GetHashCode()); Close(false); }
  finally { Widgets.EndGroup(); if (swallow && Event.current != null) Event.current.type = EventType.Used; }
 }
}
}
