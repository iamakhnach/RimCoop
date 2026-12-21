using System;
using System.Globalization;
using RimCoop.Core;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// What a joining player sees while the colony is on its way: connecting, waiting for the host to save
/// it, the download (size, speed, time, what is left), loading, and a warning when nothing has arrived
/// for a while. The same facts go to the RimCoop log every few seconds, so a join that hangs can be
/// understood afterwards from the log alone.
/// </summary>
public static partial class Session {
 /// <summary>How long a joining guest waits for any data from the host before giving up. Longer than the
 /// 30 s of a running game: the host may be saving a big colony and Steam's first route can be slow.</summary>
 internal const int JoinReadTimeoutMs = 90000, PlayReadTimeoutMs = 30000;
 const double StallWarnSeconds = 6;

 /// <summary>The lines under the stage phrase ("" when there is nothing to say), and the download progress (0..1 or -1).</summary>
 internal static string JoinDetail = "";
 internal static float JoinFraction = -1f;
 /// <summary>True while nothing has arrived from the host for a noticeable time.</summary>
 internal static bool JoinStalled;

 /// <summary>The join's stage and numbers, for the loading screen (LoadingScreen.cs).</summary>
 internal enum JoinStep { None, Connecting, Waiting, Downloading, Loading }
 internal static JoinStep JoinStage;
 internal static long JoinGot, JoinTotal, JoinReceivedAll;
 internal static double JoinSpeedBps, JoinStageSeconds, JoinEtaSeconds = -1, JoinSilentSeconds;

 static double joinStartedAt = -1, joinConnectedAt = -1, joinDownloadAt = -1, joinLoadingAt = -1, joinLogAt;
 static double joinSampleAt, joinSpeed;
 static long joinSampleBytes, joinDownloadedBytes;
 static bool joinTimeoutRaised;

 static string F(string key, params object[] args) {
  string text = ("RimCoop." + key).Translate().ToString();
  try { return string.Format(CultureInfo.InvariantCulture, text, args); } catch (FormatException) { return text; }
 }

 internal static string FormatSize(double bytes) {
  if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("F0", CultureInfo.InvariantCulture) + " " + F("Join.UnitKB");
  return (bytes / 1048576.0).ToString("F1", CultureInfo.InvariantCulture) + " " + F("Join.UnitMB");
 }

 internal static string FormatDuration(double seconds) {
  int s = Math.Max(0, (int)Math.Round(seconds));
  return s < 60 ? s + " " + F("Join.UnitSec") : (s / 60) + ":" + (s % 60).ToString("D2", CultureInfo.InvariantCulture);
 }

 static void JoinProgressReset() {
  JoinDetail = ""; JoinFraction = -1f; JoinStalled = false;
  JoinStage = JoinStep.None; JoinGot = JoinTotal = JoinReceivedAll = 0; JoinSpeedBps = JoinStageSeconds = JoinSilentSeconds = 0; JoinEtaSeconds = -1;
  joinStartedAt = joinConnectedAt = joinDownloadAt = joinLoadingAt = -1;
  joinSpeed = 0; joinSampleBytes = 0; joinSampleAt = 0; joinDownloadedBytes = 0; joinTimeoutRaised = false;
 }

