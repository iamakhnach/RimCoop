using System;
using System.Collections.Generic;
using System.Linq;
using RimCoop.Core;

namespace RimCoop.LockstepTests;

/// <summary>
/// Dependency-free tests for the deterministic lockstep layer: batch framing, host clock
/// backpressure, client tick acceptance, RNG and digest messages.
/// Run: dotnet run --project tests/RimCoop.LockstepTests
/// </summary>
internal static class Program
{
	static int passed;
	static int failed;

	static int Main()
	{
		Test("step batch round-trips header and command order", BatchRoundTrip);
		Test("step batch rejects invalid tick counts", BatchRejectsInvalidTicks);
		Test("step batch rejects trailing payload", BatchRejectsTrailingPayload);
		Test("ready, rand, desync and lock messages round-trip", ControlMessagesRoundTrip);
		Test("desync rejects an invalid digest", DesyncRejectsBadDigest);
		Test("resync request round-trips and validates", ResyncRequestRoundTrip);
		Test("host seals without completing and cannot exceed its remaining window", HostSeal);
		Test("partial command ranges and sequence holes cannot advance the client", MissingCommands);
		Test("host advances its tick when issuing a batch", HostAdvances);
		Test("host refuses to issue while paused", HostPaused);
		Test("host applies backpressure for a slow peer", HostBackpressure);
		Test("host ignores stale and future acknowledgements", HostRejectsBadAcks);
		Test("client accepts sequential batches", ClientAcceptsSequence);
		Test("client rejects a batch that skips ticks", ClientRejectsGap);
		Test("paused batches cannot be replayed or skipped at the same tick", ClientRejectsPausedBatchReplayAndGap);
		Test("adaptive pacing ignores a spike and backs off under sustained drift", AdaptivePacing);
		Test("a guest behind on x3 spends more of the frame and catches up", GuestCatchUp);
		Test("a lag that stops growing still slows the host", SteadyLagSlowsDown);
		Test("a guest queue that stays slows the host, a draining one does not", GuestQueueSlowsHost);
		Test("ordered commits preserve one million modeled ticks with different TPS and delays", DelayedCommitMatrix);
		Test("digest schedule fires every interval", DigestScheduleWorks);
		Test("filth snapshot round-trips", FilthRoundTrip);
		Test("pather snapshot round-trips", PatherRoundTrip);
		Test("zero-tick command batch round-trips and keeps the clock", ZeroTickBatch);
		Test("host issues paused commands even with a full window", ZeroTickIgnoresWindow);
		Test("routing queues, answers or rejects each command kind", RoutingDecisions);
		Test("command retries return the final execution outcome", CommandRetryGetsFinalOutcome);
		Test("target list round-trips cells and things", TargetListRoundTrip);
		Test("target list rejects malformed input", TargetListRejects);
		Test("stable object keys match across instances and keep the wire format", StableKeysAcrossPeers);
		Test("idle peer keeps the connection alive from its writer thread", PeerKeepAlive);
		Test("guests can never send the host-only save sync", SaveSyncHostOnly);
		Test("checkpoints travel compressed and survive the round trip", CheckpointPacking);
		Test("checkpoint revisions advance within one connection and reset on reconnect", CheckpointRevisions);

		Console.WriteLine();
		Console.WriteLine($"{passed} passed, {failed} failed");
		return failed == 0 ? 0 : 1;
	}

	static void Test(string name, Action body)
	{
		try { body(); passed++; Console.WriteLine($"PASS  {name}"); }
		catch (Exception ex) { failed++; Console.WriteLine($"FAIL  {name}\n      {ex.GetType().Name}: {ex.Message}"); }
	}

	static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

	static void Throws<T>(Action action, string message) where T : Exception
	{
		try { action(); }
		catch (T) { return; }
		throw new InvalidOperationException(message);
	}

	static void FilthRoundTrip()
	{
		var entries = new List<FilthEntry>
		{
			new FilthEntry { Def = "Filth_RubbleRock", X = 10, Z = 20, Thickness = 3, GrowTick = 100, DisappearAfterTicks = 60000 },
			new FilthEntry { Def = "Filth_Dirt", X = 11, Z = 21, Thickness = 1, GrowTick = 200, DisappearAfterTicks = 120000 }
		};
		FilthWire.Decode(FilthWire.Encode("7", entries), out string map, out var read);
		Check(map == "7" && read.Count == 2, "filth header changed");
		Check(read[0].Def == entries[0].Def && read[0].X == 10 && read[0].Thickness == 3 && read[1].GrowTick == 200, "filth entry changed");
	}

