using System;
using System.Globalization;
using System.Linq;
using RimCoop.Core;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// While the shared clock is held for a joining player (or for a resync after a desync), every player
/// sees a small window saying why the game stopped and how far the join has got: saving the shared
/// colony, the host reloading it, sending it to the new player (with progress) and waiting for everyone
/// to finish loading. The host works the stage out from its own state and sends it to the guests in the
/// LockState message twice a second; "Running" clears it everywhere.
/// </summary>
public static partial class Session {
 /// <summary>Why the game is held ("" when it is not), the current stage and its progress (0..1, or -1).</summary>
 internal static string PauseTitle = "", PauseStage = "";
 /// <summary>The exact cause of the desync behind this resync, in the player's language ("" when none was found).</summary>
 internal static string PauseCause = "";
 static string lockPauseCause = "", codedCause = "";
 /// <summary>The newest exact cause this player was told about; kept after the resync, for the report.</summary>
 internal static string LastDesyncCause = "";
 internal static float PauseProgress = -1f;
 static float pauseSince = -1f;
 static string lockPauseReason = "";
 static string codedTitle = "", codedStage = "";
 static bool hostPauseAnnounced;
 static float nextPauseBroadcast;
 static string lastLoggedPause = "";
 #if RIMCOOP_QA
 static bool qaFakePause;
 #else
 const bool qaFakePause = false;
 #endif

 internal static float PauseSeconds => pauseSince < 0f ? 0f : Time.realtimeSinceStartup - pauseSince;

 internal static LoadingMascot.Scene PauseMascotScene {
  get {
   if (codedTitle == "@HoldResync") return LoadingMascot.Scene.Resync;
   if (codedStage == "@StageSaving") return LoadingMascot.Scene.Save;
   if (codedStage.StartsWith("@StageSending" + Arg, StringComparison.Ordinal)
    || codedStage.StartsWith("@StageReloadSending" + Arg, StringComparison.Ordinal)) return LoadingMascot.Scene.Transfer;
   if (codedStage == "@StageReloading" || codedStage.StartsWith("@StageWaitingLoad" + Arg, StringComparison.Ordinal))
    return LoadingMascot.Scene.Restore;
   return LoadingMascot.Scene.Signal;
  }
 }

 /// <summary>Which of the three steps (saving, sending, loading) the hold is at; -1 when it is not about the colony.</summary>
 internal static int PauseStep {
  get {
   string stage = codedStage.Split(Arg)[0];
   return stage == "@StageSaving" ? 0 : stage == "@StageReloading" || stage == "@StageReloadSending" || stage == "@StageSending" ? 1 : stage == "@StageWaitingLoad" ? 2 : -1;
  }
 }

 /// <summary>Host: remembers why the clock is about to be held (the first reason wins until it clears).</summary>
 static void HoldReason(string key) { if (lockPauseReason.Length == 0) lockPauseReason = Coded(key); }

 static bool HostHolding() =>
  lockHost != null && guests.Any(p => p.Connected)
  && (lockWaiting.Count > 0 || checkpointWaiting.Count > 0 || checkpointSenders.Count > 0 || checkpointCaptureQueued || lockHostReloadPending || slowGuestName.Length > 0);

 /// <summary>Host: bytes of the colony handed to the network so far and in all (-1 when nothing is being sent).</summary>
 static long sendDone = -1, sendTotal = -1;
 static double sendStartedAt = -1, sendSampleAt, sendSpeed, sendLogAt;
 static long sendSampleBytes, sendLastTotal;
 /// <summary>Host: the speed line under the bar while the colony is being sent ("" otherwise).</summary>
 internal static string HostSendDetail = "";

 static void HostPauseStage(out string stage, out float progress) {
  progress = -1f; sendDone = sendTotal = -1;
  if (lockHostReloadPending) {
   progress = PreSendProgress();
   if (progress >= 0f) { sendDone = (long)(progress * lockPreSentBytes); sendTotal = lockPreSentBytes; }
   stage = progress >= 0f ? Coded("StageReloadSending", "#" + lockPreSent.Count, (int)(progress * 100f) + "% (" + (lockPreSentBytes / 1048576f).ToString("F1", CultureInfo.InvariantCulture) + " MB)")
    : Coded("StageReloading");
   return;
  }
  if (checkpointSenders.Count > 0) {
   long total = 0, done = 0;
   foreach (var sender in checkpointSenders.Values) { total += sender.Data.Length; done += sender.Offset; }
   progress = total > 0 ? (float)done / total : 0f;
   sendDone = done; sendTotal = total;
   stage = Coded("StageSending", "#" + checkpointSenders.Count, (int)(progress * 100f) + "% (" + (done / 1048576f).ToString("F1", CultureInfo.InvariantCulture) + " / " + (total / 1048576f).ToString("F1", CultureInfo.InvariantCulture) + " MB)");
   return;
  }
  if (checkpointCaptureQueued || checkpointWaiting.Count > 0) { stage = Coded("StageSaving"); return; }
  if (lockWaiting.Count == 0 && slowGuestName.Length > 0) { stage = Coded("StageSlowGuest", slowGuestName, slowGuestSeconds.ToString(CultureInfo.InvariantCulture)); return; }
  stage = Coded("StageWaitingLoad", "#" + lockWaiting.Count);
 }

