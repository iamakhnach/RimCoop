#if RIMCOOP_QA
using System;
using System.Linq;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// QA measurements, one line every 10 s of real time on host and guest:
/// "[RimCoop QA PERF HOST|CLIENT] tps=… speed=… expected=… frameMs=avg/max sentKBs=… recvKBs=…".
/// tps is simulated ticks per real second, expected is what single-player would run at that speed
/// (60 × the speed's tick-rate multiplier while unpaused).
/// </summary>
public static partial class Session {
 static float perfStart = -1f, perfFrameMax;
 static int perfFrames, perfStartTick, perfLagMax;
 static long perfLagSum;
 static double perfExpected;
 static bool perfUnsteady;

 // Joining guests, checkpoint transfers, host reloads and world barriers pause the shared clock and
 // move megabytes; windows that contain them are marked steady=0 and left out of the summary.
 static bool PerfTransition() => worldBusy || lockHostReloadPending || lockClientPending || checkpointWaiting.Count > 0 || checkpointSenders.Count > 0 || (lockHost != null && lockHost.Phase != RimCoop.Core.LockPhase.Running);

 // Bytes moved since the last sample, per connection: a guest that leaves takes its counters with it,
 // so summing the live peers' totals could go backwards (negative KB/s after a reconnect).
 static readonly System.Collections.Generic.Dictionary<RimCoop.Core.Peer, long[]> perfSeen = new System.Collections.Generic.Dictionary<RimCoop.Core.Peer, long[]>();
 static void PeerDelta(out long sent, out long received) {
  sent = received = 0;
  var live = new System.Collections.Generic.List<RimCoop.Core.Peer>(guests);
  if (client != null) live.Add(client);
  foreach (var p in live) {
   long s = p.BytesSent, r = p.BytesReceived;
   if (perfSeen.TryGetValue(p, out var last)) { sent += s - last[0]; received += r - last[1]; }
   else { sent += s; received += r; }
   perfSeen[p] = new[] { s, r };
  }
  foreach (var gone in perfSeen.Keys.Where(k => !live.Contains(k)).ToList()) perfSeen.Remove(gone);
 }

 static void PerfSample() {
  if (!LockstepActive || Current.ProgramState != ProgramState.Playing || Current.Game == null) { perfStart = -1f; return; }
  float now = Time.realtimeSinceStartup;
  if (perfStart < 0f) {
   perfStart = now; perfFrames = 0; perfFrameMax = 0f; perfExpected = 0; perfUnsteady = false; perfLagMax = 0; perfLagSum = 0;
   perfStartTick = Find.TickManager.TicksGame; PeerDelta(out _, out _);
   return;
  }
  float dt = Time.unscaledDeltaTime;
  perfFrames++;
  perfFrameMax = Math.Max(perfFrameMax, dt);
  // How far the slowest guest's confirmed tick trails the host: what a player sees as the other screen
  // being "behind" (pawns a few cells back) while both run the same game.
  if (lockHost != null) { int lag = lockHost.Tick - lockHost.SlowestAck; perfLagSum += lag; perfLagMax = Math.Max(perfLagMax, lag); }
  var tm = Find.TickManager;
  bool transition = PerfTransition();
  if (transition) perfUnsteady = true;
  else if (!tm.Paused && !tm.ForcePaused && tm.CurTimeSpeed != TimeSpeed.Paused) perfExpected += 60.0 * Math.Min(15f, tm.TickRateMultiplier) * dt;
  float span = now - perfStart;
  if (span < 10f) return;
  int ticks = tm.TicksGame - perfStartTick;
  PeerDelta(out long sent, out long received);
  Log.Message("[RimCoop QA PERF " + (lockHost != null ? "HOST" : "CLIENT") + "] tps=" + (ticks / span).ToString("F1")
   + " speed=" + tm.CurTimeSpeed + " expected=" + (perfExpected / span).ToString("F1")
   + " frameMs=" + (span * 1000f / Math.Max(1, perfFrames)).ToString("F1") + "/" + (perfFrameMax * 1000f).ToString("F0")
   + " sentKBs=" + (sent / 1024.0 / span).ToString("F1") + " recvKBs=" + (received / 1024.0 / span).ToString("F1")
   + (lockHost != null ? " guestLagTicks=" + (perfLagSum / Math.Max(1, perfFrames)) + "/" + perfLagMax : "")
   + " peers=" + guests.Count(p => p.Connected) + " steady=" + (perfUnsteady ? 0 : 1));
  perfStart = -1f;
 }
}
}
#endif