	static void PatherRoundTrip()
	{
		var entries = new List<PatherEntry>
		{
			new PatherEntry { Pawn = 42, NextX = 5, NextZ = 6, CostLeft = 1.5f, CostTotal = 50f, LastMovedTick = 900, Nodes = new List<PathCell> { new PathCell { X = 7, Z = 8 }, new PathCell { X = 5, Z = 6 } } }
		};
		PatherWire.Decode(PatherWire.Encode("7", entries), out string map, out var read);
		Check(map == "7" && read.Count == 1, "pather header changed");
		Check(read[0].Pawn == 42 && read[0].CostLeft == 1.5f && read[0].Nodes.Count == 2 && read[0].Nodes[0].X == 7, "pather entry changed");
	}

	static Intent Command(long id, ActionKind kind = ActionKind.Move) => new Intent
	{
		Scope = new string('a', 32),
		Id = id,
		Action = kind,
		Map = "1",
		Pawn = 42,
		X = 3,
		Z = 4,
		Value = 1
	};

	static void BatchRoundTrip()
	{
		var batch = new StepBatch
		{
			BatchId = 7,
			FromTick = 1200,
			CheckpointRevision = 12,
			FirstSequence = 51,
			Ticks = 4,
			Commands = new List<Intent> { Command(1), Command(2, ActionKind.Draft), Command(3, ActionKind.Build) }
		};
		var decoded = LockstepWire.Decode(LockstepWire.Encode(batch));
		Check(decoded.BatchId == batch.BatchId && decoded.CheckpointRevision == 12 && decoded.FirstSequence == 51, "batch identity changed");
		Check(decoded.FromTick == batch.FromTick, "from tick changed");
		Check(decoded.Ticks == batch.Ticks, "tick count changed");
		Check(decoded.Commands.Count == 3, "command count changed");
		Check(decoded.Commands.Select(c => c.Id).SequenceEqual(new long[] { 1, 2, 3 }), "command order changed");
		Check(decoded.Commands[1].Action == ActionKind.Draft && decoded.Commands[1].Pawn == 42, "command payload changed");
	}

	static void BatchRejectsInvalidTicks()
	{
		Throws<InvalidDataException>(() => LockstepWire.Encode(new StepBatch { BatchId = 1, FromTick = 0, Ticks = 0 }), "zero ticks accepted");
		Throws<InvalidDataException>(() => LockstepWire.Encode(new StepBatch { BatchId = 1, FromTick = 0, Ticks = LockstepWire.MaxTicks + 1 }), "oversized step accepted");
		Throws<InvalidDataException>(() => LockstepWire.Encode(new StepBatch { BatchId = 0, FromTick = 0, Ticks = 1 }), "zero batch id accepted");
	}

	static void BatchRejectsTrailingPayload()
	{
		var bytes = LockstepWire.Encode(new StepBatch { BatchId = 1, FromTick = 0, Ticks = 1 });
		var longer = new byte[bytes.Length + 1];
		Array.Copy(bytes, longer, bytes.Length);
		Throws<InvalidDataException>(() => LockstepWire.Decode(longer), "trailing bytes accepted");
	}

	static void ControlMessagesRoundTrip()
	{
		Check(LockstepWire.Ready(LockstepWire.Ready(1234)) == 1234, "ready changed");
		Check(LockstepWire.ReadyFull(LockstepWire.Ready(77, 9)) == (77, 9L), "ready checkpoint revision changed");
		var rand = LockstepWire.Rand(LockstepWire.EncodeRand(new RandState { Seed = 0xDEADBEEF, Iterations = 99, Tick = 55, GodScopes = "aaa|bbb" }));
		Check(rand.Seed == 0xDEADBEEF && rand.Iterations == 99 && rand.Tick == 55 && rand.GodScopes == "aaa|bbb", "rand state changed");
		var digest = SyncDigest.Combine("tick=5", "pawns=abc");
		LockstepWire.Desync(LockstepWire.Desync(77, digest), out int tick, out string read);
		Check(tick == 77 && read == digest, "desync changed");
		var proof = LockstepWire.CheckpointReady(LockstepWire.CheckpointReady(77, 9, digest));
		Check(proof == (77, 9L, digest), "checkpoint proof changed");
		Throws<ArgumentException>(() => LockstepWire.CheckpointReady(77, 0, digest), "invalid checkpoint revision encoded");
		var report = LockstepWire.PostTickDigest(LockstepWire.PostTickDigest(9, 128, tick, digest, new byte[] { 4 }));
		Check(report.checkpoint == 9 && report.appliedSequence == 128 && report.tick == 77 && report.digest == digest
			&& report.detail.SequenceEqual(new byte[] { 4 }), "post-tick checksum cursor changed");
		Check(LockstepWire.Progress(LockstepWire.Progress(77, 9, 80, 1200, 200)) == (77, 9L, 80, 1200, 200), "progress report changed");
		LockstepWire.Lock(LockstepWire.Lock(LockPhase.Resync, "reload"), out LockPhase phase, out string reason);
		Check(phase == LockPhase.Resync && reason == "reload", "lock state changed");
	}