 /// <summary>Host: speed (smoothed over half-second samples), time spent and time left for the colony being sent.</summary>
 static void HostSendTick() {
  double now = Time.realtimeSinceStartup;
  if (sendTotal <= 0 || sendDone < 0) {
   if (sendStartedAt >= 0) CoopLog.Write("NET", "Colony sending finished: " + FormatSize(sendLastTotal) + " in " + FormatDuration(now - sendStartedAt));
   sendStartedAt = -1; sendSpeed = 0; HostSendDetail = "";
   return;
  }
  if (sendStartedAt < 0 || sendDone < sendSampleBytes) { sendStartedAt = now; sendSampleAt = now; sendSampleBytes = sendDone; sendSpeed = 0; }
  if (now - sendSampleAt >= 0.5) {
   double instant = Math.Max(0, sendDone - sendSampleBytes) / (now - sendSampleAt);
   sendSpeed = sendSpeed <= 0 ? instant : sendSpeed * 0.6 + instant * 0.4;
   sendSampleAt = now; sendSampleBytes = sendDone;
  }
  sendLastTotal = sendTotal;
  double elapsed = now - sendStartedAt;
  string speed = sendSpeed > 1 ? FormatSize(sendSpeed) : "…";
  HostSendDetail = sendSpeed > 1 && sendDone < sendTotal
   ? F("Pause.SendStats", speed, FormatDuration(elapsed), FormatDuration((sendTotal - sendDone) / sendSpeed))
   : F("Pause.SendStatsNoEta", speed, FormatDuration(elapsed));
  if (sendSpeed > 1 && sendSpeed < 64 * 1024 && elapsed > 10) HostSendDetail += "\n" + F("Pause.SendSlow");
  if (now >= sendLogAt) { sendLogAt = now + 5; CoopLog.Write("NET", "Sending the colony: " + FormatSize(sendDone) + " / " + FormatSize(sendTotal) + ", " + speed + "/s, " + FormatDuration(elapsed)); }
 }

 // The pause window's texts travel as translation keys with arguments ("@Key\u001farg…"), so each player
 // reads them in their own language. An argument "#n" is a player count.
 const char Arg = '\u001f';
 static string Coded(string key, params string[] args) => "@" + key + (args.Length > 0 ? Arg + string.Join(Arg.ToString(), args) : "");
 internal static string Decoded(string text) {
  if (string.IsNullOrEmpty(text) || text[0] != '@') return text;
  var p = text.Substring(1).Split(Arg);
  string A(int i) => i >= p.Length ? "" : p[i].Length > 1 && p[i][0] == '#' && int.TryParse(p[i].Substring(1), out int n) ? PlayersText(n) : p[i];
  try {
   return p.Length >= 3 ? CoopUi.T(p[0], A(1), A(2)) : p.Length == 2 ? CoopUi.T(p[0], A(1)) : CoopUi.T(p[0]);
  } catch { return p[0]; }
 }

 static string PlayersText(int count) => CoopUi.T("PlayersCount", count);

 static string EncodePause(string title, string stage, float progress) =>
  title + "\n" + stage + "\n" + progress.ToString("R", CultureInfo.InvariantCulture) + "\n" + (title == Coded("HoldResync") ? lockPauseCause : "");

 /// <summary>Host: a desync whose first differing event is known; shown in the resync window to everyone.</summary>
 static void NoteDesyncCause(DesyncCause c) {
  lockPauseCause = string.Join(Arg.ToString(), new[] { "@!", c.Op.ToString(), c.Def, c.Side, c.X + "," + c.Z, c.Tick.ToString(CultureInfo.InvariantCulture), c.OutsideSim ? "1" : "0", c.Via.Replace('\n', ' ') });
  LastDesyncCause = DescribeCause(lockPauseCause);
  CoopConsole.Advise("resyncCause", LastDesyncCause, 5);
 }

