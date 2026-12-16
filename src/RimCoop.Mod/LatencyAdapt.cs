using System.Linq;
using System;
using System.Collections.Generic;
using RimCoop.Core;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>Host pacing and bounded guest playback for the shared clock.</summary>
public static partial class Session {
 const int MaxGuestSteps = 4096;
 const int MaxGuestQueueBytes = 16 * 1024 * 1024;
 const double ProgressReportSeconds = 0.1;
 static AdaptiveFlow flow = new AdaptiveFlow();
 static readonly Dictionary<Peer, int> sustainableByPeer = new Dictionary<Peer, int>();
 /// <summary>Ticks each guest has received and not yet played, from its last report.</summary>
 static readonly Dictionary<Peer, int> queueByPeer = new Dictionary<Peer, int>();
 static double lastGuestProgress;
 static double clockSampleAt = -1, actualTps, tickCostMs;
 static int clockSampleTick;
 static string clockStatus = "";

 internal static string ClockStatus => clockStatus;
 internal static double TicksPerSecond => actualTps;
 internal static bool ClockFaulted => lockHost?.Phase == LockPhase.Faulted || lockClient?.Phase == LockPhase.Faulted;

 internal static string ClockReadout() {
  if (lockHost == null && lockClient == null) return "";
  return CoopUi.T("Lockstep.Tps", Find.TickManager.CurTimeSpeed.ToString(), actualTps.ToString("F0"));
 }

 static void ObserveTickCost(long start) {
  double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
  tickCostMs = tickCostMs <= 0 ? ms : tickCostMs * 0.98 + ms * 0.02;
 }

 static void SampleClock() {
  // The player may have left for the main menu earlier in this frame: there is no game to read.
  if ((lockHost == null && lockClient == null) || Current.Game == null) return;
  int tick = lockHost?.Tick ?? lockClient!.Tick;
  double now = Time.realtimeSinceStartupAsDouble;
  if (clockSampleAt < 0 || tick < clockSampleTick) { clockSampleAt = now; clockSampleTick = tick; }
  double span = now - clockSampleAt;
  if (span >= 1) {
   actualTps = (tick - clockSampleTick) / span;
   clockSampleAt = now;
   clockSampleTick = tick;
  }
  clockStatus = ClockFaulted ? "Faulted"
   : lockHost != null && !lockHost.CanIssue && lockHost.Phase == LockPhase.Running ? "WaitingForClient"
   : Find.TickManager.CurTimeSpeed == TimeSpeed.Paused ? "Paused"
   : lockHost != null && flow.EffectiveTps < flow.RequestedTps * 0.95 ? "Adapting"
   : lockClient != null && guestQueuedTicks == 0 ? "WaitingForCommit"
   : "";
 }

 internal static string ClockDiagnostic() {
  int tick = lockHost?.Tick ?? lockClient?.Tick ?? 0;
  int received = lockClient == null ? lockHost?.SealedTick ?? 0 : GuestExpectedTick(lockClient);
  int pacing = lockHost == null ? received : lockHost.Tick + lockHost.AvailableTicks;
  int drift = lockHost == null ? guestQueuedTicks : lockHost.Tick - lockHost.SlowestAck;
  return FormattableString.Invariant($"tick={tick} sealed={received} received={received} pacing={pacing} verified={VerifiedTick} drift={drift} requestedTPS={flow.RequestedTps:F1} effectiveTPS={flow.EffectiveTps:F1} actualTPS={actualTps:F1} tickMs={tickCostMs:F2} queueBytes={guestQueueBytes + (client?.QueueBytes ?? 0)} sustainableTPS={SustainableTps()} pending={lockQueue.Count} status={clockStatus}");
 }

 static readonly List<KeyValuePair<int, double>> issuedAt = new List<KeyValuePair<int, double>>();
 static readonly Dictionary<Peer, double> peerDelay = new Dictionary<Peer, double>();

 /// <summary>Host: a step that advanced the clock to <paramref name="tick"/> went out now.</summary>
 static void NoteStepIssued(int tick) {
  issuedAt.Add(new KeyValuePair<int, double>(tick, Time.realtimeSinceStartup));
  if (issuedAt.Count > 4096) issuedAt.RemoveRange(0, issuedAt.Count - 4096);
 }

 /// <summary>Host: a guest acknowledged everything up to <paramref name="tick"/>.</summary>
 static void NoteStepAcked(Peer peer, int tick) {
  double now = Time.realtimeSinceStartupAsDouble;
  for (int i = issuedAt.Count - 1; i >= 0; i--) {
   if (issuedAt[i].Key != tick) { if (issuedAt[i].Key < tick) break; continue; }
   double delay = Math.Max(0, now - issuedAt[i].Value);
   peerDelay[peer] = peerDelay.TryGetValue(peer, out double old) ? (delay > old ? old * 0.5 + delay * 0.5 : old * 0.85 + delay * 0.15) : delay;
   break;
  }
  var host = lockHost;
  if (host != null) { int slowest = host.SlowestAck, drop = 0; while (drop < issuedAt.Count && issuedAt[drop].Key < slowest) drop++; if (drop > 0) issuedAt.RemoveRange(0, drop); }
 }