	static void ResyncRequestRoundTrip()
	{
		var bytes = LockstepWire.ResyncRequest(1234);
		Check(LockstepWire.ResyncRequest(bytes) == 1234, "resync tick changed");
		Throws<ArgumentOutOfRangeException>(() => LockstepWire.ResyncRequest(-1), "negative resync tick accepted");
		Throws<System.IO.IOException>(() => LockstepWire.ResyncRequest(new byte[] { 0xff }), "truncated resync payload accepted");
	}

	static void DesyncRejectsBadDigest()
	{
		Throws<ArgumentException>(() => LockstepWire.Desync(1, "not-a-digest"), "bad digest accepted on encode");
		var payload = Wire.Payload(w => { w.Write(1); Wire.Text(w, "short"); });
		Throws<InvalidDataException>(() => LockstepWire.Desync(payload, out _, out _), "bad digest accepted on decode");
	}

	static void HostSeal()
	{
		var host = new LockstepHost(10) { Phase = LockPhase.Running, Window = 2 };
		host.Join("slow", 10);
		Check(host.Seal(Array.Empty<Intent>(), 3) == null, "sealed past the next pacing limit");
		var batch = host.Seal(new[] { Command(1) }, 2)!;
		Check(host.Tick == 10 && host.SealedTick == 12 && host.NextSequence == 1, "seal changed the executed cursor");
		Check(host.Seal(Array.Empty<Intent>(), 1) == null, "overlapping seal accepted");
		Throws<InvalidOperationException>(() => host.Complete(batch, 11), "partial execution accepted");
		host.Complete(batch, 12);
		Check(host.Tick == 12 && host.NextSequence == 2, "completed cursor did not advance");
		Throws<InvalidOperationException>(() => host.Complete(batch, 12), "step completed twice");
	}

	static void MissingCommands()
	{
		var host = new LockstepHost(0) { Phase = LockPhase.Running };
		var state = new LockstepClient(0);
		var first = host.Issue(new[] { Command(11), Command(12) }, 1)!;
		var next = host.Issue(Array.Empty<Intent>(), 1)!;
		var payload = LockstepWire.Encode(first);
		Throws<EndOfStreamException>(() => LockstepWire.Decode(payload.Take(payload.Length - 1).ToArray()), "truncated batch decoded");
		Check(!state.CanAccept(next), "missing commit accepted");
		byte[] incomplete = payload.ToArray();
		incomplete[sizeof(int) + 2 * sizeof(long)]--;
		Throws<InvalidDataException>(() => LockstepWire.Decode(incomplete), "incomplete command range decoded");
		state.Accept(LockstepWire.Decode(payload));
		next.FirstSequence++;
		Check(!state.CanAccept(next), "command sequence gap accepted");
	}

	static void HostAdvances()
	{
		var host = new LockstepHost(100) { Phase = LockPhase.Running };
		host.Join("guest", 100);
		var batch = host.Issue(new[] { Command(1) }, 2);
		Check(batch != null, "host did not issue a batch");
		Check(batch!.FromTick == 100 && batch.Ticks == 2 && batch.BatchId == 1, "batch header wrong");
		Check(host.Tick == 102, "host tick did not advance");
	}

	static void HostPaused()
	{
		var host = new LockstepHost(100);
		host.Join("guest", 100);
		Check(host.Issue(Array.Empty<Intent>(), 1) == null, "paused host issued a batch");
	}

	static void HostBackpressure()
	{
		var host = new LockstepHost(0) { Phase = LockPhase.Running, Window = 4 };
		host.Join("slow", 0);
		host.Join("fast", 0);
		Check(host.Issue(Array.Empty<Intent>(), 2) != null, "first batch refused");
		Check(host.Issue(Array.Empty<Intent>(), 2) != null, "second batch refused");
		Check(host.Issue(Array.Empty<Intent>(), 2) == null, "window did not apply backpressure");
		host.Ack("fast", 4);
		Check(host.Issue(Array.Empty<Intent>(), 2) == null, "slow peer was ignored");
		host.Ack("slow", 4);
		Check(host.Issue(Array.Empty<Intent>(), 2) != null, "acks did not unblock the host");
	}

	static void HostRejectsBadAcks()
	{
		var host = new LockstepHost(10) { Phase = LockPhase.Running };
		host.Join("guest", 10);
		Check(!host.Ack("guest", -1), "negative ack accepted");
		Check(!host.Ack("guest", 20), "future ack accepted");
		Check(!host.Ack("guest", 5), "stale ack accepted");
		host.Issue(Array.Empty<Intent>(), 1);
		Check(host.Tick == 11, "host did not advance");
		Check(host.Ack("guest", 11), "valid ack rejected");
		Check(!host.Ack("guest", 11), "duplicate ack accepted");
		Check(!host.Ack("", 1), "empty peer accepted");
	}

