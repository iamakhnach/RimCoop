using System;
using System.Collections.Generic;
using RimCoop.Core;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// Playing with a high ping.
///
/// Host: measures for every guest how long a step takes from being issued to being acknowledged
/// (network round trip plus the guest's own delay) and sizes the lockstep window in time, not in
/// ticks: the host may run ahead of the slowest guest by about twice that delay, at least one second,
/// at any game speed. With a fixed 120-tick window a 150 ms ping already stalled the game at speed 3.
///
/// Guest: steps arrive in uneven bursts over the internet. Instead of running each one the moment it
/// arrives (the game then jerks), the guest keeps a small buffer, sized from how uneven the arrivals
/// are, and plays it at the host's pace, a little faster when the buffer grows and slower when it
/// runs low.
/// </summary>
public static partial class Session {
 // ---- host: delay per guest and the window --------------------------------------------------

 const double WindowMinSeconds = 1.0, WindowMaxSeconds = 6.0;
 /// <summary>The host keeps digests for 64 × 60 ticks; a window beyond that would skip desync checks.</summary>
 const int WindowMaxTicks = 3600;
 static readonly List<KeyValuePair<int, double>> issuedAt = new List<KeyValuePair<int, double>>();
 static readonly Dictionary<Peer, double> peerDelay = new Dictionary<Peer, double>();
 static double windowLogAt;
 static int lastLoggedWindowMs = -1;

 /// <summary>Host: a step that advanced the clock to <paramref name="tick"/> went out now.</summary>
 static void NoteStepIssued(int tick) {
  issuedAt.Add(new KeyValuePair<int, double>(tick, Time.realtimeSinceStartup));
  if (issuedAt.Count > 4096) issuedAt.RemoveRange(0, issuedAt.Count - 4096);
 }

 /// <summary>Host: a guest acknowledged everything up to <paramref name="tick"/>.</summary>
 static void NoteStepAcked(Peer peer, int tick) {
  double now = Time.realtimeSinceStartup;
  for (int i = issuedAt.Count - 1; i >= 0; i--) {
   if (issuedAt[i].Key != tick) { if (issuedAt[i].Key < tick) break; continue; }
   double delay = Math.Max(0, now - issuedAt[i].Value);
   peerDelay[peer] = peerDelay.TryGetValue(peer, out double old) ? (delay > old ? old * 0.5 + delay * 0.5 : old * 0.85 + delay * 0.15) : delay;
   break;
  }
  var host = lockHost;
  if (host != null) { int slowest = host.SlowestAck, drop = 0; while (drop < issuedAt.Count && issuedAt[drop].Key < slowest) drop++; if (drop > 0) issuedAt.RemoveRange(0, drop); }
 }

