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

 /// <summary>Host: remembers why the clock is about to be held (the first reason wins until it clears).</summary>
 static void HoldReason(string key) { if (lockPauseReason.Length == 0) lockPauseReason = Coded(key); }

 static bool HostHolding() =>
  lockHost != null && guests.Any(p => p.Connected)
  && (lockWaiting.Count > 0 || checkpointWaiting.Count > 0 || checkpointSenders.Count > 0 || checkpointCaptureQueued || lockHostReloadPending);

 static void HostPauseStage(out string stage, out float progress) {
  progress = -1f;
  if (lockHostReloadPending) {
   progress = PreSendProgress();
   stage = progress >= 0f ? Coded("StageReloadSending", "#" + lockPreSent.Count, (int)(progress * 100f) + "% (" + (lockPreSentBytes / 1048576f).ToString("F1", CultureInfo.InvariantCulture) + " MB)")
    : Coded("StageReloading");
   return;
  }
  if (checkpointSenders.Count > 0) {
   long total = 0, done = 0;
   foreach (var sender in checkpointSenders.Values) { total += sender.Data.Length; done += sender.Offset; }
   progress = total > 0 ? (float)done / total : 0f;
   stage = Coded("StageSending", "#" + checkpointSenders.Count, (int)(progress * 100f) + "% (" + (done / 1048576f).ToString("F1", CultureInfo.InvariantCulture) + " / " + (total / 1048576f).ToString("F1", CultureInfo.InvariantCulture) + " MB)");
   return;
  }
  if (checkpointCaptureQueued || checkpointWaiting.Count > 0) { stage = Coded("StageSaving"); return; }
  stage = Coded("StageWaitingLoad", "#" + lockWaiting.Count);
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
  title + "\n" + stage + "\n" + progress.ToString("R", CultureInfo.InvariantCulture);

 /// <summary>Guest: a LockState from the host. Paused carries "title\nstage\nprogress".</summary>
 static void ReceivePauseNotice(LockPhase phase, string reason) {
  if (phase == LockPhase.Running) { ClearPauseNotice(); return; }
  var parts = reason.Split('\n');
  SetPauseNotice(parts[0].Length > 0 ? parts[0] : Coded("HostPaused"),
   parts.Length > 1 ? parts[1] : "",
   parts.Length > 2 && float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float p) ? p : -1f);
 }

 static void SetPauseNotice(string title, string stage, float progress) {
  if (pauseSince < 0f) pauseSince = Time.realtimeSinceStartup;
#if RIMCOOP_QA
  if (title != codedTitle && Decoded(title).StartsWith(CoopUi.T("HoldResync"), StringComparison.Ordinal)) QaResyncs++;
#endif
  codedTitle = title; codedStage = stage;
  PauseTitle = Decoded(title); PauseStage = Decoded(stage); PauseProgress = progress;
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
 }

 /// <summary>Every frame, before anything else: host works out and broadcasts the notice; everyone keeps the window open while it applies.</summary>
 static void UpdatePauseNotice() {
  if (server != null) {
   if (HostHolding()) {
    HostPauseStage(out string stage, out float progress);
    SetPauseNotice(lockPauseReason.Length > 0 ? lockPauseReason : Coded("HoldJoining"), stage, progress);
    float now = Time.realtimeSinceStartup;
    if (now >= nextPauseBroadcast) {
     nextPauseBroadcast = now + 0.5f;
     var payload = LockstepWire.Lock(LockPhase.Paused, EncodePause(codedTitle, codedStage, PauseProgress));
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
    lockPauseReason = "";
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
 public override Vector2 InitialSize => new Vector2(500f, 232f);
 protected override void SetInitialSizeAndPosition() {
  windowRect = new Rect((UI.screenWidth - InitialSize.x) / 2f, 70f, InitialSize.x, InitialSize.y).Rounded();
 }
 public override void DoWindowContents(Rect rect) {
  if (Session.PauseTitle.Length == 0) { Close(false); return; }
  Text.Font = GameFont.Medium;
  Widgets.Label(new Rect(0f, 0f, rect.width, 32f), CoopUi.T("PausedTitle"));
  Text.Font = GameFont.Small;
  GUI.color = CoopUi.Accent;
  Widgets.Label(new Rect(0f, 36f, rect.width, 24f), Session.LocalizeLines(Session.PauseTitle).Truncate(rect.width));
  GUI.color = Color.white;
  Widgets.Label(new Rect(0f, 60f, rect.width, 24f), Session.LocalizeLines(Session.PauseStage).Truncate(rect.width));
  if (Session.PauseProgress >= 0f) Widgets.FillableBar(new Rect(0f, 88f, rect.width, 14f), Mathf.Clamp01(Session.PauseProgress));
  if (!Session.Hosting && Session.JoinDetail.Length > 0) {
   GUI.color = Session.JoinStalled ? CoopUi.Warn : CoopUi.Subtle;
   Widgets.Label(new Rect(0f, 108f, rect.width, rect.height - 134f), Session.JoinDetail);
  }
  GUI.color = CoopUi.Subtle;
  Widgets.Label(new Rect(0f, rect.height - 22f, rect.width, 22f), CoopUi.T("PausedWaiting", (int)Session.PauseSeconds));
  GUI.color = Color.white;
 }
}
}