	static void ClientAcceptsSequence()
	{
		var client = new LockstepClient(0);
		for (int i = 0; i < 5; i++)
		{
			var batch = new StepBatch { BatchId = i + 1, FromTick = client.Tick, Ticks = 3 };
			Check(client.CanAccept(batch), "sequential batch rejected");
			client.Accept(batch);
		}
		Check(client.Tick == 15, "client tick did not advance");
	}

	static void ClientRejectsGap()
	{
		var client = new LockstepClient(0);
		Check(!client.CanAccept(new StepBatch { BatchId = 1, FromTick = 2, Ticks = 1 }), "gap accepted");
		Throws<InvalidDataException>(() => client.Accept(new StepBatch { BatchId = 1, FromTick = 5, Ticks = 1 }), "gap applied");
	}

	static void ClientRejectsPausedBatchReplayAndGap()
	{
		var client = new LockstepClient(100);
		var first = new StepBatch { BatchId = 1, FromTick = 100, Commands = { Cmd(ActionKind.Draft, 1) } };
		var second = new StepBatch { BatchId = 2, FromTick = 100, FirstSequence = 2, Commands = { Cmd(ActionKind.Draft, 0) } };
		Check(!client.CanAccept(second), "missing zero-tick batch accepted");
		Check(LockstepClient.CanAcceptAt(second, 100, 2, 2), "valid buffered successor rejected");
		Check(!LockstepClient.CanAcceptAt(first, 100, 2), "buffered duplicate accepted");
		client.Accept(first);
		Throws<InvalidDataException>(() => client.Accept(first), "duplicate zero-tick batch applied");
		client.Accept(second);
		Check(client.Tick == 100 && client.NextBatch == 3, "paused cursor did not advance");
		client.Reset(100);
		Check(client.CanAccept(first), "checkpoint did not restart batch numbering");
	}

	static void CommandRetryGetsFinalOutcome()
	{
		var command = Cmd(ActionKind.Draft, 1);
		var ledger = new CommandLedger(command.Scope);
		int admissions = 0;
		Check(ledger.Execute(command, true, 10, _ => { admissions++; return null; }).Accepted, "command was not admitted");
		ledger.Complete(new Outcome { Scope = command.Scope, Id = command.Id, Tick = 15, Reason = "pawn no longer exists" });
		var replay = ledger.Execute(command, true, 20, _ => { admissions++; return null; });
		Check(replay.Replayed && !replay.Accepted && replay.Tick == 15 && replay.Reason == "pawn no longer exists",
			"retry returned the queued admission after execution failed");
		command.Value++;
		var conflict = ledger.Execute(command, true, 21, _ => { admissions++; return null; });
		Check(conflict.ProtocolViolation && !conflict.Accepted, "a conflicting command ID was not marked as a protocol violation");
		Check(admissions == 1, "retry re-enqueued the command");
	}

	static void AdaptivePacing()
	{
		Check(AdaptiveFlow.CommandLeadTicks(60, 10, 0) == 2, "minimum delivery budget changed");
		Check(AdaptiveFlow.CommandLeadTicks(360, 500, 150) == 180, "maximum delivery budget changed");
		// A healthy guest on a 600 ms link trails by the round trip; that alone must not slow the game.
		var far = new AdaptiveFlow();
		double allowed = AdaptiveFlow.ReportDelayTicks(180, 180, 600, 0.1);
		for (int i = 0; i <= 40; i++) far.Sample(i * 0.25, 180, i % 2 == 0 ? 126 : 140, 700, allowed);
		Check(far.EffectiveTps == 180, "network delay alone reduced speed");
		var flow = new AdaptiveFlow();
		Check(flow.Sample(0, 360, 0, 500) == 360 && flow.HardDriftLimit == 360, "incorrect requested rate");
		Check(flow.Sample(0.25, 360, 360, 500) == 360, "one spike reduced speed");
		Check(flow.Sample(0.5, 360, 12, 500) == 360, "spike did not clear");
		flow.Sample(0.75, 360, 360, 100);
		Check(flow.Sample(1, 360, 360, 100) == 306, "sustained drift did not reduce speed");
		for (int i = 5; i <= 9; i++) flow.Sample(i * 0.25, 360, 0, 500);
		Check(flow.EffectiveTps == 306, "speed recovered before the stable interval");
		for (int i = 10; i <= 16; i++) flow.Sample(i * 0.25, 360, 0, 500);
		Check(flow.EffectiveTps == 360, "speed did not recover to the request");
		// A long hitch (a join, a save) cuts the rate several times; it must be back within seconds.
		var hitch = new AdaptiveFlow();
		hitch.Sample(0, 180, 0, 700);
		for (int i = 1; i <= 8; i++) hitch.Sample(i * 0.25, 180, 180, 700);
		Check(hitch.EffectiveTps < 100, "a long hitch did not reduce speed");
		for (int i = 9; i <= 22; i++) hitch.Sample(i * 0.25, 180, 20, 700, 9);
		Check(hitch.EffectiveTps == 180, "speed did not recover within 3.5 s after a long hitch");
	}