 static void ForgetPeerDelay(Peer peer) => peerDelay.Remove(peer);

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
  double now = Time.realtimeSinceStartup;
  if (started || now >= slowGuestLoggedAt) {
   slowGuestLoggedAt = now + 10;
   CoopLog.Write("PAUSE", "Waiting for \"" + slowGuestName + "\": no answer for " + slowGuestSeconds + " s" + (slowest != null ? " (step acknowledgement delay " + PeerDelayMs(slowest) + " ms, waiting to send " + slowest.OutgoingCount + ")" : "") + ".");
  }
 }

 static void SlowGuestCleared() {
  if (slowGuestName.Length > 0) CoopLog.Write("PAUSE", "\"" + slowGuestName + "\" caught up after " + slowGuestSeconds + " s; the game goes on.");
  slowGuestName = ""; slowGuestSeconds = 0;
 }
 static void ClearStepTiming() { issuedAt.Clear(); peerAckTick.Clear(); slowGuestName = ""; slowGuestSeconds = 0; }

 /// <summary>Round trip of steps to this guest in milliseconds (0: not measured yet).</summary>
 internal static int PeerDelayMs(Peer peer) => peerDelay.TryGetValue(peer, out double d) ? (int)Math.Round(d * 1000) : 0;

 /// <summary>Host: the window for this frame, from the slowest guest's delay and the game speed.</summary>
 static int AdaptiveWindow(float rate) {
  double worst = 0;
  foreach (var peer in guests) if (peer.Connected && peerDelay.TryGetValue(peer, out double d)) worst = Math.Max(worst, d);
  double seconds = Math.Max(WindowMinSeconds, Math.Min(WindowMaxSeconds, worst * 2 + 0.25));
  int ticks = (int)Math.Ceiling(seconds * 60 * Math.Max(1f, rate));
  ticks = Math.Max(LockWindow, Math.Min(WindowMaxTicks, ticks));
  double now = Time.realtimeSinceStartup;
  int ms = (int)(worst * 1000);
  if (now >= windowLogAt && Math.Abs(ms - lastLoggedWindowMs) >= 100) {
   windowLogAt = now + 10; lastLoggedWindowMs = ms;
   CoopLog.Write("NET", "Slowest guest answers in " + ms + " ms; the host may run up to " + ticks + " ticks (" + seconds.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + " s) ahead.");
  }
  return ticks;
 }

 // ---- guest: giving up a resync loop ----------------------------------------------------------

 /// <summary>A step gap this soon after loading the shared colony means the load itself does not match the host.</summary>
 const double FastGapSeconds = 10;
 /// <summary>After this many such gaps in a row the guest stops instead of reloading everyone again.</summary>
 const int FastGapLimit = 3;
 static double guestLoadedAt = -1;
 static int guestFastGaps;
 static bool guestSyncFailed;

 /// <summary>Guest: counts gaps that come right after a load. True when the guest gives up (no resync request).</summary>
 static bool NoteGuestGap(double now) {
  if (guestLoadedAt >= 0 && now - guestLoadedAt < FastGapSeconds) guestFastGaps++;
  else guestFastGaps = 1;
  if (guestFastGaps < FastGapLimit) return false;
  if (!guestSyncFailed) CoopLog.Write("DESYNC", "The game went out of step right after loading the shared colony " + guestFastGaps + " times in a row (local tick " + (lockClient?.Tick.ToString() ?? "-") + "); stopping instead of asking for another resync.");
  guestSyncFailed = true;
  return true;
 }

 /// <summary>Guest, at the start of the frame: leaves the session after a resync loop, with the reason.</summary>
 static bool GuestGiveUpIfLooping() {
  if (!guestSyncFailed) return false;
  guestSyncFailed = false; guestFastGaps = 0; guestLoadedAt = -1;
  string text = CoopUi.T("Diag.SyncLoop");
  CoopConsole.Advise("syncLoop", text, 0);
  bool inGame = Current.ProgramState == ProgramState.Playing;
  Stop();
  Status = text;
  if (inGame) GenScene.GoToMainMenu();
  return true;
 }

 // ---- guest: buffered, paced playback -------------------------------------------------------

 const double BufferMinSeconds = 0.06, BufferMaxSeconds = 0.6;
 static readonly Queue<StepBatch> guestSteps = new Queue<StepBatch>();
 /// <summary>When each buffered step arrived (same order as guestSteps).</summary>
 static readonly Queue<double> guestArrivals = new Queue<double>();
 /// <summary>A buffered step older than the target plus this is played at once, whatever the measured rate says.</summary>
 const double MaxExtraDelaySeconds = 0.3;
 static int guestQueuedTicks, guestNextTick = -1;
 static double guestLastArrival, guestGap, guestJitter, guestRate, guestRateAt, guestPlayAcc, guestPrimedAt = -1;
 static int guestRateTicks;
 static bool guestPrimed;

 static void ClearGuestSteps() {
  guestSteps.Clear(); guestArrivals.Clear(); guestQueuedTicks = 0; guestNextTick = -1; guestPlayAcc = 0; guestPrimed = false;
  guestLastArrival = 0; guestGap = 0; guestJitter = 0; guestRateTicks = 0; guestRateAt = 0;
 }

 /// <summary>The tick the next received step must start at: after the buffered ones.</summary>
 static int GuestExpectedTick(LockstepClient state) => guestSteps.Count > 0 && guestNextTick >= 0 ? guestNextTick : state.Tick;

 static void QueueGuestStep(StepBatch batch) {
  double now = Time.realtimeSinceStartup;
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
  guestArrivals.Enqueue(now);
  guestQueuedTicks += batch.Ticks;
  guestNextTick = batch.FromTick + batch.Ticks;
 }

 /// <summary>How much the guest keeps in hand, in seconds: enough to cover how uneven the arrivals are.</summary>
 static double GuestBufferTarget() => Math.Max(BufferMinSeconds, Math.Min(BufferMaxSeconds, guestJitter * 2.5 + 0.02));

 /// <summary>Guest, once per frame: plays buffered steps at the host's pace.</summary>
 internal static void LockstepPumpClient() {
  var state = lockClient;
  if (state == null || client == null) { if (guestSteps.Count > 0) ClearGuestSteps(); return; }
  if (guestSteps.Count == 0) { guestPrimed = false; guestPlayAcc = 0; return; }
  double now = Time.realtimeSinceStartup;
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
  var clock = System.Diagnostics.Stopwatch.StartNew();
  int played = 0;
  while (guestSteps.Count > 0 && lockClient == state && client != null) {
   var next = guestSteps.Peek();
   if (GravshipCutscene.BlocksGuestSteps && (next.Ticks > 0 || next.Commands.Any(c => !GravshipCutscene.AllowedWhileHeld(c)))) {
    GuestRequestResync("the host advanced before the local gravship transition finished");
    return;
   }
   bool overdue = now - guestArrivals.Peek() > target + MaxExtraDelaySeconds;
   if (next.Ticks > 0 && guestPlayAcc < next.Ticks * 0.5 && !overdue) break;
   if (played > 0 && clock.Elapsed.TotalMilliseconds > FrameTickBudgetMs) break;
   guestSteps.Dequeue();
   guestArrivals.Dequeue();
   guestQueuedTicks -= next.Ticks;
   guestPlayAcc = Math.Max(guestPlayAcc - next.Ticks, overdue ? 0 : double.MinValue);
   played++;
   if (!state.CanAccept(next)) { ClearGuestSteps(); GuestStepGap(state, next); return; }
   ApplyRand(new RandState { Seed = next.RandSeed, Iterations = next.RandIterations, Tick = next.FromTick });
   ApplyLockBatch(next);
   state.Accept(next);
   SendReady();
  }
  if (guestSteps.Count == 0) { guestPrimed = false; guestPlayAcc = Math.Min(guestPlayAcc, 0); }
 }
}
}