 /// <summary>The coded cause in this player's language: object label from its def, action, side, game code.</summary>
 internal static string DescribeCause(string coded) {
  if (string.IsNullOrEmpty(coded) || !coded.StartsWith("@!", StringComparison.Ordinal)) return "";
  try {
   var p = coded.Split(Arg);
   if (p.Length < 8) return "";
   var def = DefDatabase<ThingDef>.GetNamedSilentFail(p[2]);
   string label = def?.LabelCap.ToString() is string l && l.Length > 0 ? l + " (" + p[2] + ")" : p[2];
   string op = p[1] == "+" ? "OpAppeared" : "OpDisappeared";
   string side = p[3] == "host" ? "SideHost" : p[3] == "guest" ? "SideGuest" : "SideBoth";
   string text = p[1] == "*"
    ? ("RimCoop.Desync.CauseStep").Translate(CoopUi.T("Desync." + side), p[5])
    : ("RimCoop.Desync.Cause").Translate(label, CoopUi.T("Desync." + op), CoopUi.T("Desync." + side), p[4], p[5]);
   if (p[6] == "1") text += " " + CoopUi.T("Desync.CauseOutside");
   if (p[7].Length > 0) text += "\n" + CoopUi.T("Desync.CauseVia", p[7]);
   return text;
  } catch { return ""; }
 }

 /// <summary>Guest: a LockState from the host. Paused carries "title\nstage\nprogress".</summary>
 static void ReceivePauseNotice(LockPhase phase, string reason) {
  if (phase == LockPhase.Running) { ClearPauseNotice(); return; }
  var parts = reason.Split('\n');
  SetPauseNotice(parts[0].Length > 0 ? parts[0] : Coded("HostPaused"),
   parts.Length > 1 ? parts[1] : "",
   parts.Length > 2 && float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float p) ? p : -1f,
   parts.Length > 3 ? parts[3] : "");
 }

 static void SetPauseNotice(string title, string stage, float progress, string cause = "") {
  if (pauseSince < 0f) pauseSince = Time.realtimeSinceStartup;
#if RIMCOOP_QA
  if (title != codedTitle && Decoded(title).StartsWith(CoopUi.T("HoldResync"), StringComparison.Ordinal)) QaResyncs++;
#endif
  codedTitle = title; codedStage = stage;
  PauseTitle = Decoded(title); PauseStage = Decoded(stage); PauseProgress = progress;
  if (cause != codedCause) { codedCause = cause; PauseCause = DescribeCause(cause); if (PauseCause.Length > 0) LastDesyncCause = PauseCause; if (PauseCause.Length > 0) Log.Message("[RimCoop] Desync cause shown to players: " + PauseCause.Replace("\n", " "));
  }
  string key = PauseTitle + " | " + (progress >= 0f ? PauseStage.Split(':')[0] : PauseStage);
  if (key != lastLoggedPause) {
   lastLoggedPause = key;
   Log.Message("[RimCoop] Game held for all players: " + PauseTitle + " — " + PauseStage);
#if RIMCOOP_QA
   QaPauseNotices++;
#endif
  }
 }

 #if RIMCOOP_QA
 /// <summary>UI tour: shows (or with an empty title hides) the pause window as players see it.</summary>
 /// <summary>UI tour: the resync window with an exact cause, as every player would see it.</summary>
 internal static void QaShowResync() {
  qaFakePause = true;
  string cause = string.Join(Arg.ToString(), new[] { "@!", "+", "Filth_Blood", "host", "112,87", "8012", "0", "Pawn_HealthTracker.DropBloodFilth<Pawn.PostApplyDamage<DamageWorker_AddInjury.Apply" });
  SetPauseNotice(Coded("HoldResync"), Coded("StageReloadSending", "#1", "64% (0.4 MB)"), 0.64f, cause);
  if (Find.WindowStack.WindowOfType<CoopPauseWindow>() == null) Find.WindowStack.Add(new CoopPauseWindow());
 }

 /// <summary>UI tour: the "a player is joining" window with coded texts, so it shows in this player's language.</summary>
 internal static void QaShowJoinPause() => QaShowPause(Coded("HoldJoining"), Coded("StageSending", "#1", "42% (3.1 / 7.4 MB)"), 0.42f);

 internal static void QaShowPause(string title, string stage, float progress) {
  qaFakePause = title.Length > 0;
  if (title.Length == 0) { ClearPauseNotice(); return; }
  SetPauseNotice(title, stage, progress);
  if (Find.WindowStack.WindowOfType<CoopPauseWindow>() == null) Find.WindowStack.Add(new CoopPauseWindow());
 }