	static void GuestCatchUp()
	{
		Check(AdaptiveFlow.GuestFrameBudgetMs(8, -0.05) == 8 && AdaptiveFlow.GuestFrameBudgetMs(8, 0.05) == 8, "a small backlog changed the budget");
		Check(AdaptiveFlow.GuestFrameBudgetMs(8, 0.2) == AdaptiveFlow.CatchUpBudgetMs, "the full budget comes too late");
		Check(AdaptiveFlow.GuestFrameBudgetMs(8, 5) == AdaptiveFlow.CatchUpBudgetMs, "catch-up budget is unbounded");
		// 360 ticks a second arrive; a tick costs 1.75 ms and the rest of a frame 10 ms.
		double Backlog(bool adapt) {
			const double tickMs = 1.75, renderMs = 10, tps = 360;
			double queued = 0, elapsed = 0, frameMs = renderMs + 8;
			while (elapsed < 60000) {
				queued += tps * frameMs / 1000;
				double budget = adapt ? AdaptiveFlow.GuestFrameBudgetMs(8, queued / tps) : 8;
				int played = Math.Min((int)Math.Min(queued, 30), (int)Math.Ceiling(budget / tickMs));
				queued -= played;
				elapsed += frameMs = renderMs + played * tickMs;
			}
			return queued / tps;
		}
		Check(Backlog(false) > 5, "the model does not reproduce the growing queue");
		Check(Backlog(true) < 0.5, "the guest did not keep up on x3");
	}

	static void SteadyLagSlowsDown()
	{
		// The guest runs at the host's pace but a second behind it: no growth, no CPU report, and yet it must drain.
		var flow = new AdaptiveFlow();
		flow.Sample(0, 360, 250, 700);
		for (int i = 1; i <= 4; i++) flow.Sample(i * 0.25, 360, 250, 700);
		Check(flow.EffectiveTps < 360, "a standing lag did not reduce speed");
		var rtt = new RecentMinimum(4);
		foreach (int sample in new[] { 80, 400, 900, 1500 }) rtt.Add(sample);
		Check(rtt.Value == 80, "backlogged probes replaced the link round trip");
		for (int i = 0; i < 4; i++) rtt.Add(200);
		Check(rtt.Value == 200, "an old round trip never expired");
	}

	static void GuestQueueSlowsHost()
	{
		// 150 ticks of lag stay under the lag limits of x3; only the guest's own queue shows they are not the link.
		var link = new AdaptiveFlow();
		var queue = new AdaptiveFlow();
		for (int i = 0; i <= 8; i++) {
			link.Sample(i * 0.25, 360, 150, 700);
			queue.Sample(i * 0.25, 360, 150, 700, 0, 150);
		}
		Check(link.EffectiveTps == 360, "lag without a guest queue reduced speed");
		Check(queue.EffectiveTps < 360, "a standing guest queue did not reduce speed");
		var draining = new AdaptiveFlow();
		for (int i = 0; i <= 8; i++) draining.Sample(i * 0.25, 360, 0, 700, 0, 400 - i * 30);
		Check(draining.EffectiveTps == 360, "a draining queue reduced speed");
	}

