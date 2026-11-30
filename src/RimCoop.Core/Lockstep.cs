using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace RimCoop.Core {
/// <summary>Lockstep session phase. Paused and Resync stop the clock on every peer.</summary>
public enum LockPhase : byte { Running = 0, Paused = 1, Resync = 2 }

/// <summary>
/// One lockstep step: the commands that execute at <see cref="FromTick"/> plus the number of
/// ticks every peer must simulate. The host is the only producer; peers apply batches in order.
/// A batch with zero ticks carries commands issued while the game is paused: every peer applies
/// them at the same tick without advancing the clock.
/// </summary>
public sealed class StepBatch {
 public int BatchId;
 public int FromTick;
 public int Ticks;
 // RNG state at the start of the batch. Peers adopt it before applying commands so UI/render
 // draws that differ between clients cannot shift the simulation stream.
 public uint RandSeed;
 public uint RandIterations;
 public List<Intent> Commands = new List<Intent>();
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
 public const int MaxCommandBytes = 64 * 1024;

 public static byte[] Encode(StepBatch batch) {
  if (batch == null) throw new ArgumentNullException(nameof(batch));
  if (batch.BatchId < 1 || batch.FromTick < 0) throw new InvalidDataException("Invalid batch header");
  if (batch.Commands == null || batch.Commands.Count > MaxCommands) throw new InvalidDataException("Too many commands");
  if (!ValidSize(batch.Ticks, batch.Commands.Count)) throw new InvalidDataException("Invalid step size");
  return Wire.Payload(w => {
   w.Write(batch.BatchId);
   w.Write(batch.FromTick);
   w.Write((byte)batch.Ticks);
   w.Write(batch.RandSeed);
   w.Write(batch.RandIterations);
   w.Write((ushort)batch.Commands.Count);
   foreach (var command in batch.Commands) {
    var bytes = IntentWire.Encode(command);
    if (bytes.Length < 1 || bytes.Length > MaxCommandBytes) throw new InvalidDataException("Command too large");
    w.Write(bytes.Length);
    w.Write(bytes);
   }
  });
 }

 public static StepBatch Decode(byte[] data) => Wire.Decode(data, r => {
  var batch = new StepBatch { BatchId = r.ReadInt32(), FromTick = r.ReadInt32(), Ticks = r.ReadByte(), RandSeed = r.ReadUInt32(), RandIterations = r.ReadUInt32() };
  int count = r.ReadUInt16();
  if (batch.BatchId < 1 || batch.FromTick < 0 || count > MaxCommands || !ValidSize(batch.Ticks, count)) throw new InvalidDataException("Invalid step batch");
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
/// Host-side clock. Owns the authoritative tick and the backpressure window: no new batch is
/// issued while the slowest peer is more than <see cref="Window"/> ticks behind.
/// </summary>
public sealed class LockstepHost {
 readonly Dictionary<string, int> acks = new Dictionary<string, int>();
 public int Tick { get; private set; }
 public int Window { get; set; } = 32;
 public int NextBatch { get; private set; } = 1;
 public LockPhase Phase { get; set; } = LockPhase.Paused;

 public LockstepHost(int tick) { if (tick < 0) throw new ArgumentOutOfRangeException(nameof(tick)); Tick = tick; }

 public int SlowestAck => acks.Count == 0 ? Tick : acks.Values.Min();
 public bool CanIssue => Phase == LockPhase.Running && Tick - SlowestAck < Window;
 /// <summary>A zero-tick batch never advances the clock, so the backpressure window does not limit it.</summary>
 public bool CanIssueCommandsOnly => Phase == LockPhase.Running;
 public IEnumerable<string> Peers => acks.Keys;

 public void Join(string peer, int tick) {
  if (string.IsNullOrEmpty(peer)) throw new ArgumentException("Peer required", nameof(peer));
  if (tick < 0 || tick > Tick) throw new ArgumentOutOfRangeException(nameof(tick));
  acks[peer] = tick;
 }

 public void Leave(string peer) { if (peer != null) acks.Remove(peer); }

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
  return true;
 }

 /// <summary>Returns the batch to broadcast, or null when the window is full (backpressure).</summary>
 public StepBatch? Issue(IEnumerable<Intent> commands, int ticks) {
  if (ticks < 0 || ticks > LockstepWire.MaxTicks) throw new ArgumentOutOfRangeException(nameof(ticks));
  var list = (commands ?? Enumerable.Empty<Intent>()).ToList();
  if (list.Count > LockstepWire.MaxCommands) throw new InvalidOperationException("Too many commands for one batch");
  if (ticks == 0) {
   if (list.Count == 0) throw new ArgumentOutOfRangeException(nameof(ticks), "A zero-tick batch must carry commands");
   if (!CanIssueCommandsOnly) return null;
  } else if (!CanIssue) return null;
  var batch = new StepBatch { BatchId = NextBatch++, FromTick = Tick, Ticks = ticks, Commands = list };
  Tick += ticks;
  return batch;
 }
}

/// <summary>
/// Client-side clock. Rejects gaps and stale batches; the simulation must never accept a batch
/// that does not start exactly at the local tick.
/// </summary>
public sealed class LockstepClient {
 public int Tick { get; private set; }
 public LockPhase Phase { get; set; } = LockPhase.Paused;

 public LockstepClient(int tick) { if (tick < 0) throw new ArgumentOutOfRangeException(nameof(tick)); Tick = tick; }

 public bool CanAccept(StepBatch batch) => batch != null && batch.Commands != null && LockstepWire.ValidSize(batch.Ticks, batch.Commands.Count) && batch.FromTick == Tick;

 public void Accept(StepBatch batch) {
  if (!CanAccept(batch)) throw new InvalidDataException("Step does not start at the local tick");
  Tick += batch.Ticks;
 }

 /// <summary>After a checkpoint load the local tick is replaced by the host's tick.</summary>
 public void Reset(int tick) { if (tick < 0) throw new ArgumentOutOfRangeException(nameof(tick)); Tick = tick; }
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