 /// <summary>Called once per frame on the game thread.</summary>
 static void JoinProgressTick() {
  double now = Time.realtimeSinceStartup;
  var peer = client;
  if (peer == null) {
   if (connecting == null) { if (JoinDetail.Length > 0 || joinStartedAt >= 0) JoinProgressReset(); return; }
   if (joinStartedAt < 0) joinStartedAt = now;
   double waited = now - joinStartedAt;
   JoinDetail = Listener.AwaitingApproval ? F("Join.AwaitingHost", FormatDuration(waited))
    : F("Join.Connecting", FormatDuration(waited)) + (waited > 8 ? "\n" + F("Join.ConnectingSlow") : "");
   JoinStage = JoinStep.Connecting; JoinStageSeconds = waited;
   JoinFraction = -1f; JoinStalled = false;
   LogJoin(now, "connecting for " + FormatDuration(waited));
   return;
  }
  if (joinConnectedAt < 0) joinConnectedAt = now;
  // Playing: the join is over; back to the normal, shorter timeout.
  bool joined = Current.ProgramState == ProgramState.Playing && nativeClientLoaded && !lockClientPending;
  if (joined) {
   if (joinTimeoutRaised) { peer.SetReadTimeout(PlayReadTimeoutMs); joinTimeoutRaised = false; }
   if (JoinDetail.Length > 0) { CoopLog.Write("NET", "Joined: colony ready " + FormatDuration(now - joinConnectedAt) + " after connecting, " + FormatSize(joinDownloadedBytes) + " downloaded"); JoinProgressReset(); }
   return;
  }
  if (!joinTimeoutRaised && joinLoadingAt < 0) { peer.SetReadTimeout(JoinReadTimeoutMs); joinTimeoutRaised = true; }

  double silent = peer.MsSinceLastFrame / 1000.0;
  JoinSilentSeconds = silent; JoinReceivedAll = peer.BytesReceived;
  JoinStalled = silent >= StallWarnSeconds;
  if (JoinStalled) DiagJoinSilence(silent);
  string stall = JoinStalled ? "\n" + F("Join.Stalled", ((int)silent).ToString(CultureInfo.InvariantCulture), (peer.ReadTimeoutMs / 1000).ToString(CultureInfo.InvariantCulture)) : "";

  var receiver = checkpointReceiver;
  if (receiver.Active && receiver.Expected > 0) {
   if (joinDownloadAt < 0) { joinDownloadAt = now; joinSampleAt = now; joinSampleBytes = receiver.Received; joinSpeed = 0; }
   long got = receiver.Received, total = receiver.Expected;
   joinDownloadedBytes = got;
   if (now - joinSampleAt >= 0.5) {
    double instant = Math.Max(0, got - joinSampleBytes) / (now - joinSampleAt);
    joinSpeed = joinSpeed <= 0 ? instant : joinSpeed * 0.6 + instant * 0.4;
    joinSampleAt = now; joinSampleBytes = got;
   }
   double elapsed = now - joinDownloadAt;
   JoinFraction = total > 0 ? Mathf.Clamp01((float)got / total) : -1f;
   string line1 = F("Join.Downloading", FormatSize(got), FormatSize(total), ((int)(JoinFraction * 100f)).ToString(CultureInfo.InvariantCulture), joinSpeed > 1 ? FormatSize(joinSpeed) : "…");
   string line2 = joinSpeed > 1 && got < total
    ? F("Join.DownloadStats", FormatSize(joinSpeed), FormatDuration(elapsed), FormatDuration((total - got) / joinSpeed))
    : F("Join.DownloadStatsNoEta", FormatSize(joinSpeed), FormatDuration(elapsed));
   JoinDetail = line1 + "\n" + line2 + stall;
   JoinStage = JoinStep.Downloading; JoinGot = got; JoinTotal = total; JoinSpeedBps = joinSpeed; JoinStageSeconds = elapsed;
   JoinEtaSeconds = joinSpeed > 1 && got < total ? (total - got) / joinSpeed : -1;
   LogJoin(now, "downloading " + FormatSize(got) + " / " + FormatSize(total) + ", " + FormatSize(joinSpeed) + "/s, " + FormatDuration(elapsed) + (JoinStalled ? ", NO DATA for " + (int)silent + " s" : ""));
   return;
  }
  if (joinDownloadAt >= 0 || lockClientPending || nativeClientLoaded) {
   // The colony is here (or loading): the download is over.
   if (joinLoadingAt < 0) { joinLoadingAt = now; if (joinTimeoutRaised) { peer.SetReadTimeout(PlayReadTimeoutMs); joinTimeoutRaised = false; } CoopLog.Write("NET", "Colony received (" + FormatSize(joinDownloadedBytes) + " in " + FormatDuration(joinDownloadAt < 0 ? 0 : now - joinDownloadAt) + "); loading it"); }
   double took = joinDownloadAt < 0 ? 0 : Math.Max(0.1, joinLoadingAt - joinDownloadAt);
   JoinFraction = -1f;
   JoinDetail = F("Join.Loading", FormatSize(joinDownloadedBytes), FormatDuration(took), FormatSize(joinDownloadedBytes / took), FormatDuration(now - joinLoadingAt));
   JoinStage = JoinStep.Loading; JoinGot = JoinTotal = joinDownloadedBytes; JoinSpeedBps = joinDownloadedBytes / took; JoinStageSeconds = now - joinLoadingAt; JoinEtaSeconds = -1;
   LogJoin(now, "loading the colony for " + FormatDuration(now - joinLoadingAt));
   return;
  }
  // Connected, nothing to download yet: the host is saving the colony (or waiting for everyone).
  JoinFraction = -1f;
  string host = PauseStage.Length > 0 ? "\n" + F("Join.WaitingHost", LocalizeLines(PauseStage)) : "";
  JoinDetail = F("Join.Waiting", FormatDuration(now - joinConnectedAt)) + host + "\n" + F("Join.Total", FormatSize(peer.BytesReceived)) + stall;
  JoinStage = JoinStep.Waiting; JoinStageSeconds = now - joinConnectedAt; JoinEtaSeconds = -1;
  LogJoin(now, "waiting for the host's colony " + FormatDuration(now - joinConnectedAt) + ", received " + FormatSize(peer.BytesReceived) + (JoinStalled ? ", NO DATA for " + (int)silent + " s" : "") + (PauseStage.Length > 0 ? ", host: " + LocalizeLines(PauseStage) : ""));
 }

 static void LogJoin(double now, string text) {
  if (now < joinLogAt) return;
  joinLogAt = now + 5;
  CoopLog.Write("NET", "Join: " + text);
 }
}
}