#endif

 static void ClearPauseNotice() {
  if (PauseTitle.Length > 0) Log.Message("[RimCoop] Game no longer held after " + PauseSeconds.ToString("F1", CultureInfo.InvariantCulture) + " s.");
  PauseTitle = ""; PauseStage = ""; codedTitle = ""; codedStage = ""; PauseProgress = -1f; pauseSince = -1f; lastLoggedPause = "";
  PauseCause = ""; codedCause = "";
 }

 /// <summary>Every frame, before anything else: host works out and broadcasts the notice; everyone keeps the window open while it applies.</summary>
 static void UpdatePauseNotice() {
  if (server != null) {
   if (HostHolding()) {
    HostPauseStage(out string stage, out float progress);
    bool onlySlow = lockPauseReason.Length == 0 && lockWaiting.Count == 0 && checkpointWaiting.Count == 0 && checkpointSenders.Count == 0 && !checkpointCaptureQueued && !lockHostReloadPending;
    string title = lockPauseReason.Length > 0 ? lockPauseReason : onlySlow ? Coded("HoldSlowGuest") : Coded("HoldJoining");
    SetPauseNotice(title, stage, progress, title == Coded("HoldResync") ? lockPauseCause : "");
    HostSendTick();
    float now = Time.realtimeSinceStartup;
    if (now >= nextPauseBroadcast) {
     nextPauseBroadcast = now + 0.5f;
     var payload = LockstepWire.Lock(LockPhase.Paused, EncodePause(codedTitle, codedStage, PauseProgress));
     foreach (var peer in guests) if (peer.Connected) peer.Send(Kind.LockState, payload);
     hostPauseAnnounced = true;
    }
   } else if (HostOnlyWindows.SoloHeld) {
    // The host is busy in the window itself: only the guests are told why the game stopped.
    if (PauseTitle.Length > 0) ClearPauseNotice();
    float now = Time.realtimeSinceStartup;
    if (now >= nextPauseBroadcast) {
     nextPauseBroadcast = now + 0.5f;
     var payload = LockstepWire.Lock(LockPhase.Paused, EncodePause(Coded("HoldSolo"), Coded("StageSolo"), -1f));
     foreach (var peer in guests) if (peer.Connected) peer.Send(Kind.LockState, payload);
     hostPauseAnnounced = true;
    }
   } else {
    if (hostPauseAnnounced) {
     var payload = LockstepWire.Lock(LockPhase.Running, "");
     foreach (var peer in guests) if (peer.Connected) peer.Send(Kind.LockState, payload);
     hostPauseAnnounced = false;
#if RIMCOOP_QA
     QaHostPauseCheck();
#endif
    }
    lockPauseReason = ""; lockPauseCause = "";
    sendDone = sendTotal = -1; HostSendTick();
    if (PauseTitle.Length > 0) ClearPauseNotice();
   }
  } else if (client == null && PauseTitle.Length > 0 && !qaFakePause) ClearPauseNotice();
  if (PauseTitle.Length > 0 && Current.ProgramState == ProgramState.Playing && !LongEventHandler.AnyEventNowOrWaiting
   && Find.WindowStack != null && !Find.WindowStack.IsOpen<CoopPauseWindow>())
   Find.WindowStack.Add(new CoopPauseWindow());
 }

#if RIMCOOP_QA
 /// <summary>Notices this process showed (guest probe and host check read it).</summary>
 internal static int QaPauseNotices;
 /// <summary>Resyncs this process was told about (counted once, at their first stage).</summary>
 internal static int QaResyncs;
 static bool qaHostPauseChecked;
 static void QaHostPauseCheck() {
  if (qaHostPauseChecked) return;
  qaHostPauseChecked = true;
  Log.Message("[RimCoop QA HOSTCHECK] join-pause-notice " + (QaPauseNotices > 0 ? "PASS" : "FAIL") + " notices=" + QaPauseNotices);
 }
#endif
}

/// <summary>Small window at the top of the screen while the game is held for every player. It cannot be
/// dismissed; it closes by itself when the game continues.</summary>
public sealed class CoopPauseWindow : Window {
 public CoopPauseWindow() {
  doCloseX = false; closeOnCancel = false; closeOnAccept = false; closeOnClickedOutside = false;
  absorbInputAroundWindow = false; preventCameraMotion = false; forcePause = false; draggable = true;
  layer = WindowLayer.Super; soundAppear = null; soundClose = null;
 }
 const float Width = 580f;
 float height = 250f;
 public override Vector2 InitialSize => new Vector2(Width, height);
 protected override void SetInitialSizeAndPosition() {
  windowRect = new Rect((UI.screenWidth - InitialSize.x) / 2f, 70f, InitialSize.x, InitialSize.y).Rounded();
 }