	static void DelayedCommitMatrix()
	{
		foreach (var (tps, rttMs, capacity) in new[] { (60, 10, 4), (180, 100, 4), (360, 300, 3), (360, 500, 2) }) {
			const int target = 250000;
			var host = new LockstepHost(0) { Phase = LockPhase.Running };
			host.Join("guest", 0);
			var guest = new LockstepClient(0);
			var flow = new AdaptiveFlow();
			var delivery = new Queue<(StepBatch batch, int due)>();
			var reports = new Queue<(int tick, int due)>();
			var rand = new Random(17);
			var expected = new Dictionary<int, uint>();
			uint hostState = 1, guestState = 1;
			double credit = 0;
			int lastDelivery = 0;
			var noCommands = Array.Empty<Intent>();
			for (int ms = 0; guest.Tick < target; ms += 10) {
				if (ms >= 18000000) throw new InvalidOperationException("modeled clock stalled");
				while (reports.Count > 0 && reports.Peek().due <= ms) host.Ack("guest", reports.Dequeue().tick);
				double rate = flow.Sample(ms / 1000.0, tps, host.Tick - host.SlowestAck, capacity * 100, rttMs * tps / 2000.0);
				host.Window = flow.HardDriftLimit;
				credit = Math.Min(5, credit + rate / 100);
				while (credit >= 1 && host.Tick < target && host.CanIssue) {
					int tick = host.Tick + 1;
					var commands = tick % 113 == 0 ? new[] { Command(tick), Command(tick + target) } : noCommands;
					var batch = host.Seal(commands, 1)!;
					hostState = ModelTick(hostState, batch);
					expected.Add(tick, hostState);
					host.Complete(batch, tick);
					Check(host.Tick - host.SlowestAck <= host.Window, "host exceeded hard window");
					lastDelivery = Math.Max(lastDelivery, ms + rttMs / 2 + rand.Next(rttMs >= 100 ? 151 : 3));
					delivery.Enqueue((batch, lastDelivery));
					credit--;
				}
				// Stop the guest for up to five seconds without losing reliable commits.
				if (ms % 30000 >= 5000) {
					for (int i = 0; i < capacity && delivery.Count > 0 && delivery.Peek().due <= ms; i++) {
						var batch = delivery.Dequeue().batch;
						Check(guest.CanAccept(batch), "guest rejected a contiguous commit");
						guestState = ModelTick(guestState, batch);
						guest.Accept(batch);
						Check(expected[guest.Tick] == guestState, "states differ at the same tick");
						expected.Remove(guest.Tick);
						Check(!guest.CanAccept(batch), "committed replay accepted");
					}
				}
				if (ms % 100 == 0) reports.Enqueue((guest.Tick, ms + rttMs / 2));
			}
			Check(hostState == guestState && expected.Count == 0, "final states differ");
		}
	}

	static uint ModelTick(uint state, StepBatch batch)
	{
		foreach (var command in batch.Commands) state = unchecked(state * 16777619u ^ (uint)command.Id);
		return unchecked(state * 1664525u + 1013904223u);
	}

	static void DigestScheduleWorks()
	{
		var schedule = new DigestSchedule(0, 60);
		Check(!schedule.Due(59), "digest fired early");
		Check(schedule.Due(60), "digest did not fire");
		schedule.Advance(60);
		Check(!schedule.Due(61), "digest repeated");
		Check(schedule.Due(120), "digest did not repeat");
	}

	static Intent Cmd(ActionKind action, int value = 0, int x = 0, string option = "") =>
		new Intent { Scope = new string('a', 32), Id = 1, Action = action, Value = value, X = x, Option = option, Map = "0" };

	static void ZeroTickBatch()
	{
		Throws<InvalidDataException>(() => LockstepWire.Encode(new StepBatch { BatchId = 1, FromTick = 5, Ticks = 0 }), "empty zero-tick batch accepted");
		var batch = new StepBatch { BatchId = 1, FromTick = 5, Ticks = 0, Commands = { Cmd(ActionKind.Draft, 1) } };
		var copy = LockstepWire.Decode(LockstepWire.Encode(batch));
		Check(copy.Ticks == 0 && copy.Commands.Count == 1, "zero-tick batch did not round-trip");
		var client = new LockstepClient(5);
		Check(client.CanAccept(copy), "zero-tick batch rejected by client");
		client.Accept(copy);
		Check(client.Tick == 5, "zero-tick batch advanced the client clock");
		Check(!client.CanAccept(new StepBatch { BatchId = 2, FromTick = 5, Ticks = 0 }), "empty zero-tick batch accepted by client");
	}

	static void ZeroTickIgnoresWindow()
	{
		var host = new LockstepHost(0) { Phase = LockPhase.Running, Window = 2 };
		host.Join("guest", 0);
		host.Issue(Array.Empty<Intent>(), 2);
		Check(host.Issue(Array.Empty<Intent>(), 1) == null, "window not enforced");
		var paused = host.Issue(new[] { Cmd(ActionKind.Speed, 1) }, 0);
		Check(paused != null && paused.Ticks == 0 && paused.FromTick == 2 && host.Tick == 2, "paused command batch not issued");
		Throws<ArgumentOutOfRangeException>(() => host.Issue(Array.Empty<Intent>(), 0), "empty zero-tick batch issued");
		host.Phase = LockPhase.Paused;
		Check(host.Issue(new[] { Cmd(ActionKind.Speed, 1) }, 0) == null, "commands issued while the session is paused for a join");
	}