 static void ForgetPeerDelay(Peer peer) { peerDelay.Remove(peer); sustainableByPeer.Remove(peer); queueByPeer.Remove(peer); }

 // ---- host: waiting for a slow guest ---------------------------------------------------------

 /// <summary>The last tick each guest acknowledged (the slowest one is the one the game waits for).</summary>
 static readonly Dictionary<Peer, int> peerAckTick = new Dictionary<Peer, int>();
 /// <summary>Who the game is waiting for right now ("" when nobody) and for how long.</summary>
 static string slowGuestName = "";
 static int slowGuestSeconds;
 static double slowGuestLoggedAt;

 static void SlowGuestWaiting(double stalled) {
  Peer? slowest = null; int least = int.MaxValue;
  foreach (var peer in guests) {
   if (!peer.Connected) continue;
   int tick = peerAckTick.TryGetValue(peer, out int t) ? t : -1;
   if (tick < least) { least = tick; slowest = peer; }
  }
  string name = slowest == null ? "" : NameOf(slowest);
  bool started = slowGuestName.Length == 0;
  slowGuestName = name.Length > 0 ? name : "?";
  slowGuestSeconds = (int)stalled;
  double now = Time.realtimeSinceStartupAsDouble;
  if (started || now >= slowGuestLoggedAt) {
   slowGuestLoggedAt = now + 10;
   CoopLog.Write("PAUSE", "Waiting for \"" + slowGuestName + "\": no answer for " + slowGuestSeconds + " s" + (slowest != null ? " (step acknowledgement delay " + PeerDelayMs(slowest) + " ms, waiting to send " + slowest.OutgoingCount + ")" : "") + ".");
  }
 }

 static void SlowGuestCleared() {
  if (slowGuestName.Length > 0) CoopLog.Write("PAUSE", "\"" + slowGuestName + "\" caught up after " + slowGuestSeconds + " s; the game goes on.");
  slowGuestName = ""; slowGuestSeconds = 0;
 }
 static void ClearStepTiming() {
  issuedAt.Clear(); peerAckTick.Clear(); slowGuestName = ""; slowGuestSeconds = 0;
  flow = new AdaptiveFlow(); sustainableByPeer.Clear(); queueByPeer.Clear();
  foreach (var gone in peerDelay.Keys.Where(p => !p.Connected).ToList()) peerDelay.Remove(gone);
  clockSampleAt = -1; actualTps = tickCostMs = 0; clockStatus = "";
 }

 /// <summary>Round trip of steps to this guest in milliseconds (0: not measured yet).</summary>
 internal static int PeerDelayMs(Peer peer) => peerDelay.TryGetValue(peer, out double d) ? (int)Math.Round(d * 1000) : 0;

 // The tick timing excludes time waiting for a commit. Reserve half the wall-clock budget
 // for networking, rendering and the rest of the game loop.
 static int SustainableTps() => tickCostMs > 0 ? (int)Math.Min(10000, 500 / tickCostMs) : 0;

 static double EffectiveHostTps(LockstepHost host, double requested) {
  double sustainable = SustainableTps();
  foreach (int value in sustainableByPeer.Values)
   if (value > 0 && (sustainable <= 0 || value < sustainable)) sustainable = value;
  double rttMs = 0;
  foreach (var peer in guests)
   if (peer.Connected && peerAckTick.TryGetValue(peer, out int tick) && tick == host.SlowestAck)
    rttMs = Math.Max(rttMs, peer.BaseRttMs);
  int queued = 0;
  foreach (var peer in guests)
   if (peer.Connected && !lockWaiting.Contains(peer) && queueByPeer.TryGetValue(peer, out int waiting)) queued = Math.Max(queued, waiting);
  double result = flow.Sample(Time.realtimeSinceStartupAsDouble, requested, host.Tick - host.SlowestAck, sustainable,
   AdaptiveFlow.ReportDelayTicks(flow.EffectiveTps, requested, rttMs, ProgressReportSeconds), queued);
  // A smaller window only stops new grants. Previously sealed steps remain valid.
  host.Window = flow.HardDriftLimit;
  return result;
 }

 static int CurrentCommandLead() {
  int budget = 1;
  foreach (var peer in guests) {
   if (!peer.Connected || lockWaiting.Contains(peer)) continue;
   var link = peer.MeasureLink();
   budget = Math.Max(budget, AdaptiveFlow.CommandLeadTicks(flow.EffectiveTps, link.PingMs, link.JitterMs));
  }
  return budget;
 }