 public override void DoWindowContents(Rect rect) {
  if (Session.PauseTitle.Length == 0) { Close(false); return; }
  float width = rect.width, textWidth = width - 126f;
  LoadingMascot.Draw(new Rect(rect.xMax - 114f, 0f, 114f, 70f), Session.PauseMascotScene);
  Text.Font = GameFont.Medium;
  Widgets.Label(new Rect(0f, 0f, textWidth, 32f), CoopUi.T("PausedTitle"));
  float y = 36f;
  y += CoopUi.Colored(new Rect(0f, y, textWidth, 60f), Session.LocalizeLines(Session.PauseTitle), CoopUi.Accent);
  y = Mathf.Max(y + 8f, 74f);

  // The way back to the game: saving, sending, loading.
  int step = Session.PauseStep;
  if (step >= 0) {
   float w = (width - 12f) / 3f;
   for (int i = 0; i < 3; i++) {
    var cell = new Rect(i * (w + 6f), y, w, 30f);
    var color = i < step ? CoopUi.Good : i == step ? CoopUi.Accent : CoopUi.Subtle;
    Widgets.DrawBoxSolid(cell, i == step ? new Color(color.r, color.g, color.b, 0.16f) : new Color(1f, 1f, 1f, 0.04f));
    Widgets.DrawBoxSolid(new Rect(cell.x, cell.yMax - 3f, cell.width, 3f), i <= step ? color : new Color(1f, 1f, 1f, 0.1f));
    Text.Font = GameFont.Small; Text.Anchor = TextAnchor.MiddleCenter; GUI.color = color;
    Widgets.Label(cell, (i < step ? "✓ " : (i + 1) + ". ") + CoopUi.T("Pause.Step" + i));
    GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft;
   }
   y += 40f;
  }

  Text.Font = GameFont.Small;
  string stage = Session.LocalizeLines(Session.PauseStage);
  float stageHeight = Text.CalcHeight(stage, width);
  Widgets.Label(new Rect(0f, y, width, stageHeight), stage);
  y += stageHeight + 6f;
  if (Session.PauseProgress >= 0f) {
   var bar = new Rect(0f, y, width, 12f);
   Widgets.DrawBoxSolid(bar, new Color(1f, 1f, 1f, 0.07f));
   Widgets.DrawBoxSolid(new Rect(bar.x, bar.y, bar.width * Mathf.Clamp01(Session.PauseProgress), bar.height), CoopUi.Accent);
   y += 20f;
  }

  string detail = Session.Hosting ? Session.HostSendDetail : Session.JoinDetail;
  if (detail.Length > 0)
   y += CoopUi.Colored(new Rect(0f, y, width, 80f), detail, !Session.Hosting && Session.JoinStalled ? CoopUi.Warn : CoopUi.Subtle) + 6f;

  // An exact desync cause gets a card of its own: what differs, then the game code that did it.
  if (Session.PauseCause.Length > 0) {
   var parts = Session.PauseCause.Split(new[] { '\n' }, 2);
   float inner = width - 2f * CoopUi.CardPad - 4f;
   Text.Font = GameFont.Small;
   float what = Text.CalcHeight(parts[0], inner);
   Text.Font = GameFont.Tiny;
   float code = parts.Length > 1 ? Text.CalcHeight(parts[1], inner) + 6f : 0f;
   var card = new Rect(0f, y + 4f, width, CoopUi.CardHead + what + code + 18f);
   CoopUi.Panel(card);
   Widgets.DrawBoxSolid(new Rect(card.x, card.y, 4f, card.height), CoopUi.Warn);
   CoopUi.CardTitle(card, CoopUi.T("Pause.CauseTitle"));
   float x = card.x + CoopUi.CardPad + 4f, top = card.y + CoopUi.CardHead + 8f;
   Text.Font = GameFont.Small;
   Widgets.Label(new Rect(x, top, inner, what), parts[0]);
   if (parts.Length > 1) {
    Text.Font = GameFont.Tiny; GUI.color = CoopUi.Subtle;
    Widgets.Label(new Rect(x, top + what + 6f, inner, code), parts[1]);
    GUI.color = Color.white;
   }
   y = card.yMax + 4f;
  }

  Text.Font = GameFont.Small;
  GUI.color = CoopUi.Subtle;
  Widgets.Label(new Rect(0f, y + 6f, width, 22f), CoopUi.T("PausedWaiting", (int)Session.PauseSeconds));
  GUI.color = Color.white;
  height = y + 28f + 2f * Margin;
  if (Math.Abs(windowRect.height - height) > 1f) windowRect.height = height;
 }
}
}