	static void RoutingDecisions()
	{
		LockRoute R(Intent c) => LockstepRouting.Route(c, out _);
		Check(R(Cmd(ActionKind.Draft, 1)) == LockRoute.Queue, "draft not queued");
		Check(R(Cmd(ActionKind.World, (int)WorldAction.SelectMap)) == LockRoute.HostOnly, "map selection not host-only");
		Check(R(Cmd(ActionKind.World, (int)WorldAction.Commit)) == LockRoute.Reject, "trade commit not rejected");
		Check(R(Cmd(ActionKind.Info, (int)InfoAction.Object)) == LockRoute.HostOnly, "info not host-only");
		Check(R(Cmd(ActionKind.Info, (int)InfoAction.DismissLetter)) == LockRoute.Reject, "letter dismissal not rejected");
		Check(R(Cmd(ActionKind.Building, (int)BuildingAction.Inspect)) == LockRoute.HostOnly, "building inspect not host-only");
		Check(R(Cmd(ActionKind.Building, (int)BuildingAction.Priority)) == LockRoute.Queue, "storage priority not queued");
		Check(R(Cmd(ActionKind.Building, (int)BuildingAction.Dialog)) == LockRoute.Reject, "native dialog not rejected");
		var bed = Cmd(ActionKind.Building, (int)BuildingAction.Setting); bed.Stuff = "bedtype";
		Check(R(bed) == LockRoute.Reject, "bed type conversion not rejected");
		Check(R(Cmd(ActionKind.PawnCare, (int)PawnCareAction.Invoke)) == LockRoute.Reject, "care invoke not rejected");
		Check(R(Cmd(ActionKind.PawnCare, (int)PawnCareAction.Drop)) == LockRoute.Queue, "drop not queued");
		Check(R(Cmd(ActionKind.PawnPolicy, (int)PawnPolicyAction.Apparel)) == LockRoute.Queue, "apparel policy not queued");
		Check(R(Cmd(ActionKind.PawnCare, (int)PawnCareAction.CancelOperation)) == LockRoute.Queue, "operation cancel not queued");
		Check(R(Cmd(ActionKind.PawnPolicy, (int)PawnPolicyAction.Medical)) == LockRoute.Queue, "medical care not queued");
		Check(R(Cmd(ActionKind.Bill, (int)BillAction.Add)) == LockRoute.Queue, "plain bill not queued");
		Check(R(Cmd(ActionKind.Bill, (int)BillAction.Add, option: "style")) == LockRoute.Queue, "styled bill not queued");
		Check(R(Cmd(ActionKind.Bill, (int)BillAction.Store, 2)) == LockRoute.Queue, "specific stockpile not queued");
		Check(R(Cmd(ActionKind.PolicyEdit, (int)PolicyEditAction.Rename)) == LockRoute.Queue, "policy edit not queued");
		Check(R(Cmd(ActionKind.PolicyEdit, (int)PolicyEditAction.Inspect)) == LockRoute.HostOnly, "policy inspect not host-only");
		LockstepRouting.Route(Cmd(ActionKind.World, (int)WorldAction.Commit), out string reason);
		Check(reason.Length > 0, "rejection without a reason");
	}

	static void TargetListRoundTrip()
	{
		var list = new List<BatchTarget> { new BatchTarget { X = 0, Z = 0 }, new BatchTarget { X = 249, Z = 17 }, new BatchTarget { Thing = 4242 } };
		var copy = TargetList.Decode(TargetList.Encode(list));
		Check(copy.Count == 3 && copy[1].X == 249 && copy[1].Z == 17 && copy[2].IsThing && copy[2].Thing == 4242 && !copy[0].IsThing, "target list did not round-trip");
		var many = new List<BatchTarget>();
		for (int i = 0; i < TargetList.MaxEntries; i++) many.Add(new BatchTarget { X = 9999, Z = 9999 });
		Check(System.Text.Encoding.UTF8.GetByteCount(TargetList.Encode(many)) <= 8192, "maximal list exceeds the wire text limit");
		many.Add(new BatchTarget { X = 1, Z = 1 });
		Throws<InvalidDataException>(() => TargetList.Encode(many), "oversized list encoded");
	}

	static void TargetListRejects()
	{
		foreach (var bad in new[] { "", "1", "1,", ",1", "-1,2", "#0", "#x", "1,2;;3,4", "1 ,2", "20000,1" })
			Throws<InvalidDataException>(() => TargetList.Decode(bad), "malformed list accepted: '" + bad + "'");
	}

	sealed class Obj { public string Id = ""; }

