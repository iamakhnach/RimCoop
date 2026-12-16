using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace RimCoop.Core {
/// <summary>Lockstep session phase. Paused and Resync stop the clock on every peer.</summary>
public enum LockPhase : byte { Running = 0, Paused = 1, Resync = 2, Faulted = 3 }

/// <summary>
/// One lockstep step: the commands that execute at <see cref="FromTick"/> plus the number of
/// ticks every peer must simulate. The host is the only producer; peers apply batches in order.
/// A batch with zero ticks carries commands issued while the game is paused: every peer applies
/// them at the same tick without advancing the clock.
/// </summary>
public sealed class StepBatch {
 public int BatchId;
 public long CheckpointRevision;
 // Commands are numbered by their position in this committed list.
 public long FirstSequence = 1;
 public long NextSequence => FirstSequence + Commands.Count;
 public int FromTick;
 public int Ticks;
 // RNG state at the start of the batch. Peers adopt it before applying commands so UI/render
 // draws that differ between clients cannot shift the simulation stream.
 public uint RandSeed;
 public uint RandIterations;
 public List<Intent> Commands;

 public StepBatch(List<Intent>? commands = null) { Commands = commands ?? new List<Intent>(); }
}

/// <summary>Compressed <c>Verse.Rand</c> state: seed plus the number of draws already consumed.</summary>
public struct RandState {
 public uint Seed;
 public uint Iterations;
 public int Tick;
 /// <summary>Players with god mode on (their command scopes, sorted, joined by '|'; "" none).</summary>
 public string GodScopes;
}

/// <summary>Wire codecs for the lockstep control messages.</summary>
public static class LockstepWire {
 public const int MaxTicks = 64;
 public const int MaxCommands = 256;
 public const int MaxBatchPayload = Wire.MaxFrame - 17;
 public const int MaxCommandBytes = 64 * 1024;

 public static byte[] Encode(StepBatch batch) {
  if (batch == null) throw new ArgumentNullException(nameof(batch));
  if (batch.BatchId < 1 || batch.CheckpointRevision < 0 || batch.FromTick < 0 || batch.FromTick > int.MaxValue - batch.Ticks) throw new InvalidDataException("Invalid batch header");
  if (batch.Commands == null || batch.Commands.Count > MaxCommands) throw new InvalidDataException("Too many commands");
  if (!ValidSequence(batch.FirstSequence, batch.Commands.Count)) throw new InvalidDataException("Invalid command sequence");
  if (!ValidSize(batch.Ticks, batch.Commands.Count)) throw new InvalidDataException("Invalid step size");
  return Wire.Payload(w => {
   w.Write(batch.BatchId);
   w.Write(batch.CheckpointRevision);
   w.Write(batch.FirstSequence);
   w.Write(batch.NextSequence - 1);
   w.Write(batch.FromTick);
   w.Write((byte)batch.Ticks);
   w.Write(batch.RandSeed);
   w.Write(batch.RandIterations);
   w.Write((ushort)batch.Commands.Count);
   foreach (var command in batch.Commands) {
    var bytes = IntentWire.Encode(command);
    if (bytes.Length < 1 || bytes.Length > MaxCommandBytes) throw new InvalidDataException("Command too large");
    if (w.BaseStream.Position + sizeof(int) + bytes.Length > MaxBatchPayload)
     throw new InvalidDataException("Step exceeds frame size");
    w.Write(bytes.Length);
    w.Write(bytes);
   }
  });
 }

 public static StepBatch Decode(byte[] data) => Wire.Decode(data, r => {
  var batch = new StepBatch { BatchId = r.ReadInt32(), CheckpointRevision = r.ReadInt64(), FirstSequence = r.ReadInt64() };
  long lastSequence = r.ReadInt64();
  batch.FromTick = r.ReadInt32();
  batch.Ticks = r.ReadByte();
  batch.RandSeed = r.ReadUInt32();
  batch.RandIterations = r.ReadUInt32();
  int count = r.ReadUInt16();
  if (batch.BatchId < 1 || batch.CheckpointRevision < 0 || batch.FromTick < 0 || batch.FromTick > int.MaxValue - batch.Ticks || count > MaxCommands || !ValidSequence(batch.FirstSequence, count) || !ValidSize(batch.Ticks, count)) throw new InvalidDataException("Invalid step batch");
  if (lastSequence != batch.FirstSequence + count - 1) throw new InvalidDataException("Incomplete command range");
  for (int i = 0; i < count; i++) {
   int length = r.ReadInt32();
   if (length < 1 || length > MaxCommandBytes) throw new InvalidDataException("Invalid command length");
   var bytes = r.ReadBytes(length);
   if (bytes.Length != length) throw new EndOfStreamException();
   batch.Commands.Add(IntentWire.Decode(bytes));
  }
  return batch;
 });

 /// <summary>1..<see cref="MaxTicks"/> ticks, or zero ticks when the batch carries commands (paused game).</summary>
 public static bool ValidSequence(long first, int count) => first >= 1 && first <= long.MaxValue - count;

 public static bool ValidSize(int ticks, int commands) => ticks >= 0 && ticks <= MaxTicks && (ticks > 0 || commands > 0);

 /// <summary>A guest's acknowledgement: its tick, and the revision of the last checkpoint it loaded (0: none),
 /// so the host can tell an answer to the latest checkpoint from one sent before it arrived.</summary>
 public static byte[] Ready(int tick, long checkpoint = 0) {
  if (tick < 0) throw new ArgumentOutOfRangeException(nameof(tick));
  return Wire.Payload(w => { w.Write(tick); w.Write(checkpoint); });
 }

 public static int Ready(byte[] data) => ReadyFull(data).tick;

 public static (int tick, long checkpoint) ReadyFull(byte[] data) => Wire.Decode(data, r => {
  int tick = r.ReadInt32();
  if (tick < 0) throw new InvalidDataException("Invalid ready tick");
  long checkpoint = r.ReadInt64();
  if (checkpoint < 0) throw new InvalidDataException("Invalid ready checkpoint");
  return (tick, checkpoint);
 });

 public static byte[] CheckpointReady(int tick, long checkpoint, string digest) {
  if (tick < 0 || checkpoint < 1 || !SyncDigest.Valid(digest)) throw new ArgumentException("Invalid checkpoint proof");
  return Wire.Payload(w => { w.Write(tick); w.Write(checkpoint); Wire.Text(w, digest); });
 }

 public static (int tick, long checkpoint, string digest) CheckpointReady(byte[] data) {
  return Wire.Decode(data, r => {
   int tick = r.ReadInt32();
   long checkpoint = r.ReadInt64();
   string digest = Wire.Text(r);
   if (tick < 0 || checkpoint < 1 || !SyncDigest.Valid(digest)) throw new InvalidDataException("Invalid checkpoint proof");
   return (tick, checkpoint, digest);
  });
 }

 public static byte[] Progress(int tick, long checkpoint, int received, int queueBytes, int sustainableTps) {
  return Wire.Payload(w => { w.Write(tick); w.Write(checkpoint); w.Write(received); w.Write(queueBytes); w.Write(sustainableTps); });
 }

 public static (int tick, long checkpoint, int received, int queueBytes, int sustainableTps) Progress(byte[] data) {
  return Wire.Decode(data, r => {
   int tick = r.ReadInt32();
   long checkpoint = r.ReadInt64();
   int received = r.ReadInt32(), queueBytes = r.ReadInt32(), sustainableTps = r.ReadInt32();
   if (tick < 0 || checkpoint < 0 || received < tick || queueBytes < 0 || sustainableTps < 0 || sustainableTps > 10000)
    throw new InvalidDataException("Invalid guest progress");
   return (tick, checkpoint, received, queueBytes, sustainableTps);
  });
 }

 public static byte[] EncodeRand(RandState state) {
  if (state.Tick < 0) throw new ArgumentOutOfRangeException(nameof(state));
  return Wire.Payload(w => { w.Write(state.Seed); w.Write(state.Iterations); w.Write(state.Tick); Wire.Text(w, state.GodScopes ?? ""); });
 }

 public static RandState Rand(byte[] data) => Wire.Decode(data, r => {
  var state = new RandState { Seed = r.ReadUInt32(), Iterations = r.ReadUInt32(), Tick = r.ReadInt32(), GodScopes = Wire.Text(r) };
  if (state.Tick < 0) throw new InvalidDataException("Invalid rand tick");
  if (state.GodScopes.Length > 16 * 64) throw new InvalidDataException("Too many god mode players");
  return state;
 });

 /// <summary>Guest asks the host to restart every peer from a fresh checkpoint.</summary>
 public static byte[] ResyncRequest(int tick) {
  if (tick < 0) throw new ArgumentOutOfRangeException(nameof(tick));
  return Wire.Payload(w => w.Write(tick));
 }

 public static int ResyncRequest(byte[] data) => Wire.Decode(data, r => {
  int tick = r.ReadInt32();
  if (tick < 0) throw new InvalidDataException("Invalid resync tick");
  return tick;
 });

 public static byte[] Desync(int tick, string digest, byte[]? detail = null) {
  if (tick < 0) throw new ArgumentOutOfRangeException(nameof(tick));
  if (!SyncDigest.Valid(digest)) throw new ArgumentException("Invalid digest", nameof(digest));
  if (detail != null && detail.Length > DesyncDetail.MaxPacked) throw new ArgumentException("Detail too large", nameof(detail));
  return Wire.Payload(w => { w.Write(tick); Wire.Text(w, digest); if (detail != null && detail.Length > 0) { w.Write(detail.Length); w.Write(detail); } });
 }

 public static void Desync(byte[] data, out int tick, out string digest) => Desync(data, out tick, out digest, out _);

 /// <summary>Reads a digest report; <paramref name="detail"/> is the packed breakdown, or empty.</summary>
 public static void Desync(byte[] data, out int tick, out string digest, out byte[] detail) {
  var tuple = Wire.Decode(data, r => {
   int t = r.ReadInt32(); string d = Wire.Text(r); byte[] extra = new byte[0];
   if (r.BaseStream.Position < r.BaseStream.Length) {
    int n = r.ReadInt32();
    if (n < 0 || n > DesyncDetail.MaxPacked) throw new InvalidDataException("Invalid desync detail");
    extra = r.ReadBytes(n); if (extra.Length != n) throw new EndOfStreamException();
   }
   return Tuple.Create(t, d, extra);
  });
  tick = tuple.Item1; digest = tuple.Item2; detail = tuple.Item3;
  if (tick < 0 || !SyncDigest.Valid(digest)) throw new InvalidDataException("Invalid desync report");
 }

 public static byte[] PostTickDigest(long checkpoint, long appliedSequence, int tick, string digest, byte[]? detail) {
  return Wire.Payload(w => { w.Write(checkpoint); w.Write(appliedSequence); w.Write(Desync(tick, digest, detail)); });
 }

 public static (long checkpoint, long appliedSequence, int tick, string digest, byte[] detail) PostTickDigest(byte[] data) {
  return Wire.Decode(data, r => {
   long checkpoint = r.ReadInt64(), appliedSequence = r.ReadInt64();
   if (checkpoint < 0 || appliedSequence < 0) throw new InvalidDataException("Invalid digest cursor");
   Desync(r.ReadBytes((int)(r.BaseStream.Length - r.BaseStream.Position)), out int tick, out string digest, out byte[] detail);
   return (checkpoint, appliedSequence, tick, digest, detail);
  });
 }

 public static byte[] Lock(LockPhase phase, string reason) {
  return Wire.Payload(w => { w.Write((byte)phase); Wire.Text(w, reason ?? ""); });
 }

 public static void Lock(byte[] data, out LockPhase phase, out string reason) {
  var tuple = Wire.Decode(data, r => Tuple.Create((LockPhase)r.ReadByte(), Wire.Text(r)));
  if (!Enum.IsDefined(typeof(LockPhase), tuple.Item1)) throw new InvalidDataException("Invalid lock phase");
  phase = tuple.Item1; reason = tuple.Item2;
 }
}

/// <summary>
/// A shared step that fails is repaired by reloading every player from the host's game. An error the reload does not
/// cure comes back at once, so after <see cref="Max"/> repairs within <see cref="WindowSeconds"/> the session stops
/// instead of reloading forever.
/// </summary>
public sealed class StepFailureBudget {
 public const int Max = 3;
 public const double WindowSeconds = 300;
 readonly List<double> times = new List<double>();

 public bool Take(double now) {
  times.RemoveAll(time => now - time >= WindowSeconds);
  if (times.Count >= Max) return false;
  times.Add(now);
  return true;
 }

 public void Clear() => times.Clear();
}

/// <summary>
/// Host-side clock. Owns the authoritative tick and the backpressure window: no new batch is
/// issued while the slowest peer is more than <see cref="Window"/> ticks behind.
/// </summary>
public sealed class LockstepHost {
 readonly Dictionary<string, int> acks = new Dictionary<string, int>();
 int slowestAck;
 public int Tick { get; private set; }
 public int Window { get; set; } = 32;
 public int NextBatch { get; private set; } = 1;
 public long NextSequence { get; private set; } = 1;
 public LockPhase Phase { get; set; } = LockPhase.Paused;

 public LockstepHost(int tick) { if (tick < 0) throw new ArgumentOutOfRangeException(nameof(tick)); Tick = tick; }

 public int AvailableTicks => Math.Max(0, Window - (Tick - SlowestAck));
 public int SlowestAck => acks.Count == 0 ? Tick : slowestAck;
 public bool CanIssue => Phase == LockPhase.Running && pending == null && AvailableTicks > 0;
 /// <summary>A zero-tick batch never advances the clock, so the backpressure window does not limit it.</summary>
 public bool CanIssueCommandsOnly => Phase == LockPhase.Running && pending == null;
 public IEnumerable<string> Peers => acks.Keys;

 public void Join(string peer, int tick) {
  if (string.IsNullOrEmpty(peer)) throw new ArgumentException("Peer required", nameof(peer));
  if (tick < 0 || tick > Tick) throw new ArgumentOutOfRangeException(nameof(tick));
  acks[peer] = tick;
  RefreshSlowest();
 }

 public void Leave(string peer) { if (peer != null && acks.Remove(peer)) RefreshSlowest(); }

 void RefreshSlowest() {
  slowestAck = Tick;
  foreach (int ack in acks.Values) slowestAck = Math.Min(slowestAck, ack);
 }

 /// <summary>Re-aligns the authoritative tick with the game after a load/transition.</summary>
 public void Realign(int tick) {
  if (tick < 0) throw new ArgumentOutOfRangeException(nameof(tick));
  if (tick == Tick) return;
  Tick = tick;
  acks.Clear();
 }

 public bool Ack(string peer, int tick) {
  if (string.IsNullOrEmpty(peer) || tick < 0 || tick > Tick) return false;
  if (acks.TryGetValue(peer, out int prior) && tick <= prior) return false;
  acks[peer] = tick;
  RefreshSlowest();
  return true;
 }

 /// <summary>Returns the batch to broadcast, or null when the window is full (backpressure).</summary>
 StepBatch? pending;
 public int SealedTick => pending == null ? Tick : pending.FromTick + pending.Ticks;

 public StepBatch? Issue(IEnumerable<Intent> commands, int ticks) {
  var batch = Seal(commands, ticks);
  if (batch != null) Complete(batch, batch.FromTick + batch.Ticks);
  return batch;
 }

 public StepBatch? Seal(IEnumerable<Intent> commands, int ticks) {
  if (ticks < 0 || ticks > LockstepWire.MaxTicks) throw new ArgumentOutOfRangeException(nameof(ticks));
  var list = (commands ?? Enumerable.Empty<Intent>()).ToList();
  if (list.Count > LockstepWire.MaxCommands) throw new InvalidOperationException("Too many commands for one batch");
  if (ticks == 0) {
   if (list.Count == 0) throw new ArgumentOutOfRangeException(nameof(ticks), "A zero-tick batch must carry commands");
   if (!CanIssueCommandsOnly) return null;
  } else if (!CanIssue || ticks > AvailableTicks) return null;
  var batch = new StepBatch(list) { BatchId = NextBatch++, FromTick = Tick, Ticks = ticks, FirstSequence = NextSequence };
  pending = batch;
  return batch;
 }

 public void Complete(StepBatch batch, int gameTick) {
  if (!ReferenceEquals(batch, pending) || gameTick != SealedTick)
   throw new InvalidOperationException("Simulation did not complete the sealed step");
  Tick = gameTick;
  NextSequence = batch.NextSequence;
  pending = null;
 }
}

/// <summary>
/// Client-side clock. Rejects gaps and stale batches; the simulation must never accept a batch
/// that does not start exactly at the local tick.
/// </summary>
public sealed class LockstepClient {
 public int Tick { get; private set; }
 public int NextBatch { get; private set; } = 1;
 public long NextSequence { get; private set; } = 1;
 public LockPhase Phase { get; set; } = LockPhase.Paused;

 public LockstepClient(int tick) { if (tick < 0) throw new ArgumentOutOfRangeException(nameof(tick)); Tick = tick; }

 public bool CanAccept(StepBatch batch) => CanAcceptAt(batch, Tick, NextBatch, NextSequence);

 /// <summary>Validates the end of the arrival queue as well as the applied simulation cursor.</summary>
 public static bool CanAcceptAt(StepBatch batch, int tick, int nextBatch, long nextSequence = 1) =>
  batch != null && batch.Commands != null && LockstepWire.ValidSize(batch.Ticks, batch.Commands.Count)
  && batch.FromTick == tick && batch.BatchId == nextBatch && batch.FirstSequence == nextSequence
  && LockstepWire.ValidSequence(batch.FirstSequence, batch.Commands.Count);

 public void Accept(StepBatch batch) {
  if (!CanAccept(batch)) throw new InvalidDataException("Unexpected step tick or batch ID");
  Tick += batch.Ticks;
  NextBatch++;
  NextSequence = batch.NextSequence;
 }

 /// <summary>After a checkpoint load the local tick is replaced by the host's tick.</summary>
 public void Reset(int tick) { if (tick < 0) throw new ArgumentOutOfRangeException(nameof(tick)); Tick = tick; NextBatch = 1; NextSequence = 1; }
}

/// <summary>Wall-clock pacing for the host. This controller never advances either simulation cursor.</summary>
public sealed class AdaptiveFlow {
 public const double SoftDriftSeconds = 0.25, HardDriftSeconds = 1.0;
 public const double SampleSeconds = 0.25, RecoverySeconds = 1, RecoveryStep = 1.15;
 /// <summary>A guest backlog of this many seconds that does not shrink slows the host.</summary>
 public const double QueueLimitSeconds = 0.4;
 public double RequestedTps { get; private set; }
 public double EffectiveTps { get; private set; }
 public int HardDriftLimit => Math.Max(1, (int)Math.Ceiling(RequestedTps * HardDriftSeconds));

 public static int CommandLeadTicks(double effectiveTps, double rttMs, double jitterMs) {
  // RTT covers travel in both directions. Add jitter and a local dispatch margin.
  double budgetMs = Math.Max(30, Math.Min(500, rttMs + 2 * jitterMs + 20));
  return Math.Max(1, (int)Math.Ceiling(effectiveTps * budgetMs / 1000));
 }
 /// <summary>Ticks of drift that the link alone explains. A step travels to the guest and its report travels
 /// back, so the whole round trip counts, plus half the reporting interval.</summary>
 public static double ReportDelayTicks(double effectiveTps, double requestedTps, double rttMs, double reportSeconds) =>
  Math.Min(requestedTps * 0.75, effectiveTps * (Math.Max(0, rttMs) / 1000 + reportSeconds / 2));

 /// <summary>The most one rendered frame may spend catching up: RimWorld itself lets its speeds take about this much.</summary>
 public const double CatchUpBudgetMs = 40;
 /// <summary>
 /// Guest: how long one rendered frame may simulate committed ticks. With a small backlog it is the player's setting.
 /// A guest that falls behind trades frame rate for ticks, as single-player does; with a fixed budget the ticks per
 /// second were capped by the frame rate, and the queue only grew on the higher speeds.
 /// </summary>
 public static double GuestFrameBudgetMs(double settingMs, double behindSeconds) =>
  Math.Max(settingMs, Math.Min(CatchUpBudgetMs, settingMs + (behindSeconds - 0.05) * 250));

 double lastSample, stableSince = -1, smoothedDrift, smoothedQueue;
 int pressureSamples;

 public double Sample(double now, double requestedTps, int drift, double sustainableTps, double reportDelayTicks = 0, int guestQueue = 0) {
  if (requestedTps != RequestedTps) {
   RequestedTps = EffectiveTps = requestedTps;
   lastSample = now;
   smoothedDrift = Math.Max(0, drift - reportDelayTicks);
   smoothedQueue = Math.Max(0, guestQueue);
   stableSince = -1;
   pressureSamples = 0;
  }
  if (requestedTps <= 0 || now - lastSample < SampleSeconds) return EffectiveTps;
  lastSample = now;
  double prior = smoothedDrift;
  smoothedDrift = prior * 0.6 + Math.Max(0, drift - reportDelayTicks) * 0.4;
  double softLimit = Math.Max(1, requestedTps * SoftDriftSeconds);
  bool rising = smoothedDrift > prior + 0.5;
  bool cpuLimited = sustainableTps > 0 && sustainableTps < EffectiveTps * 0.95;
  // A large lag that does not shrink counts too: a guest can be too slow without the lag growing any further.
  bool stuck = smoothedDrift >= softLimit * 2 && smoothedDrift > prior - softLimit * 0.1;
  // The guest's own unplayed ticks, whatever the ping. Counted in seconds at the current rate: the limits above are
  // ticks of the requested speed, so a slow guest could stay well over a second behind on x3 without reaching them.
  // The limit is above the backlog at which the guest already spends its whole catch-up budget (GuestFrameBudgetMs).
  double priorQueue = smoothedQueue;
  smoothedQueue = priorQueue * 0.6 + Math.Max(0, guestQueue) * 0.4;
  double queueLimit = Math.Max(8, EffectiveTps * QueueLimitSeconds);
  bool queued = smoothedQueue >= queueLimit && smoothedQueue > priorQueue - EffectiveTps * 0.025;
  bool pressure = queued || drift >= HardDriftLimit || (smoothedDrift >= softLimit && (rising || cpuLimited)) || stuck;
  pressureSamples = pressure ? pressureSamples + 1 : 0;
  if (pressureSamples >= 2) {
   EffectiveTps = Math.Max(Math.Min(1, requestedTps), EffectiveTps * 0.85);
   pressureSamples = 0;
  }
  if (drift >= HardDriftLimit || smoothedDrift > softLimit * 0.75 || cpuLimited
   || smoothedQueue > queueLimit * 0.75) stableSince = -1;
  else if (stableSince < 0) stableSince = now;
  else if (now - stableSince >= RecoverySeconds) EffectiveTps = Math.Min(requestedTps, EffectiveTps * RecoveryStep);
  return EffectiveTps;
 }
}

/// <summary>Deterministic digest reporting schedule (every <see cref="Interval"/> ticks).</summary>
public sealed class DigestSchedule {
 public int Interval { get; }
 public int Next { get; private set; }

 public DigestSchedule(int tick, int interval = 60) {
  if (tick < 0 || interval < 1) throw new ArgumentOutOfRangeException(nameof(tick));
  Interval = interval;
  Next = (tick / interval + 1) * interval;
 }

 public bool Due(int tick) => tick >= Next;

 public void Advance(int tick) { while (Next <= tick) Next += Interval; }
}
}