 static void SendGuestProgress(LockstepClient state) {
  double now = Time.realtimeSinceStartupAsDouble;
  if (client == null || !client.Connected || state.Phase == LockPhase.Faulted || now - lastGuestProgress < ProgressReportSeconds) return;
  lastGuestProgress = now;
  client.Send(Kind.StepProgress, LockstepWire.Progress(state.Tick, checkpointReceiver.LastRevision,
   GuestExpectedTick(state), guestQueueBytes, SustainableTps()));
 }

 // ---- guest: buffered, paced playback -------------------------------------------------------

 const double BufferMinSeconds = 0.06, BufferMaxSeconds = 0.6;
 static readonly Queue<StepBatch> guestSteps = new Queue<StepBatch>();
 /// <summary>When each buffered step arrived (same order as guestSteps).</summary>
 static readonly Queue<(double time, int bytes)> guestArrivals = new Queue<(double, int)>();
 static int guestQueueBytes;
 const int RecentCommitCount = 128;
 const int RecentCommitBytes = 2 * 1024 * 1024;
 static readonly Dictionary<int, byte[]> recentCommits = new Dictionary<int, byte[]>();
 static readonly Queue<int> recentCommitOrder = new Queue<int>();
 static int recentCommitBytes;

 static void RememberCommit(int id, byte[] payload) {
  while (recentCommitOrder.Count >= RecentCommitCount || recentCommitBytes + payload.Length > RecentCommitBytes) {
   int old = recentCommitOrder.Dequeue();
   recentCommitBytes -= recentCommits[old].Length;
   recentCommits.Remove(old);
  }
  recentCommits.Add(id, payload);
  recentCommitOrder.Enqueue(id);
  recentCommitBytes += payload.Length;
 }

 static bool ConflictingCommit(int id, byte[] payload) {
  return recentCommits.TryGetValue(id, out var saved) && !System.Linq.Enumerable.SequenceEqual(saved, payload);
 }

 static long guestNextSequence;
 /// <summary>A buffered step older than the target plus this is played at once, whatever the measured rate says.</summary>
 const double MaxExtraDelaySeconds = 0.3;
 static int guestQueuedTicks, guestNextTick, guestNextBatch;
 static double guestLastArrival, guestGap, guestJitter, guestRate, guestRateAt, guestPlayAcc, guestPrimedAt = -1;
 static int guestRateTicks;
 static bool guestPrimed;

 static void ClearGuestSteps() {
  recentCommits.Clear(); recentCommitOrder.Clear(); recentCommitBytes = 0;
  guestSteps.Clear(); guestArrivals.Clear(); guestQueueBytes = 0; guestQueuedTicks = 0; guestNextTick = guestNextBatch = 0; guestNextSequence = 0; guestPlayAcc = 0; guestPrimed = false;
  guestLastArrival = 0; guestGap = 0; guestJitter = 0; guestRateTicks = 0; guestRateAt = 0; guestRate = 0;
  pendingRepair = null;
 }

 /// <summary>The tick the next received step must start at: after the buffered ones.</summary>
 static int GuestExpectedTick(LockstepClient state) => guestSteps.Count > 0 ? guestNextTick : state.Tick;
 static int GuestExpectedBatch(LockstepClient state) => guestSteps.Count > 0 ? guestNextBatch : state.NextBatch;

 static long GuestExpectedSequence(LockstepClient state) => guestSteps.Count > 0 ? guestNextSequence : state.NextSequence;

 static void QueueGuestStep(LockstepClient state, StepBatch batch, int bytes) {
  if (guestSteps.Count >= MaxGuestSteps || bytes > MaxGuestQueueBytes - guestQueueBytes) {
   FaultGuest(state, "Committed step queue exceeded its capacity at tick " + state.Tick);
   return;
  }
  guestQueueBytes += bytes;
  double now = Time.realtimeSinceStartupAsDouble;
  if (batch.Ticks > 0) {
   // A pause (or a speed change) between arrivals must not count as a slow clock: it would make the guest
   // play far below the host's pace and fall seconds behind. Start the rate window again instead.
   if (guestLastArrival > 0 && now - guestLastArrival > 0.5) { guestRateAt = now; guestRateTicks = 0; }
   else if (guestLastArrival > 0) {
    double gap = Math.Min(2.0, now - guestLastArrival);
    guestGap = guestGap <= 0 ? gap : guestGap * 0.9 + gap * 0.1;
    guestJitter = guestJitter * 0.9 + Math.Abs(gap - guestGap) * 0.1;
   }
   guestLastArrival = now;
   if (guestRateAt <= 0) guestRateAt = now;
   guestRateTicks += batch.Ticks;
   if (now - guestRateAt >= 0.5) {
    double r = guestRateTicks / (now - guestRateAt);
    guestRate = guestRate <= 0 ? r : guestRate * 0.6 + r * 0.4;
    guestRateTicks = 0; guestRateAt = now;
   }
  }
  guestSteps.Enqueue(batch);
  guestArrivals.Enqueue((now, bytes));
  guestQueuedTicks += batch.Ticks;
  guestNextTick = batch.FromTick + batch.Ticks;
  guestNextBatch = batch.BatchId + 1;
  guestNextSequence = batch.NextSequence;
 }