	static void StableKeysAcrossPeers()
	{
		// Two "peers": separate key tables and separate object instances with the same load IDs.
		var host = new ObjectKeys<Obj>(o => o.Id);
		var guest = new ObjectKeys<Obj>(o => o.Id);
		var hostObjects = new[] { new Obj { Id = "Policy_1" }, new Obj { Id = "Policy_2" } };
		var guestObjects = new[] { new Obj { Id = "Policy_1" }, new Obj { Id = "Policy_2" } };
		string key = host.Get(hostObjects[1]);
		Check(key.Length == 32 && key.All(ch => ch >= '0' && ch <= '9' || ch >= 'a' && ch <= 'f'), "key is not 32 lowercase hex");
		Check(ReferenceEquals(guest.Resolve(key, guestObjects), guestObjects[1]), "guest did not resolve the host key");
		Check(guest.Resolve(key, new[] { guestObjects[0] }) == null, "key resolved to a different object");
		Check(host.Get(hostObjects[1]) == key && host.Get(hostObjects[0]) != key, "keys not stable per object");
		var random = new ObjectKeys<Obj>();
		string r = random.Get(hostObjects[0]);
		Check(r.Length == 32 && random.Resolve(r, hostObjects) == hostObjects[0], "random key lost on its own peer");
		Check(new ObjectKeys<Obj>().Resolve(r, hostObjects) == null, "random key resolved on another peer");
	}

	// Neither side sends anything (both game threads "busy"); the writer threads must still exchange
	// empty Ping frames so the 30 s receive timeout never fires during a long save or load.
	static void PeerKeepAlive()
	{
		int old = Peer.KeepAliveMs;
		Peer.KeepAliveMs = 150;
		var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
		listener.Start();
		try {
			int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
			var outgoing = new System.Net.Sockets.TcpClient();
			outgoing.Connect(System.Net.IPAddress.Loopback, port);
			var incoming = listener.AcceptTcpClient();
			using var a = new Peer(outgoing);
			using var b = new Peer(incoming);
			System.Threading.Thread.Sleep(800);
			int pings = 0;
			while (b.Poll(out var f)) { Check(f.Kind == Kind.Ping && f.Payload.Length == 0, "unexpected frame " + f.Kind); pings++; }
			Check(pings >= 2, "expected keepalive pings, got " + pings);
			Check(a.Connected && b.Connected, "connection dropped while idle");
			Check(a.BytesSent > 0 && b.BytesReceived > 0, "byte counters did not move");
		} finally { listener.Stop(); Peer.KeepAliveMs = old; }
	}

	static void SaveSyncHostOnly()
	{
		var c = new Intent { Action = ActionKind.SaveSync, Value = 1200 };
		Check(!AuthorityPolicy.Allows(c, true, true, true), "a guest may send SaveSync with every permission");
		Check(LockstepRouting.Route(c, out _) == LockRoute.Queue, "the host's own SaveSync must go through the shared queue");
	}

	static void CheckpointPacking()
	{
		var sb = new System.Text.StringBuilder("<?xml version=\"1.0\"?><savegame>");
		for (int i = 0; i < 20000; i++) sb.Append("<li><def>Plant_Grass</def><id>Plant_Grass" + i + "</id><pos>(" + (i % 250) + ", 0, " + (i / 250) + ")</pos></li>");
		sb.Append("</savegame>");
		byte[] raw = System.Text.Encoding.UTF8.GetBytes(sb.ToString());
		byte[] packed = GameCheckpointWire.Pack(raw);
		Check(GameCheckpointWire.IsPacked(packed) && !GameCheckpointWire.IsPacked(raw), "packed checkpoints must be recognisable");
		Check(packed.Length * 4 < raw.Length, "a save should shrink at least fourfold, got " + raw.Length + " -> " + packed.Length);
		Check(GameCheckpointWire.Unpack(packed).SequenceEqual(raw), "unpacking must restore the exact bytes");
		Check(ReferenceEquals(GameCheckpointWire.Unpack(raw), raw), "a plain save passes through unchanged");
		var receiver = new GameCheckpointReceiver();
		byte[]? got = null;
		foreach (var frame in GameCheckpointWire.Encode(7, packed)) got = receiver.Accept(frame) ?? got;
		Check(got != null && GameCheckpointWire.Unpack(got).SequenceEqual(raw), "a packed checkpoint must survive the chunked transfer");
	}
	static void CheckpointRevisions()
	{
		var receiver = new GameCheckpointReceiver();
		var first = GameCheckpointWire.Encode(7, new byte[] { 1, 2, 3 });
		var second = GameCheckpointWire.Encode(8, new byte[] { 4, 5, 6 });
		receiver.Accept(first[0]);
		Throws<InvalidDataException>(() => receiver.Accept(second[0]), "accepted an overlapping checkpoint");
		foreach (var frame in first.Skip(1)) receiver.Accept(frame);
		Check(receiver.LastRevision == 7, "completed revision was not recorded");
		Throws<InvalidDataException>(() => receiver.Accept(first[0]), "accepted a replayed checkpoint");
		foreach (var frame in second) receiver.Accept(frame);
		Check(receiver.LastRevision == 8, "successive checkpoint was not recorded");
		receiver.Reset();
		Check(receiver.LastRevision == 0, "old revision leaked into a new connection");
		foreach (var frame in first) receiver.Accept(frame);
	}
}