 /// <summary>How much the guest keeps in hand, in seconds: enough to cover how uneven the arrivals are.</summary>
 static double GuestBufferTarget() => Math.Max(BufferMinSeconds, Math.Min(BufferMaxSeconds, guestJitter * 2.5 + 0.02));

 /// <summary>Guest, once per frame: plays buffered steps at the host's pace.</summary>
 internal static void LockstepPumpClient() {
  var state = lockClient;
  if (state == null || client == null) { if (guestSteps.Count > 0) ClearGuestSteps(); return; }
  if (!lockClientCheckpointVerified || state.Phase == LockPhase.Faulted || state.Phase == LockPhase.Resync || state == lockBrokenClient) return;
  SendGuestProgress(state);
  ApplyPendingRepair(state);
  if (guestSteps.Count == 0) { guestPrimed = false; guestPlayAcc = 0; return; }
  double now = Time.realtimeSinceStartupAsDouble;
  double target = GuestBufferTarget();
  double rate = guestRate > 1 ? guestRate : 0;
  double buffered = rate > 0 ? guestQueuedTicks / rate : 0;
  if (!guestPrimed) {
   // Commands given while paused do not wait for anything.
   if (guestSteps.Peek().Ticks > 0 && rate > 0 && buffered < target && now - guestLastArrival < target) return;
   guestPrimed = true; guestPrimedAt = now; guestPlayAcc = 0;
  }
  double dt = Math.Min(0.25, Time.unscaledDeltaTime);
  if (rate <= 0) guestPlayAcc = guestQueuedTicks;
  else {
   double factor = Math.Max(0.6, Math.Min(3.0, 1 + (buffered - target) / Math.Max(target, 0.05) * 0.5));
   guestPlayAcc = Math.Min(guestPlayAcc + dt * rate * factor, Math.Max(guestQueuedTicks, 1));
  }
  double frameBudget = AdaptiveFlow.GuestFrameBudgetMs(FrameTickBudgetMs, buffered - target);
  var clock = System.Diagnostics.Stopwatch.StartNew();
  int played = 0;
  try {
   while (guestSteps.Count > 0 && lockClient == state && client != null) {
    var next = guestSteps.Peek();
    if (GravshipCutscene.BlocksGuestSteps && (next.Ticks > 0 || next.Commands.Any(c => !GravshipCutscene.AllowedWhileHeld(c)))) {
     break;
    }
    bool overdue = now - guestArrivals.Peek().time > target + MaxExtraDelaySeconds;
    if (next.Ticks > 0 && guestPlayAcc < next.Ticks * 0.5 && !overdue) break;
    if (played >= LockMaxTicksPerFrame || (played > 0 && clock.Elapsed.TotalMilliseconds >= frameBudget)) break;
    guestSteps.Dequeue();
    guestQueueBytes -= guestArrivals.Dequeue().bytes;
    guestQueuedTicks -= next.Ticks;
    guestPlayAcc = Math.Max(guestPlayAcc - next.Ticks, overdue ? 0 : double.MinValue);
    if (!state.CanAccept(next)) { ClearGuestSteps(); GuestStepGap(state, next); return; }
    ApplyRand(new RandState { Seed = next.RandSeed, Iterations = next.RandIterations, Tick = next.FromTick });
    ApplyLockBatch(next);
    if (Find.TickManager.TicksGame != next.FromTick + next.Ticks) {
     FaultGuest(state, "Game tick differs from committed step " + next.BatchId);
     return;
    }
    state.Accept(next);
    played++;
    ApplyPendingRepair(state);
   }
  } catch (Exception e) {
   ReportGuestStepError(state, "Step " + state.NextBatch + " failed at tick " + state.Tick + ": " + e.GetType().Name + ": " + e.Message);
   return;
  } finally {
   // Local edits are checked once before playback. The next check only needs the final shared baseline.
   if (played > 0 && lockClient == state) LocalEditWatcher.Record();
  }
  if (guestSteps.Count == 0) { guestPrimed = false; guestPlayAcc = Math.Min(guestPlayAcc, 0); }
 }
}
}
