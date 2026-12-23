using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;
using Frame = RimCoop.Core.Frame;

namespace RimCoop {
/// <summary>
/// Deterministic lockstep session. The host owns the clock: it issues <see cref="StepBatch"/>es
/// that carry the commands for a tick window, every peer applies them and simulates exactly that
/// many ticks, and the guest acknowledges the new tick. The native <c>TickManager</c> update is
/// disabled while a session controls the clock (see <c>LockstepTickPatch</c>).
/// </summary>
public static partial class Session {
	const int LockDigestInterval = 60;
	const int LockQueueLimit = 1024;
	// Reserve room for the header and for the length prefix of each maximum-sized command.
	const int CommandsPerStep = (LockstepWire.MaxBatchPayload - 48) / (LockstepWire.MaxCommandBytes + sizeof(int));
	// Vanilla runs at most twice the speed multiplier of ticks per frame (30 at 15x); never more than this.
	const int LockMaxTicksPerFrame = 30;
	const int LockWindow = 120;
	/// <summary>Maximum time at the hard limit without progress from the slowest guest.</summary>
	const double LockAckTimeout = 30;
	/// <summary>After this long without the slowest guest's answer everyone sees who the game is waiting for.</summary>
	const double SlowGuestNoticeSeconds = 3;

	static LockstepHost? lockHost;
	static LockstepClient? lockClient;
	static bool lockClientPending;
	static bool lockClientCheckpointVerified;
	static bool lockLoadCompleted;
	static Game? lockClientPreviousGame;
	static double lockClientLoadDeadline;
#if RIMCOOP_QA
	static bool lockDumpDone;
	static bool lockForcedDesync;
	static bool lockDroppedStep;
	static int lockRandTraceLeft;
	static bool lockRandTraceWanted;
#endif
	static bool lockRandReady;
	static RandState lockRand;
	// ReadyAt is the completed tick immediately before the assigned simulation tick.
	// Clock controls and orders issued during a pause use the current boundary.
	static readonly List<(Intent command, int? readyAt)> lockQueue = new List<(Intent, int?)>();
	static readonly Dictionary<Peer, string> lockPeerKeys = new Dictionary<Peer, string>();
	static readonly HashSet<Peer> lockWaiting = new HashSet<Peer>();
	// Host: the checkpoint revision for each guest, retained for the whole clock epoch.
	static readonly Dictionary<Peer, long> lockExpectCheckpoint = new Dictionary<Peer, long>();
	static readonly Dictionary<int, (long sequence, string hash)> lockDigests = new Dictionary<int, (long, string)>();
	static long executingSequence;
	static readonly Dictionary<Peer, int> verifiedTicks = new Dictionary<Peer, int>();
	static int VerifiedTick => verifiedTicks.Count == 0 ? 0 : verifiedTicks.Values.Min();
	static string checkpointDigest = "";
	// Readable breakdown of each recent digest, to name what differs on a mismatch.
	static readonly Dictionary<int, string> lockDigestDetails = new Dictionary<int, string>();
	static string lockLastDetail = "";
	static double lockAccumulator;
	// Speed the guests were last told about; -1 forces an announcement with the next batch.
	static int lockAnnouncedSpeed = -1;

	/// <summary>
	/// Host: any change of the host's game speed (its own buttons, a guest's order, or the game pausing
	/// itself for an urgent letter) is put at the front of the next batch as a Speed command, so every
	/// peer's clock and speed buttons show the same state.
	/// </summary>
	static void AnnounceHostSpeed() {
		int speed = (int)Find.TickManager.CurTimeSpeed;
		if (speed == lockAnnouncedSpeed) return;
		lockAnnouncedSpeed = speed;
		lockQueue.Insert(0, (LockstepLocalIntent(ActionKind.Speed, 0, 0, 0, speed, "", "", 0, "", 0, 0, ""), null));
	}
	static double lockNextResyncAt;
	// A resync that was due while the previous one was still cooling down; it runs as soon as the
	// cooldown ends instead of being dropped (QA run 20261027-194641: a second desync 5 s after a resync
	// was ignored and the peers played different games for 48 s).
	static string lockResyncDeferred = "";
	static string lockResyncInProgress = "";
	/// <summary>Host: a shared step failed and the repairing resync is not scheduled yet.</summary>
	static string lockStepFailure = "";
	static readonly StepFailureBudget lockStepFailures = new StepFailureBudget();
	/// <summary>Guest: a step failed in this clock; it plays nothing more until the host's checkpoint replaces it.</summary>
	static LockstepClient? lockBrokenClient;
	static bool lockGravshipRecoveryPending;
	const double ResyncCooldownSeconds = 15;
	static double lockStallSince;
	static int lockPeerCounter;
	static long lockLocalId;
	static readonly FieldInfo randSeedField = AccessTools.Field(typeof(Rand), "seed");
	static readonly FieldInfo randIterationsField = AccessTools.Field(typeof(Rand), "iterations");
	static readonly FieldInfo patherLastMovedField = AccessTools.Field(typeof(Pawn_PathFollower), "lastMovedTick");
	static readonly FieldInfo pathIndexField = AccessTools.Field(typeof(PawnPath), "curNodeIndex");
	static byte[]? lockPatherPayload;
	static readonly FieldInfo filthGrowField = AccessTools.Field(typeof(Filth), "growTick");
	static readonly FieldInfo filthDisappearField = AccessTools.Field(typeof(Filth), "disappearAfterTicks");
	// Runtime-only tick cursors that the save does not carry; both peers reset them to the same phase.
	static readonly FieldInfo steadyCycleField = AccessTools.Field(typeof(SteadyEnvironmentEffects), "cycleIndex");
	static readonly FieldInfo steamSprayerField = AccessTools.Field(typeof(Building_SteamGeyser), "steamSprayer");
	static readonly FieldInfo sprayTicksUntilField = AccessTools.Field(typeof(IntermittentSteamSprayer), "ticksUntilSpray");
	static readonly FieldInfo sprayTicksLeftField = AccessTools.Field(typeof(IntermittentSteamSprayer), "sprayTicksLeft");
	static readonly PropertyInfo sprayMinTicksProperty = AccessTools.Property(typeof(IntermittentSteamSprayer), "MinTicksBetweenSprays");
	static byte[]? lockFilthPayload;
	// The host also continues from the checkpoint it captured: the captured bytes are the shared
	// starting point for every peer, so state that the save rebuilds (room temperatures, rooms and
	// regions, effecters, geyser phases) is reconstructed identically instead of drifting from the
	// host's live values.
	static byte[]? lockHostCheckpoint;
	// Guests that already received the checkpoint captured for the current host reload (sent right
	// after the capture, so they load it while the host reloads), with the byte counters at that
	// moment for the progress shown in the pause window.
	static readonly Dictionary<Peer, long> lockPreSent = new Dictionary<Peer, long>();
	static long lockPreSentBytes;
	static readonly System.Diagnostics.Stopwatch lockReloadClock = new System.Diagnostics.Stopwatch();

	/// <summary>
	/// Host, right after capturing a checkpoint it is about to reload: compresses it and queues the whole
	/// transfer to the waiting guests at once. The peers' writer threads send it while the host's main
	/// thread reloads, and each guest starts loading as soon as its copy is complete, so the guests' load
	/// overlaps the host's instead of following it. The RandSync that completes a guest's handshake goes
	/// right after the data; the host sends another one when the clock resumes.
	/// </summary>
	static void LockstepPreSendCheckpoint(Peer[] targets, byte[] data) {
		lockPreSent.Clear();
		lockPreSentBytes = 0;
		lockReloadClock.Restart();
		if (lockHost == null) return;
		byte[] packed;
		try { packed = GameCheckpointWire.Pack(data); }
		catch (Exception e) { Log.Warning("[RimCoop] Could not compress the checkpoint; sending it after the host reload: " + e.Message); return; }
		// Large saves use the existing incremental sender after reload. Leave room for
		// transfer headers and gameplay frames already in the writer queue.
		if (packed.Length > Peer.MaxQueuedBytes / 2) return;
		lockPreSentBytes = packed.Length;
		long revision = ++checkpointRevision;
		var frames = GameCheckpointWire.Encode(revision, packed);
		foreach (var guest in targets) {
			if (!guest.Connected || !guests.Contains(guest) || !ledgers.ContainsKey(guest)) continue;
			if (guest.QueueBytes > Peer.MaxQueuedBytes / 4) continue;
			try {
				long start = guest.BytesSent;
				guest.Send(Kind.WorldState, WorldStateWire.Encode(new WorldState { Scope = ledgers[guest].Scope, Busy = false }));
				foreach (var frame in frames) guest.Send(frame.Kind, frame.Payload);
				lockExpectCheckpoint[guest] = revision;
				SendRandSync(guest);
				lockPreSent[guest] = start;
			} catch (Exception e) { Log.Warning("[RimCoop] Early checkpoint send failed: " + e.Message); }
		}
	}

	/// <summary>Pause window: how far the early checkpoint transfer has got (0..1), or -1 when there is none.</summary>
	static float PreSendProgress() {
		if (lockPreSent.Count == 0 || lockPreSentBytes <= 0) return -1f;
		float least = 1f;
		foreach (var entry in lockPreSent) if (entry.Key.Connected) least = Math.Min(least, Mathf.Clamp01((entry.Key.BytesSent - entry.Value) / (float)lockPreSentBytes));
		return least;
	}
	static bool lockHostReloadPending, lockHostLoadStarted, lockLoadedCheckpoint;
	static bool lockAwaitingCheckpointReady;
	// A guest that got the colony but never reports it loaded (hung, or its game is closing while the heartbeat goes on).
	static readonly Dictionary<Peer, double> lockReadyDeadline = new Dictionary<Peer, double>();
	const double CheckpointLoadSeconds = 300;
	static bool lockSuppressWorldBarrier;
	static double lockHostLoadDeadline;
		// Depth of shared-simulation execution (batch commands and ticks). Native input patches must let
	// the game run its own code here instead of treating it as player input.
	static int lockSimDepth;
	internal static bool InSimulation => lockSimDepth > 0;
	/// <summary>Hosting or joined (or joining): the game clock belongs to the session.</summary>
	internal static bool InCoopSession => server != null || client != null;
	static int strayTicks;
	static double strayLogAt;
	/// <summary>A game tick tried to run outside the shared clock and was skipped.</summary>
	internal static void NoteStrayTick() {
		strayTicks++;
		double now = Time.realtimeSinceStartup;
		if (now < strayLogAt) return;
		strayLogAt = now + 60;
		string where = string.Join(" <- ", Environment.StackTrace.Split('\n').Skip(3).Take(6).Select(l => l.Trim()));
		CoopLog.Write("WARN", "Skipped a game tick outside the shared clock (" + strayTicks + " so far, tick " + (Current.Game != null ? Find.TickManager.TicksGame.ToString() : "-") + "): " + where);
	}
	/// <summary>Counts entries into the shared simulation (UI code can tell whether the simulation ran meanwhile).</summary>
	internal static int SimEpoch;

	internal static bool LockstepActive => lockHost != null || lockClient != null;
	// Autosave runs on the host only; a guest must not save its local copy of the shared game.
	internal static bool LockstepIsGuest => lockClient != null || lockClientPending;
#if RIMCOOP_QA
	internal static long QaCheckpointRevision => lockHost == null
		? checkpointReceiver.LastRevision : lockExpectCheckpoint.Values.DefaultIfEmpty(checkpointRevision).Max();
	/// <summary>QA: the guest is back in a running shared game after a reconnect.</summary>
	internal static bool QaGuestReady => lockClient != null && lockClientCheckpointVerified && !lockClientPending && client != null && client.Connected && nativeClientLoaded;
#endif
	internal static bool LockstepControllingClock => LockstepActive || lockClientPending;
	static bool digestFailLogged;

	/// <summary>TickManager.ForcePaused without its "a window forces a pause" part.</summary>
	static bool HostForcePaused() {
		if (LongEventHandler.ForcePause) return true;
		if (Find.TilePicker != null && Find.TilePicker.Active) return true;
		if (ModHooks.HoldsClock?.Invoke() == true) return true;
		if (WorldComponent_GravshipController.CutsceneInProgress) return true;
		var gravship = Find.GravshipController;
		return gravship != null && gravship.LandingAreaConfirmationInProgress;
	}
	// The host alone in a window of HostOnlyWindows.AddSolo plays it natively: nothing of it is intercepted or sent.
	internal static bool LockstepInputActive => lockHost != null ? Current.ProgramState == ProgramState.Playing && (InSimulation || !HostOnlyWindows.SoloHeld) : lockClient != null && nativeClientLoaded;

	// ---- lifecycle -------------------------------------------------------------------

	/// <summary>
	/// Drops all lockstep state. Without this the tick patch keeps the native clock disabled after a
	/// session ends, freezing the current and every later game in the process.
	/// </summary>
	internal static void LockstepReset() {
		GravshipCutscene.Reset();
		lockHost = null;
		lockClient = null;
		lockClientPending = false;
		lockClientCheckpointVerified = false;
		lockLoadCompleted = false;
		lockClientPreviousGame = null;
		lockClientLoadDeadline = 0;
		checkpointReceiver.Reset();
		NativeGameCheckpoint.DeletePending();
		ResetGuestEdit();
		lockRandReady = false;
		lockRand = default;
		lockQueue.Clear();
		commanders.Clear();
		lockPeerKeys.Clear();
		lockWaiting.Clear();
		lockReadyDeadline.Clear();
		lockExpectCheckpoint.Clear();
		lockPreSent.Clear();
		lockReloadClock.Reset();
		lockAwaitingCheckpointReady = false;
		verifiedTicks.Clear(); checkpointDigest = ""; lockDigests.Clear(); lockDigestDetails.Clear(); guestDigestDetails.Clear(); repairWatch.Clear();
		lockAccumulator = 0;
		lockNextResyncAt = 0;
		lockResyncDeferred = "";
		lockResyncInProgress = "";
		lockStepFailure = "";
		lockStepFailures.Clear();
		lockRepairBudget.Clear();
		lockBrokenClient = null;
		lockGravshipRecoveryPending = false;
		lockStallSince = 0;
		lockSimDepth = 0;
		ThingTrace.Reset();
		ClearGuestSteps(); ClearStepTiming();
		strayTicks = 0; strayLogAt = 0;
		lockFilthPayload = null;
		lockPatherPayload = null;
		lockHostCheckpoint = null;
		lockHostReloadPending = false;
		lockHostLoadStarted = false;
		lockLoadedCheckpoint = false;
		lockSuppressWorldBarrier = false;
		lockHostLoadDeadline = 0;
		DesignationBatcher.Clear();
		LocalEditWatcher.Clear();
		GizmoInput.menus.Clear();
		DialogSync.Release();
		Decisions.Release();
		MiniMap.Release();
	}

	/// <summary>
	/// The loaded game is ready to run: the current map is set, or there is no map at all (a gravship in flight
	/// after its old map was abandoned). Waiting for a current map with no maps froze the guest on "loading the
	/// colony" and the host's checkpoint reload until its timeout.
	/// </summary>
	static bool MapsReady() => Find.CurrentMap != null || Find.Maps.Count == 0;

	internal static void LockstepHostStarted(bool worldReplaced = false) {
		if (Current.ProgramState != ProgramState.Playing) return;
		int tick = Find.TickManager.TicksGame;
		if (!worldReplaced && lockHost != null && lockHost.Tick == tick) return;
		bool replaced = lockHost != null;
		lockHost = new LockstepHost(tick) { Phase = guests.Count == 0 ? LockPhase.Running : LockPhase.Paused, Window = LockWindow };
		lockExpectCheckpoint.Clear();
		lockAwaitingCheckpointReady = false;
		commanders.Clear();
		lockAnnouncedSpeed = -1;
		lockClient = null;
		lockClientPending = false;
		lockClientCheckpointVerified = false;
		lockLoadCompleted = false;
		lockHostCheckpoint = null;
		lockHostReloadPending = false;
		lockHostLoadStarted = false;
		lockLoadedCheckpoint = false;
		lockSuppressWorldBarrier = false;
		lockQueue.Clear();
		verifiedTicks.Clear(); checkpointDigest = ""; lockDigests.Clear(); lockDigestDetails.Clear(); guestDigestDetails.Clear(); repairWatch.Clear();
		lockFilthPayload = null;
		lockPatherPayload = null;
		lockAccumulator = 0;
		lockStallSince = 0;
		Log.Message("[RimCoop] Lockstep host at tick " + tick + " with " + guests.Count + " peer(s).");
		// The clock restarted while guests were playing on the old one (the host's tick moved outside the shared
		// clock): the new clock is paused for them, but nobody was waiting to join, so the game stayed paused for
		// good. They get a fresh checkpoint instead, as after a resync.
		if (replaced) {
			int rejoining = 0;
			foreach (var guest in guests.ToArray()) {
				if (!guest.Connected) continue;
				lockWaiting.Add(guest);
				checkpointWaiting.Add(guest);
				rejoining++;
			}
			if (rejoining > 0) {
				HoldReason("HoldResync");
				Log.Warning("[RimCoop] The host's clock restarted at tick " + tick + " while " + rejoining + " guest(s) were playing; they get a fresh checkpoint.");
			}
		}
	}

	internal static void LockstepPeerJoined(Peer peer) {
		if (lockPeerKeys.ContainsKey(peer)) return;
		lockPeerKeys[peer] = "p" + (++lockPeerCounter);
		lockWaiting.Add(peer);
		// During a cutscene, the pending peer gets a checkpoint after the active peers finish.
		if (GravshipCutscene.Running) {
			Log.Message("[RimCoop] Peer " + lockPeerKeys[peer] + " will join after the gravship cutscene.");
			return;
		}
		HoldReason("HoldJoining");
		if (lockHost != null) {
			lockHost.Phase = LockPhase.Paused;
			Log.Message("[RimCoop] Lockstep paused: peer " + lockPeerKeys[peer] + " is joining.");
		}
	}

	static void DropGuestsThatNeverLoad() {
		if (lockReadyDeadline.Count == 0) return;
		double now = Time.realtimeSinceStartup;
		foreach (var entry in lockReadyDeadline.ToArray()) {
			if (!lockWaiting.Contains(entry.Key)) lockReadyDeadline.Remove(entry.Key);
			else if (now > entry.Value) {
				lockReadyDeadline.Remove(entry.Key);
				CoopLog.Write("NET", "Player \"" + NameOf(entry.Key) + "\" did not load the colony in " + (int)(CheckpointLoadSeconds / 60) + " min; disconnected.");
				entry.Key.Dispose();
			}
		}
	}

	internal static IEnumerable<Peer> GravshipParticipants() =>
		guests.Where(peer => peer.Connected && !lockWaiting.Contains(peer));

	internal static void LockstepResumeIfIdle() {
		if (lockHost != null && lockHost.Phase != LockPhase.Faulted && lockWaiting.Count == 0) lockHost.Phase = LockPhase.Running;
	}

	internal static void LockstepPeerLeft(Peer peer) {
		// What this player left behind (open decisions, pawns' windows, a shared trade) passes to the host on every peer.
		if (lockHost != null && ledgers.TryGetValue(peer, out var ledger))
			lockQueue.Add((LockstepLocalIntent(ActionKind.Dialog, 0, 0, 0, (int)DialogSync.Op.Presence, Decisions.PlayerName, "", 0, LockstepMapId(), 0, 0, "gone\n" + ledger.Scope), null));
		if (lockPeerKeys.TryGetValue(peer, out string? key)) {
			lockHost?.Leave(key);
			lockPeerKeys.Remove(peer);
		}
		lockWaiting.Remove(peer);
		lockReadyDeadline.Remove(peer);
		lockExpectCheckpoint.Remove(peer);
		lockPreSent.Remove(peer);
		ForgetPeerDelay(peer);
		peerAckTick.Remove(peer);
		verifiedTicks.Remove(peer);
		repairWatch.Remove(peer);
		if (lockAwaitingCheckpointReady) LockstepResumeCheckpoint();
		else if (!checkpointCaptureQueued && !lockHostReloadPending && checkpointWaiting.All(p => !p.Connected)) {
			// Nobody is left to receive the resync that was due: it is over, or error recovery and checks stay off.
			if (checkpointSenders.Keys.All(p => p == peer || !p.Connected)) lockResyncInProgress = "";
			LockstepResumeIfIdle();
		}
	}

	internal static void LockstepBeforeCheckpointCapture() {
		if (lockHost == null || lockWaiting.Count == 0) return;
		lockHost.Phase = LockPhase.Paused;
		lockAccumulator = 0;
		AlignHostTick("checkpoint");
	}

	// RandomElement/Shuffle over these lists makes AI picks order-dependent; a save/load rebuilds
	// them in save order. Both peers sort by thing ID before the clock resumes.
	static void NormalizeAiLists() {
		foreach (var map in Find.Maps) NormalizeAiLists(map);
	}

	static void NormalizeAiLists(Map map) {
		map.listerBuildings.allBuildingsColonist.Sort((a, b) => a.thingIDNumber.CompareTo(b.thingIDNumber));
		if (AccessTools.Field(typeof(MapPawns), "pawnsSpawned")?.GetValue(map.mapPawns) is List<Pawn> pawns) pawns.Sort((a, b) => a.thingIDNumber.CompareTo(b.thingIDNumber));
	}

	// These tick cursors are runtime-only: RimWorld does not save them, so a checkpoint load
	// restarts them at defaults while the host is mid-cycle. Reset both peers to the same phase,
	// otherwise the two simulations consume Rand at different points from the first tick.
	static void NormalizeTransients() {
		foreach (var map in Find.Maps) NormalizeTransients(map);
		// ListerHaulables walks storage cells with STATIC cursors (shared by every map, never saved): each
		// player's value depended on everything that player's game had ticked before, so after a checkpoint
		// the host and a guest re-checked different stockpile cells and their pawns hauled different things.
		try {
			if (haulGroupCycleField != null) haulGroupCycleField.SetValue(null, 0);
			if (haulCellCyclesField?.GetValue(null) is List<int> cells) cells.Clear();
		} catch (Exception e) { Log.Warning("[RimCoop] Haul cursor reset failed: " + e.Message); }
	}
	static readonly FieldInfo[] idCounterFields = typeof(UniqueIDsManager).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Where(f => f.FieldType == typeof(int)).OrderBy(f => f.Name, StringComparer.Ordinal).ToArray();
	static readonly FieldInfo? haulGroupCycleField = AccessTools.Field(typeof(ListerHaulables), "groupCycleIndex");
	static readonly FieldInfo? haulCellCyclesField = AccessTools.Field(typeof(ListerHaulables), "cellCycleIndices");

	static readonly FieldInfo? fireSpreadField = AccessTools.Field(typeof(Fire), "ticksSinceSpread");

	static void NormalizeTransients(Map map) {
		try {
			if (steadyCycleField != null && map.steadyEnvironmentEffects != null) steadyCycleField.SetValue(map.steadyEnvironmentEffects, 0);
		} catch (Exception e) { Log.Warning("[RimCoop] Steady-effect cursor reset failed: " + e.Message); }
		int geysers = 0, fires = 0;
		// A fire's countdown to its next spread is not saved: RimWorld rolls it again when the fire comes back
		// after a load. Every computer sets it from the fire's ID instead, so fires spread on the same ticks.
		if (fireSpreadField != null) foreach (var thing in map.listerThings.ThingsOfDef(ThingDefOf.Fire)) {
			if (thing is not Fire fire) continue;
			float interval = Math.Max(75f, 150f - (fire.fireSize - 1f) * 40f);
			uint hash = unchecked((uint)Gen.HashCombineInt(fire.thingIDNumber, 0x46495245));
			fireSpreadField.SetValue(fire, (int)(interval * (hash % 1000u) / 1000f));
			fires++;
		}
		foreach (var thing in map.listerThings.AllThings) {
			if (thing is not Building_SteamGeyser geyser) continue;
			if (steamSprayerField?.GetValue(geyser) is not IntermittentSteamSprayer sprayer) continue;
			int min = sprayMinTicksProperty?.GetValue(sprayer) is int value ? value : 0;
			sprayTicksUntilField?.SetValue(sprayer, min);
			sprayTicksLeftField?.SetValue(sprayer, 0);
			geysers++;
		}
		Log.Message("[RimCoop] Normalized transient tick state on map " + map.uniqueID + ": steady cycle 0, geysers " + geysers + ", fires " + fires + ".");
#if RIMCOOP_QA
		// Temperature is derived from rooms, which are rebuilt on load; the host keeps live values.
		// A checksum shows whether both peers start the resumed clock with the same thermal state.
		double tempSum = 0; int samples = 0;
		foreach (var cell in map.AllCells) {
			if ((cell.x + cell.z) % 7 != 0) continue;
			tempSum += GenTemperature.GetTemperatureForCell(cell, map);
			samples++;
		}
		Log.Message("[RimCoop QA TEMPGRID " + (lockHost != null ? "HOST" : "CLIENT") + "] map=" + map.uniqueID
			+ " samples=" + samples + " sum=" + tempSum.ToString("F1", System.Globalization.CultureInfo.InvariantCulture));
#endif
	}

	static void AlignHostTick(string reason) {
		if (lockHost == null || Current.Game == null) return;
		if (lockHost.Tick == Find.TickManager.TicksGame) return;
		Log.Warning("[RimCoop] Lockstep tick realign (" + reason + "): clock " + lockHost.Tick + " -> game " + Find.TickManager.TicksGame);
		lockHost.Realign(Find.TickManager.TicksGame);
		foreach (var guest in guests.ToArray()) { if (guest.Connected) { lockWaiting.Add(guest); lockHost.Join(lockPeerKeys.TryGetValue(guest, out var id) ? id : guest.GetHashCode().ToString(), lockHost.Tick); } }
	}

	internal static void LockstepCheckpointSent(Peer peer) {
		if (lockHost == null) return;
		lockReadyDeadline[peer] = Time.realtimeSinceStartup + CheckpointLoadSeconds;
		// After a host reload both peers loaded the same bytes, so filth and curPath were rebuilt by
		// the save identically; overwriting them with the host's live values would reintroduce drift.
		if (!lockLoadedCheckpoint) {
			try {
				var map = Find.CurrentMap;
				if (map != null) {
					peer.Send(Kind.FilthSync, FilthWire.Encode(map.uniqueID.ToString(), CaptureFilth(map)));
					peer.Send(Kind.PatherSync, PatherWire.Encode(map.uniqueID.ToString(), CapturePathers(map)));
				}
			} catch (Exception e) { Log.Warning("[RimCoop] Join state sync failed: " + e.Message); }
		}
		SendRandSync(peer);
	}

	// ---- host checkpoint reload ------------------------------------------------------

	// The host pauses, saves, and then continues from that same save. Derived state rebuilt by the
	// loader (room temperatures, rooms/regions, effecter and geyser phases) is therefore identical
	// on the host and on joining guests instead of the host keeping values that were never saved.
	internal static void LockstepPollHostReload() {
		if (!lockHostReloadPending) return;
		if (!lockHostLoadStarted) {
			if (Current.ProgramState != ProgramState.Playing || Current.Game == null || lockHostCheckpoint == null) return;
			if (LongEventHandler.AnyEventNowOrWaiting || Scribe.mode != LoadSaveMode.Inactive) return;
			lockHostLoadStarted = true;
			lockHostLoadDeadline = Time.realtimeSinceStartup + 120;
			try { NativeGameCheckpoint.LoadForHost(lockHostCheckpoint); }
			catch (Exception e) { LockstepFailHostReload(e); }
			return;
		}
		if (LongEventHandler.AnyEventNowOrWaiting || Scribe.mode != LoadSaveMode.Inactive) return;
		if (NativeGameCheckpoint.LoadError is Exception loadError) {
			LockstepFailHostReload(loadError);
			return;
		}
		if (Current.ProgramState == ProgramState.Playing && Current.Game != null
			&& !ReferenceEquals(Current.Game, hostedGame) && MapsReady()) {
			LockstepOnHostReloaded();
			return;
		}
		if (Time.realtimeSinceStartup > lockHostLoadDeadline)
			LockstepFailHostReload(new TimeoutException("Checkpoint load did not replace the game with a playable world"));
	}

	static void LockstepFailHostReload(Exception e) {
		// The guests may already have loaded the checkpoint. The old host world cannot share their clock.
		Log.Error("[RimCoop] Host could not reload the shared checkpoint; ending the session: " + e);
		NativeGameCheckpoint.DeletePending();
		Stop();
		Status = "Hosting stopped: could not reload the shared checkpoint";
	}

	static void LockstepOnHostReloaded() {
		DevTools.RestoreLocal();
		lockHostReloadPending = false;
		lockHostLoadStarted = false;
		lockLoadedCheckpoint = true;
		NativeGameCheckpoint.DeletePending();
		hostedGame = Current.Game;
		// The capture is itself a long event, so Update may have armed the world barrier. The new
		// game is already the barrier's result; do not let ResumeWorld reset the clock we just set.
		worldBusy = false;
		lockSuppressWorldBarrier = true;
		nextMap = nextSnapshot = nextBuildMenu = 0;
		int tick = Find.TickManager.TicksGame;
		lockHost = new LockstepHost(tick) { Phase = LockPhase.Paused, Window = LockWindow };
		lockAwaitingCheckpointReady = true;
		checkpointWaiting.Clear();
		checkpointAfterBarrier.Clear();
		ClearStepTiming();
		lockAnnouncedSpeed = -1;
		lockAccumulator = 0;
		lockStallSince = 0;
		lockWaiting.Clear();
		verifiedTicks.Clear(); checkpointDigest = ""; lockDigests.Clear(); lockDigestDetails.Clear(); guestDigestDetails.Clear(); repairWatch.Clear();
#if RIMCOOP_QA
		lockDumpDone = false;
#endif
		NormalizeAiLists();
		NormalizeTransients();
		checkpointDigest = CaptureCheckpointDigest(tick);
		var data = lockHostCheckpoint;
		lockHostCheckpoint = null;
		checkpointSenders.Clear();
		int waiting = 0;
		long reloadMs = lockReloadClock.ElapsedMilliseconds;
		if (data != null) {
			long revision = ++checkpointRevision;
			// The same compression as the early send: a save is XML and shrinks about tenfold.
			if (guests.Any(g => g.Connected && !lockPreSent.ContainsKey(g))) {
				try { data = GameCheckpointWire.Pack(data); }
				catch (Exception e) { Log.Warning("[RimCoop] Could not compress the checkpoint, sending it as it is: " + e.Message); }
			}
			foreach (var guest in guests.ToArray()) {
				if (!guest.Connected) continue;
				// No Join() here: the guest's StepReady for this tick is the acknowledgement, and
				// Ack() rejects a tick that is not greater than an already registered one. A guest
				// that already got the checkpoint during the reload may have answered already; its
				// StepReady waits in the connection until now.
				lockWaiting.Add(guest);
				if (!lockPreSent.ContainsKey(guest)) { checkpointSenders[guest] = new CheckpointSender { Data = data, Revision = revision }; lockExpectCheckpoint[guest] = revision; }
				try { guest.Send(Kind.WorldState, WorldStateWire.Encode(new WorldState { Scope = ledgers[guest].Scope, Busy = false })); } catch (Exception e) { Log.Warning("[RimCoop] World state resume send failed: " + e.Message); }
				waiting++;
			}
		}
		Log.Message("[RimCoop] Host restarted from the shared checkpoint at tick " + tick + " in " + reloadMs + " ms; waiting for " + waiting + " client(s)"
			+ (lockPreSent.Count > 0 ? " (" + lockPreSent.Count + " got it during the reload, " + (int)(PreSendProgress() * 100f) + "% sent)." : "."));
		Status = "Hosting — world restored";
		SyncWarning = "";
		LockstepResumeCheckpoint();
	}

	static void LockstepResumeCheckpoint() {
		if (!lockAwaitingCheckpointReady || lockHost == null || lockHost.Phase == LockPhase.Faulted || lockWaiting.Count > 0) return;
		if (Find.TickManager.TicksGame != lockHost.Tick) {
			LockstepFailHostReload(new InvalidOperationException("The host clock moved before the checkpoint was acknowledged"));
			return;
		}
		ThingTrace.Reset();
		guestDigestDetails.Clear();
		foreach (var guest in guests.ToArray()) {
			if (!guest.Connected || !lockExpectCheckpoint.TryGetValue(guest, out long revision)) continue;
			SendRandSync(guest);
			guest.Send(Kind.CheckpointAccepted, LockstepWire.Ready(lockHost.Tick, revision));
		}
		lockHost.Phase = LockPhase.Running;
		lockAwaitingCheckpointReady = false;
		LocalEditWatcher.Record();
		if (lockResyncInProgress.Length > 0) {
			int readyPeers = guests.Count(p => p.Connected);
			if (readyPeers > 0) CoopLog.ResyncCompleted(lockHost.Tick, readyPeers, lockResyncInProgress);
			lockResyncInProgress = "";
		}
#if RIMCOOP_QA
		lockRandTraceLeft = 5;
#endif
		Log.Message("[RimCoop] Lockstep resumed at tick " + lockHost.Tick + (lockReloadClock.IsRunning ? ", " + lockReloadClock.ElapsedMilliseconds + " ms after the checkpoint" : "") + ".");
		lockReloadClock.Reset();
		lockPreSent.Clear();
	}

	// The host may consume Rand while paused (UI and diagnostics), so the counter is re-sent right
	// before the clock resumes and the client adopts the fresh value before its first batch.
	static void SendRandSync(Peer peer) {
		if (lockHost == null) return;
		var state = new RandState { Seed = CurrentRandSeed(), Iterations = CurrentRandIterations(), Tick = lockHost.Tick, GodScopes = DevTools.GodScopesText };
		try { peer.Send(Kind.RandSync, LockstepWire.EncodeRand(state)); }
		catch (Exception e) { Log.Warning("[RimCoop] Rand sync failed: " + e.Message); }
	}

	static List<PatherEntry> CapturePathers(Map map) {
		var entries = new List<PatherEntry>();
		foreach (var pawn in map.mapPawns.AllPawnsSpawned) {
			var path = pawn.pather;
			if (path == null || !path.Moving || path.curPath == null) continue;
			int left = Math.Min(path.curPath.NodesLeftCount, PatherWire.MaxNodes);
			if (left < 1) continue;
			var nodes = new List<PathCell>(left);
			for (int i = 0; i < left; i++) {
				var cell = path.curPath.NodesReversed[i];
				nodes.Add(new PathCell { X = cell.x, Z = cell.z });
			}
			entries.Add(new PatherEntry {
				Pawn = pawn.thingIDNumber, NextX = path.nextCell.x, NextZ = path.nextCell.z,
				CostLeft = path.nextCellCostLeft, CostTotal = path.nextCellCostTotal,
				LastMovedTick = patherLastMovedField?.GetValue(path) is int moved ? moved : 0, Nodes = nodes
			});
		}
		return entries;
	}

	static void ApplyPatherSync(byte[] payload) {
		PatherWire.Decode(payload, out string mapId, out List<PatherEntry> entries);
		var map = Find.Maps.FirstOrDefault(m => m.uniqueID.ToString() == mapId);
		if (map == null) { Log.Warning("[RimCoop] Pather sync map missing: " + mapId); return; }
		int restored = 0;
		foreach (var e in entries) {
			var pawn = map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == e.Pawn);
			var pather = pawn?.pather;
			if (pather == null) continue;
			var built = new PawnPath();
			foreach (var cell in e.Nodes) built.AddNode(new IntVec3(cell.X, 0, cell.Z));
			pathIndexField?.SetValue(built, e.Nodes.Count - 1);
			pather.curPath = built;
			pather.nextCell = new IntVec3(e.NextX, 0, e.NextZ);
			pather.nextCellCostLeft = e.CostLeft;
			pather.nextCellCostTotal = e.CostTotal;
			patherLastMovedField?.SetValue(pather, e.LastMovedTick);
			restored++;
		}
		Log.Message("[RimCoop] Restored " + restored + " of " + entries.Count + " pawn paths on map " + mapId);
	}

	static List<FilthEntry> CaptureFilth(Map map) {
		var entries = new List<FilthEntry>();
		foreach (var filth in map.listerThings.AllThings.OfType<Filth>()) {
			if (filth.Destroyed) continue;
			entries.Add(new FilthEntry {
				Def = filth.def.defName, X = filth.Position.x, Z = filth.Position.z, Thickness = filth.thickness,
				GrowTick = filthGrowField?.GetValue(filth) is int grow ? grow : 0,
				DisappearAfterTicks = filthDisappearField?.GetValue(filth) is int disappear ? disappear : 0
			});
		}
		return entries;
	}

	static void ApplyFilthSync(byte[] payload) {
		FilthWire.Decode(payload, out string mapId, out List<FilthEntry> entries);
		var map = Find.Maps.FirstOrDefault(m => m.uniqueID.ToString() == mapId);
		if (map == null) { Log.Warning("[RimCoop] Filth sync map missing: " + mapId); return; }
		foreach (var existing in map.listerThings.AllThings.OfType<Filth>().ToArray()) existing.Destroy(DestroyMode.Vanish);
		int spawned = 0;
		foreach (var e in entries) {
			var def = DefDatabase<ThingDef>.GetNamedSilentFail(e.Def);
			if (def == null || ThingMaker.MakeThing(def) is not Filth filth) continue;
			filth.thickness = Math.Max(1, Math.Min(5, e.Thickness));
			GenSpawn.Spawn(filth, new IntVec3(e.X, 0, e.Z), map, WipeMode.Vanish);
			if (!filth.Spawned) continue;
			filthGrowField?.SetValue(filth, e.GrowTick);
			filthDisappearField?.SetValue(filth, e.DisappearAfterTicks);
			spawned++;
		}
		Log.Message("[RimCoop] Reconciled filth layer: " + spawned + " of " + entries.Count + " objects on map " + mapId);
	}

	/// <summary>Called from the checkpoint loader after the shared save has been loaded.</summary>
	/// <summary>RimWorld loads the Play scene asynchronously; finish the handshake once the map exists.</summary>
	internal static void LockstepPollClientLoad() {
		if (!lockClientPending || client == null) return;
		if (LongEventHandler.AnyEventNowOrWaiting || Scribe.mode != LoadSaveMode.Inactive) return;
		if (NativeGameCheckpoint.LoadError is Exception loadError)
			throw new InvalidOperationException("Could not load the shared checkpoint", loadError);
		if (!lockLoadCompleted && Current.ProgramState == ProgramState.Playing
			&& Current.Game != null && !ReferenceEquals(Current.Game, lockClientPreviousGame) && MapsReady()) {
			LockstepOnClientLoaded();
			return;
		}
		if (Time.realtimeSinceStartup > lockClientLoadDeadline)
			throw new TimeoutException("Timed out waiting for the shared checkpoint to load or for its RNG state");
	}

	internal static void LockstepOnClientLoaded() {
		if (client == null) return;
		lockLoadCompleted = true;
		nativeClientLoaded = true;
		NativeGameCheckpoint.DeletePending();
		if (!lockRandReady) { lockClientPending = true; return; }
		lockClientPending = false;
		// The host cannot advance until this client acknowledges this checkpoint.
		int startTick = Find.TickManager.TicksGame;
		if (lockRand.Tick != startTick)
			throw new System.IO.InvalidDataException("Checkpoint tick " + startTick + " differs from RandSync tick " + lockRand.Tick);
		lockClientPreviousGame = null;
		lockClientLoadDeadline = 0;
		lockClient = new LockstepClient(startTick);
		lockClientCheckpointVerified = false;
		ClearGuestSteps();
		lockHost = null;
		lockQueue.Clear();
		lockAccumulator = 0;
		// Filth spawning draws from Rand (disappearsInDays), so reconcile it BEFORE installing the
		// host's RNG state; otherwise the client's stream starts thousands of draws ahead.
		if (lockPatherPayload != null) { try { ApplyPatherSync(lockPatherPayload); } catch (Exception e) { Log.Error("[RimCoop] Pather reconcile failed: " + e); } lockPatherPayload = null; }
		if (lockFilthPayload != null) { try { ApplyFilthSync(lockFilthPayload); } catch (Exception e) { Log.Error("[RimCoop] Filth reconcile failed: " + e); } lockFilthPayload = null; }
		ApplyRand(lockRand);
		DevTools.LoadGodScopes(lockRand.GodScopes);
		NormalizeAiLists();
		NormalizeTransients();
		ThingTrace.Reset();
#if RIMCOOP_QA
		lockRandTraceLeft = 5;
#endif
		LocalEditWatcher.Record();
		SendReady();
		SyncWarning = "";
		Log.Message("[RimCoop] Lockstep client supplied checkpoint proof at tick " + lockClient.Tick + ".");
	}

	static string CaptureCheckpointDigest(int tick) {
		lockSimDepth++; RoomStatsUiIsolation.Recount();
		try {
			DevTools.BeginSimulation();
			return LockstepDigest(tick, postTick: false);
		} finally { lockSimDepth--; DevTools.RestoreLocal(); }
	}

	static void SendReady() {
		if (client == null || lockClient == null) return;
		string digest = CaptureCheckpointDigest(lockClient.Tick);
#if RIMCOOP_QA
		if (GenCommandLine.CommandLineArgPassed("rimcoopforcecheckpointmismatch"))
			digest = (digest[0] == 'A' ? 'B' : 'A') + digest.Substring(1);
#endif
		client.Send(Kind.StepReady, LockstepWire.CheckpointReady(lockClient.Tick, checkpointReceiver.LastRevision, digest));
	}

	internal static void SendGravshipReceipt(int tick, bool failed) {
		if (client == null || !client.Connected) return;
		try { client.Send(Kind.GravshipReceipt, Wire.Payload(w => { w.Write(tick); w.Write(failed); })); }
		catch (Exception e) { Log.Warning("[RimCoop] Could not acknowledge the gravship transition: " + e.Message); }
	}

	// ---- host ------------------------------------------------------------------------

	internal static void LockstepPumpHost() {
		var host = lockHost;
		if (host == null || host.Phase == LockPhase.Faulted || Current.ProgramState != ProgramState.Playing || worldBusy) return;
		DropGuestsThatNeverLoad();
		if (GravshipCutscene.AdvanceHost(out bool recoverGuests)) {
			lockGravshipRecoveryPending = recoverGuests;
			if (!recoverGuests && lockWaiting.Count > 0) {
				HoldReason("HoldJoining");
				host.Phase = LockPhase.Paused;
			}
		}
		if (lockGravshipRecoveryPending) {
			if (!HostOnlyWindows.AnyOpen && !lockHostReloadPending && !checkpointCaptureQueued) {
				lockGravshipRecoveryPending = false;
				LockstepScheduleResync("guest gravship transition failed or timed out", urgent: true);
			}
			return;
		}
		if (lockStepFailure.Length > 0) {
			// A resync cannot start during a gravship cutscene: the failure is kept until then,
			// so the reload is not lost with the clock left on hold.
			if (!HostOnlyWindows.AnyOpen && !GravshipCutscene.Running && !lockHostReloadPending && !checkpointCaptureQueued) RepairFailedStep();
			return;
		}
		if (host.Phase != LockPhase.Running || HostOnlyWindows.SoloHeld) { lockAccumulator = 0; lockStallSince = 0; return; }
		if (!GravshipCutscene.Running && lockResyncDeferred.Length > 0 && Time.realtimeSinceStartup >= lockNextResyncAt) {
			LockstepScheduleResync(lockResyncDeferred + ", deferred by the resync cooldown");
			if (host.Phase != LockPhase.Running) return;
		}
		// The rate is the game's own multiplier (1/3/6, 12 when nothing happens, forced 1 during combat
		// slowdown). A window open on the host's screen no longer stops the game for everyone (in
		// co-op one player's window must not pause the others silently); loading, the tile picker and
		// gravship cutscenes still do. With the host's "pause for decisions" setting, decisions waiting
		// for an answer hold the clock (NativeDecisions.cs).
		AnnounceHostSpeed();
		// Up to 60x: speed mods (Smart Speed) raise the multipliers; the frame budget below still slows a heavy colony down.
		float rate = Math.Min(60f, Find.TickManager.TickRateMultiplier);
		if (rate <= 0f || Find.TickManager.CurTimeSpeed == TimeSpeed.Paused || HostForcePaused() || Decisions.HoldsClock || GravshipCutscene.HoldsClock) {
			lockAccumulator = 0;
			lockStallSince = 0;
			// Orders given while paused run at once on every peer in a zero-tick batch.
			if (lockQueue.Count > 0 && host.CanIssueCommandsOnly) {
				// During a gravship cutscene only orders that never touch the world go out; the rest wait.
				var pausedCommands = TakeLockCommands(host.Tick, paused: true);
				if (pausedCommands.Count == 0) return;
				ExecuteHostStep(host, pausedCommands, 0);
			}
			return;
		}
		double tps = EffectiveHostTps(host, rate * 60);
		lockAccumulator = Math.Min(LockMaxTicksPerFrame,
			lockAccumulator + Math.Min(0.25, Time.unscaledDeltaTime) * tps);
		int cap = Math.Min(LockMaxTicksPerFrame, (int)Math.Ceiling(rate * 2f));
		if (lockAccumulator >= 1 && host.CanIssue) {
			DevTools.HostUpdate();
			var clock = System.Diagnostics.Stopwatch.StartNew();
			for (int step = 0; step < cap && lockAccumulator >= 1 && host.CanIssue; step++) {
				if (step > 0 && clock.Elapsed.TotalMilliseconds >= FrameTickBudgetMs) break;
				var commands = TakeLockCommands(host.Tick, paused: false);
				if (host.Phase == LockPhase.Faulted) break;
				// Clock-control and transition commands take effect at the completed-tick boundary.
				bool control = commands.Count > 0 && (commands.Any(c => c.Action == ActionKind.Speed || GravshipCutscene.StartsTransition(c))
					|| lockQueue.Any(c => c.readyAt.GetValueOrDefault(host.Tick) <= host.Tick));
				if (!ExecuteHostStep(host, commands, control ? 0 : 1)) break;
				if (control || lockHost != host || worldBusy || Decisions.HoldsClock || GravshipCutscene.HoldsClock || HostOnlyWindows.SoloHeld || ModHooks.HoldsClock?.Invoke() == true) break;
				lockAccumulator--;
			}
			LocalEditWatcher.Record();
		}
		if (!host.CanIssue) lockAccumulator = Math.Min(lockAccumulator, 1);
		// Backpressure with no progress means a peer stopped acknowledging; do not stall forever.
		if (host.CanIssue) { if (lockStallSince > 0) SlowGuestCleared(); lockStallSince = 0; DiagAckLagCleared(); }
		else if (lockStallSince <= 0) { lockStallSince = Time.realtimeSinceStartup; }
		else {
			double stalled = Time.realtimeSinceStartup - lockStallSince;
			if (stalled > SlowGuestNoticeSeconds) SlowGuestWaiting(stalled);
			if (stalled > 8 && stalled <= LockAckTimeout) DiagAckLag(stalled);
			else if (stalled > LockAckTimeout) {
				foreach (var peer in guests.ToArray())
					if (peer.Connected && peer.MsSinceLastFrame >= LockAckTimeout * 1000 && peerAckTick.TryGetValue(peer, out int ack) && ack == host.SlowestAck)
						peer.Dispose();
				lockStallSince = 0;
			}
		}
	}


	/// <summary>
	/// A step of the shared simulation that the game runs from a frame, not a tick (the gravship cutscene): the
	/// clock is held, the step runs inside the simulation context with a seed equal on every computer.
	/// </summary>
	internal static void EnterOutsideTick(int seed) {
		lockSimDepth++; SimEpoch++; RoomStatsUiIsolation.Recount();
		Rand.PushState(seed);
		ModHooks.SimulationBatch?.Invoke();
	}

	internal static void ExitOutsideTick() {
		Rand.PopState();
		lockSimDepth--;
		LocalEditWatcher.Record();
	}

	static void QueueLockCommand(Intent command) {
		var host = lockHost!;
		if (Find.TickManager.CurTimeSpeed == TimeSpeed.Paused || HostForcePaused() ||
			Decisions.HoldsClock || GravshipCutscene.HoldsClock ||
			command.Action == ActionKind.Speed || GravshipCutscene.StartsTransition(command)) {
			lockQueue.Add((command, null));
			return;
		}
		int readyAt = Math.Max(host.SealedTick, host.Tick + CurrentCommandLead() - 1);
		int pendingAtBoundary = 0;
		for (int i = lockQueue.Count - 1; i >= 0; i--) {
			if (!(lockQueue[i].readyAt is int assigned)) continue;
			if (assigned < readyAt) break;
			readyAt = assigned;
			pendingAtBoundary++;
		}
		// Leave room for control commands sharing the boundary.
		if (pendingAtBoundary >= CommandsPerStep - 1) readyAt++;
		lockQueue.Add((command, readyAt));
	}

	static IReadOnlyList<Intent> TakeLockCommands(int tick, bool paused) {
		List<Intent>? taken = null;
		for (int i = 0; i < lockQueue.Count;) {
			var entry = lockQueue[i];
			// While the clock is held nothing waits for its tick: orders given just before the pause run now, in the
			// order they were given, never after those given during the pause.
			if (entry.readyAt is int assigned && !paused && assigned > tick ||
				GravshipCutscene.HoldsClock && !GravshipCutscene.AllowedWhileHeld(entry.command)) { i++; continue; }
			if (entry.readyAt is int scheduled && scheduled < tick) {
				FaultHost("Command " + entry.command.Id + " missed its assigned boundary " + scheduled);
				break;
			}
			if (taken == null) taken = new List<Intent>();
			taken.Add(entry.command);
			lockQueue.RemoveAt(i);
			if (taken.Count >= CommandsPerStep || GravshipCutscene.StartsTransition(entry.command)) break;
		}
		return taken == null ? Array.Empty<Intent>() : taken;
	}

	static bool ExecuteHostStep(LockstepHost host, IReadOnlyList<Intent> commands, int ticks) {
		var batch = host.Seal(commands, ticks);
		if (batch == null) return false;
		try {
			if (Find.TickManager.TicksGame != batch.FromTick)
				throw new InvalidOperationException("The game clock moved outside the shared scheduler");
			batch.RandSeed = CurrentRandSeed();
			batch.RandIterations = CurrentRandIterations();
			batch.CheckpointRevision = checkpointRevision;
			// Validate the full wire payload before touching the world.
			var payload = LockstepWire.Encode(batch);
			if (ticks > 0) PublishStep(batch, payload);
			ApplyLockBatch(batch);
			host.Complete(batch, Find.TickManager.TicksGame);
			if (ticks == 0) PublishStep(batch, payload);
			if (ticks > 0) NoteStepIssued(host.Tick);
			return true;
		} catch (Exception e) {
			RecoverFromStepError("Step " + batch.BatchId + " at tick " + batch.FromTick + " failed: " + e);
			return false;
		}
	}

	/// <summary>
	/// The game threw inside the shared step, on this host or on a guest. The host's game is the one that goes on:
	/// the clock holds, and everyone reloads it.
	/// </summary>
	static void RecoverFromStepError(string reason) {
		if (lockHost == null || lockHost.Phase == LockPhase.Faulted || lockStepFailure.Length > 0 || lockResyncInProgress.Length > 0) return;
		if (!lockStepFailures.Take(Time.realtimeSinceStartup)) {
			FaultHost(reason + "\nThe error came back after " + StepFailureBudget.Max + " resyncs.");
			return;
		}
		Log.Warning("[RimCoop] " + reason);
		CoopLog.Write("DESYNC", reason + "\n" + ClockDiagnostic());
		int end = reason.IndexOf('\n');
		lockStepFailure = end < 0 ? reason : reason.Substring(0, end);
		HoldReason("HoldResync");
		lockHost.Phase = LockPhase.Paused;
		lockAccumulator = 0;
		lockStallSince = 0;
		// The failed step may have moved the clock past the tick a waiting order was assigned to.
		for (int i = 0; i < lockQueue.Count; i++) lockQueue[i] = (lockQueue[i].command, null);
	}

	static void RepairFailedStep() {
		string reason = lockStepFailure;
		lockStepFailure = "";
		if (guests.Any(guest => guest.Connected)) LockstepScheduleResync(reason, urgent: true);
		else lockHost = new LockstepHost(Find.TickManager.TicksGame) { Phase = LockPhase.Running, Window = LockWindow };
	}

	static void PublishStep(StepBatch batch, byte[] payload) {
		foreach (var peer in guests) {
			if (!peer.Connected || !lockExpectCheckpoint.TryGetValue(peer, out long revision) || lockWaiting.Contains(peer)) continue;
			if (revision == checkpointRevision) peer.Send(Kind.Step, payload);
			else {
				// Pre-sent checkpoints can have different connection-local revisions.
				batch.CheckpointRevision = revision;
				peer.Send(Kind.Step, LockstepWire.Encode(batch));
			}
		}
		batch.CheckpointRevision = checkpointRevision;
	}

	static void FaultHost(string reason) {
		if (lockHost == null || lockHost.Phase == LockPhase.Faulted) return;
		Log.Warning("[RimCoop] Lockstep fault at tick " + lockHost.Tick + ": " + reason);
		lockHost.Phase = LockPhase.Faulted;
		SyncWarning = reason;
		CoopLog.Write("DESYNC", reason + "\n" + ClockDiagnostic());
		var payload = LockstepWire.Lock(LockPhase.Faulted, reason.Length > 512 ? reason.Substring(0, 512) : reason);
		foreach (var peer in guests) if (peer.Connected) peer.Send(Kind.LockState, payload);
	}

	// ---- shared simulation -----------------------------------------------------------

	static void ApplyLockBatch(StepBatch batch) {
		ThingTrace.BeginBatch(batch.BatchId, lockHost != null ? checkpointRevision : checkpointReceiver.LastRevision);
		lockSimDepth++; SimEpoch++; RoomStatsUiIsolation.Recount();
		try { executingSequence = batch.NextSequence - 1; ModHooks.SimulationBatch?.Invoke(); DevTools.BeginSimulation(); ApplyLockBatchInner(batch); }
		finally { lockSimDepth--; DevTools.RestoreLocal(); }
	}

	static void ApplyLockBatchInner(StepBatch batch) {
		UiCacheGuard.ForgetUiAnswers(batch.Commands.Count);
#if RIMCOOP_QA
		if (batch.Commands.Count > 0) RandCallTrace.BeginIfIdle();
#endif
		SimMap.Run(() => {
			foreach (var command in batch.Commands) ApplyLockCommand(command);
			for (int i = 0; i < batch.Ticks; i++) RunSharedTick();
		});
#if RIMCOOP_QA
		if (batch.Ticks > 0 && GenCommandLine.CommandLineArgPassed("rimcooppawntrace")) LogPawnTrace();
#endif
	}

	/// <summary>Shared simulation budget per rendered frame in milliseconds.</summary>
	static double FrameTickBudgetMs => Math.Max(6, Math.Min(16, RimCoopSettings.Current.frameTickBudgetMs));

	// TickManager.TicksThisFrame normally comes from TickManagerUpdate, which the lockstep replaces. The map's
	// post-tick visuals (a pawn turning to face where it walks, its animation) run only for the ticks of the
	// frame: left at 0, pawns never turned and walked backwards. It counts the shared ticks of this frame.
	static readonly AccessTools.FieldRef<TickManager, int> ticksThisFrame = AccessTools.FieldRefAccess<TickManager, int>("ticksThisFrame");

	/// <summary>Start of every frame (Session.Update): no shared ticks yet this frame.</summary>
	internal static void LockstepFrameStart() {
		// Current.Game is null while a save loads (Find.TickManager would throw).
		if (!LockstepControllingClock || Current.Game == null) return;
		try { ticksThisFrame(Find.TickManager) = 0; } catch { }
	}

#if RIMCOOP_QA
	/// <summary>How many of the next shared ticks throw, set on every peer by the s-step-recovery scenario.</summary>
	internal static int QaTickFaults;
#endif

	/// <summary>One shared simulation tick, identical on host and guests, followed by the digest check.</summary>
	static void RunSharedTick() {
#if RIMCOOP_QA
		if (QaTickFaults > 0) { QaTickFaults--; throw new InvalidOperationException("QA tick fault"); }
#endif
		long start = System.Diagnostics.Stopwatch.GetTimestamp();
		try { ticksThisFrame(Find.TickManager)++; } catch { }
#if RIMCOOP_QA
		bool callTrace = RandCallTraceWanted();
		if (callTrace) RandCallTrace.Begin();
		else RandCallTrace.BeginIfIdle();
		if (GenCommandLine.CommandLineArgPassed("rimcooprandtrace")) {
			uint before = CurrentRandIterations();
			Find.TickManager.DoSingleTick();
			uint after = CurrentRandIterations();
			Log.Message("[RimCoop QA RAND " + (lockHost != null ? "HOST" : "CLIENT") + "] tick=" + Find.TickManager.TicksGame + " draws=" + (int)(after - before));
		} else {
			Find.TickManager.DoSingleTick();
		}
		if (callTrace) { RandCallTrace.End(lockHost != null ? "HOST" : "CLIENT", Find.TickManager.TicksGame); lockRandTraceLeft--; }
		else RandCallTrace.EndQuiet(lockHost != null ? "HOST" : "CLIENT", Find.TickManager.TicksGame);
#else
		Find.TickManager.DoSingleTick();
#endif
		// Digest after every simulated tick: a batch may span a digest tick. A zero-tick batch never
		// reaches this point, so a tick's digest is never taken twice with different state.
		LockstepDigestTick();
		ObserveTickCost(start);
	}

#if RIMCOOP_QA
	// -rimcooprandcalls records the Rand consumers for the first ticks after the clock resumes.
	static bool RandCallTraceWanted() {
		if (!lockRandTraceWanted) lockRandTraceWanted = GenCommandLine.CommandLineArgPassed("rimcooprandcalls");
		return lockRandTraceWanted && lockRandTraceLeft > 0;
	}
#endif

	/// <summary>Executes a command identically on every peer. UI-only actions never reach this path.</summary>
#if RIMCOOP_QA
	static void LogPawnTrace() {
		var map = Find.CurrentMap;
		if (map == null) return;
		var sb = new System.Text.StringBuilder();
		foreach (var p in map.mapPawns.AllPawnsSpawned.OrderBy(p => p.thingIDNumber)) {
			if (sb.Length > 0) sb.Append(';');
			var path = p.pather;
			sb.Append(p.thingIDNumber).Append(':').Append(p.Position.x).Append(',').Append(p.Position.z)
				.Append(',').Append(p.CurJob?.def.defName ?? "-")
				.Append(',').Append((int)Math.Round(p.health.summaryHealth.SummaryHealthPercent * 1000f))
				.Append(',').Append(p.Dead ? 1 : 0).Append(p.Drafted ? 1 : 0).Append(p.Downed ? 1 : 0)
				.Append("|mv=").Append(path != null && path.Moving ? 1 : 0)
				.Append("|dst=").Append(path != null && path.Destination.Cell.IsValid ? path.Destination.Cell.x + "," + path.Destination.Cell.z : "-")
				.Append("|tgt=").Append(p.CurJob != null && p.CurJob.targetA.Cell.IsValid ? p.CurJob.targetA.Cell.x + "," + p.CurJob.targetA.Cell.z : "-")
				.Append("|q=").Append(p.jobs?.jobQueue?.Count ?? 0)
				.Append("|nl=").Append(path != null ? path.nextCellCostLeft.ToString("F2") : "-")
				.Append("|nt=").Append(path != null ? path.nextCellCostTotal.ToString("F2") : "-")
				.Append("|nx=").Append(path != null ? path.nextCell.x + "," + path.nextCell.z : "-")
				.Append("|lm=").Append(path != null ? path.LastMovedTick : 0)
				.Append("|st=").Append(p.CurJob?.startTick ?? -1)
				.Append("|nw=").Append(p.mindState != null && p.mindState.nextMoveOrderIsWait ? 1 : 0);
		}
		Log.Message("[RimCoop QA PAWNS " + (lockHost != null ? "HOST" : "CLIENT") + "] tick=" + Find.TickManager.TicksGame
			+ " abs=" + Find.TickManager.TicksAbs + "/" + Find.TickManager.gameStartAbsTick
			+ " r=" + CurrentRandSeed() + ":" + CurrentRandIterations()
			+ " mc=" + Find.Maps.Count + ":" + string.Join(",", Find.Maps.Select(m => m.uniqueID.ToString()))
			+ " bc=" + string.Join(",", map.listerBuildings.allBuildingsColonist.Take(6).Select(b => b.thingIDNumber))
			+ " fc=" + string.Join(",", map.mapPawns.FreeColonistsSpawned.Take(6).Select(p => p.thingIDNumber)) + " " + sb);
	}
#endif

	static void ApplyLockCommand(Intent c) {
		if (ThingTrace.TryRecord(out int traceTick))
			ThingTrace.Record(traceTick, "command #" + c.Id + " " + c.Action + " map=" + c.Map + " p" + c.Pawn + " rng=" + ThingTrace.RandState());
		uint iterationsBefore = CurrentRandIterations();
		string? result = ApplyLockCommandInner(c);
		// The RNG state after the command and how many draws it took: the desync report names the first command
		// whose use of the RNG differs between host and guest (CommandRngReport).
		if (ThingTrace.TryRecord(out int doneTick))
			ThingTrace.Record(doneTick, "command-done #" + c.Id + " def=" + (string.IsNullOrEmpty(c.Def) ? "-" : c.Def.Replace(' ', '_')) + " rng=" + ThingTrace.RandState() + " draws=" + ((long)CurrentRandIterations() - iterationsBefore));
		CoopLog.Order(c, result);
		// The host tells the issuing guest how the command actually ended and sends the window reply
		// produced while executing it (the admission answer only meant "queued").
		if (lockHost != null && c.Scope != HostScope) DeliverLockResult(c, result);
		// The host's own order failed when the batch ran it: tell the host player (shown after the batch).
		if (lockHost != null && result != null && c.Scope == HostScope) Notify(result);
		else if (lockHost != null && result != null) Log.Message("[RimCoop] A guest's " + c.Action + " order (" + c.Def + (string.IsNullOrEmpty(c.Stuff) || c.Stuff.Length > 40 ? "" : " / " + c.Stuff) + ") did not apply: " + result);
	}

	static readonly string HostScope = new string('h', 32);
	internal static string HostScopeId => HostScope;

	/// <summary>Scope of the command being executed right now (null between commands and during ticks).</summary>
	internal static string? CurrentCommandScope;
	// Which player last ordered each pawn: windows the simulation later opens for that pawn's work
	// (trade, faction comms) are shown to that player only.
	static readonly Dictionary<int, string> commanders = new Dictionary<int, string>();

	static void NoteCommander(Intent c) {
		if (c.Action != ActionKind.FloatOption && c.Action != ActionKind.Move && c.Action != ActionKind.Attack && c.Action != ActionKind.Draft) return;
		if (c.Pawn > 0) commanders[c.Pawn] = c.Scope;
		if (c.Action == ActionKind.FloatOption) {
			try { foreach (var t in TargetList.Decode(c.Option)) if (t.Thing > 0) commanders[t.Thing] = c.Scope; } catch (System.IO.InvalidDataException) { }
		}
	}

	/// <summary>Who gave an order, in words: this player, the host, or a guest by name.</summary>
	internal static string ScopeName(string scope) {
		if (IsLocalScope(scope)) return "you (" + PlayerName + ")";
		if (scope == HostScope) return "host";
		if (lockHost != null) foreach (var entry in ledgers) if (entry.Value.Scope == scope) return "guest \"" + NameOf(entry.Key) + "\"";
		return Decisions.NameOf(scope, "another player");
	}

	/// <summary>A player left: their pawns' windows open for the host again.</summary>
	internal static void ForgetCommander(string scope) {
		foreach (var pawn in commanders.Where(entry => entry.Value == scope).Select(entry => entry.Key).ToList()) commanders.Remove(pawn);
	}

	internal static bool IsLocalScope(string scope) => scope == LocalScope;
	/// <summary>This player's command scope in the session.</summary>
	internal static string LocalScope => lockHost != null ? HostScope : ConnectionScope;
	internal static bool IsLocalCommander(Pawn? pawn) => pawn != null && commanders.TryGetValue(pawn.thingIDNumber, out var scope) ? IsLocalScope(scope) : Hosting;
	/// <summary>The player who last ordered this pawn; the host when nobody has.</summary>
	internal static string CommanderScope(Pawn? pawn) => pawn != null && commanders.TryGetValue(pawn.thingIDNumber, out var scope) ? scope : HostScope;
	internal static bool IsHostScope(string scope) => scope == HostScope;

	static void DeliverLockResult(Intent c, string? result) {
		foreach (var peer in guests.ToArray()) {
			if (!peer.Connected || !ledgers.TryGetValue(peer, out var ledger) || ledger.Scope != c.Scope) continue;
			try {
				int tick = Find.TickManager.TicksGame;
				var outcome = new Outcome { Id = c.Id, Scope = c.Scope, Accepted = result == null, Reason = result ?? "Applied at tick " + tick, Tick = tick };
				ledger.Complete(outcome);
				peer.Send(Kind.CommandResult, IntentWire.Encode(outcome));
				SendReplies(peer);
			} catch (Exception e) { Log.Warning("[RimCoop] Result delivery failed: " + e.Message); }
			return;
		}
	}

	static string? ApplyLockCommandInner(Intent c) {
		ClearReplies();
#if RIMCOOP_QA
		if (GenCommandLine.CommandLineArgPassed("rimcoopcmdtrace")) {
			Log.Message("[RimCoop QA CMDAPPLY " + (lockHost != null ? "HOST" : "CLIENT") + "] tick=" + Find.TickManager.TicksGame
				+ " action=" + c.Action + " pawn=" + c.Pawn + " at=" + c.X + "," + c.Z + " value=" + c.Value + " def=" + c.Def);
		}
#endif
		try {
			if (c.Action == ActionKind.Speed) {
				// Applied on every peer, so the guests' clocks and speed buttons follow the host.
				// Ultrafast is a developer speed: the game and its snapshots go up to 3.
				var speed = (TimeSpeed)Mathf.Clamp(c.Value, 0, 3);
				Find.TickManager.CurTimeSpeed = speed;
				if (lockHost != null) lockAnnouncedSpeed = (int)speed;
				return null;
			}
			if (c.Action == ActionKind.SaveSync) return GuestRepeatHostSave(c);
			if (c.Action == ActionKind.Info || c.Action == ActionKind.World) return "Not executed in a step batch";
			if (Current.Game == null) return "No game";
			string? outcome;
			// Research and policy edits are colony-wide; they still run with a map context when one exists.
			var map = Find.Maps.FirstOrDefault(m => m.uniqueID.ToString() == c.Map);
			NoteCommander(c);
			CurrentCommandScope = c.Scope;
			DevTools.ForCommand(c.Scope);
			QueueReplay.Held = c.Queued;
			try {
				bool colonyWide = c.Action == ActionKind.Research || c.Action == ActionKind.PolicyEdit || c.Action == ActionKind.Edit || c.Action == ActionKind.Dialog || c.Action == ActionKind.PawnDraft;
				if (GravshipCutscene.StartsTransition(c)) outcome = HostOrders.Apply(c);
				else if (map == null) outcome = colonyWide ? HostOrders.Apply(c) : "Map no longer exists";
				else outcome = MapContext.Run(map, () => HostOrders.Apply(c));
			} finally { CurrentCommandScope = null; QueueReplay.Held = false; DevTools.BeginSimulation(); }
#if RIMCOOP_QA
			if (GenCommandLine.CommandLineArgPassed("rimcoopcmdtrace")) {
				Log.Message("[RimCoop QA CMDRESULT " + (lockHost != null ? "HOST" : "CLIENT") + "] tick=" + Find.TickManager.TicksGame
					+ " action=" + c.Action + " pawn=" + c.Pawn + " result=" + (outcome ?? "ok"));
			}
#endif
			return outcome;
		} catch (Exception e) {
			Log.Warning("[RimCoop] Lockstep command " + c.Action + " failed: " + e);
#if RIMCOOP_QA
			Log.Message("[RimCoop QA CMDRESULT " + (lockHost != null ? "HOST" : "CLIENT") + "] tick=" + Find.TickManager.TicksGame
				+ " action=" + c.Action + " pawn=" + c.Pawn + " result=failed: " + e.GetType().Name);
#endif
			return "Command execution failed";
		}
	}

	// ---- command admission -----------------------------------------------------------

	/// <summary>Host: queues a validated remote intent for the next batch.</summary>
	internal static string? LockstepEnqueueRemote(Peer peer, Intent c) {
		if (!LockstepActive) return ApplyRemote(peer, c);
		if (lockHost?.Phase == LockPhase.Faulted) return "Shared simulation is stopped";
		if (lockWaiting.Contains(peer)) return "Checkpoint verification is pending";
		switch (LockstepRouting.Route(c, out string reason)) {
			case LockRoute.HostOnly: return ApplyRemote(peer, c);
			case LockRoute.Reject: return reason;
		}
		// Colony-wide notes (chat, presence, gravship cutscene) carry no map while the ship is in flight.
		bool mapless = c.Action == ActionKind.Dialog && string.IsNullOrEmpty(c.Map);
		if (c.Action != ActionKind.Speed && !mapless) {
			if (Current.Game == null || !Find.Maps.Any(m => m.uniqueID.ToString() == c.Map)) return "Map no longer exists";
		}
		if (lockQueue.Count >= LockQueueLimit) return "Order queue is full; retry next tick";
		if (Squads.Refusal(c, NameOf(peer), false) is string squad) return squad;
		QueueLockCommand(c);
		return null;
	}

	const string CommandTooLarge = "This change is too large to synchronize at once; change fewer items at a time";

	/// <summary>Host: queues an order produced by the local player.</summary>
	internal static void LockstepSubmitLocal(Intent c) {
		if (lockHost == null || Current.ProgramState != ProgramState.Playing || worldBusy) return;
		// Such a command would fail only when the step is encoded, and reload the game for everyone.
		if (!IntentWire.Fits(c)) { Notify(CommandTooLarge); return; }
		switch (LockstepRouting.Route(c, out string reason)) {
			case LockRoute.Reject:
				Notify(reason);
				return;
			case LockRoute.HostOnly:
				lockSimDepth++; SimEpoch++; RoomStatsUiIsolation.Recount();
				try {
					string? result;
					result = HostOnlyScope.Run(() => {
						if (c.Action == ActionKind.World) return WorldOrders.Apply(c);
						var map = Find.Maps.FirstOrDefault(m => m.uniqueID.ToString() == c.Map);
						return map == null ? "Map no longer exists" : MapContext.Run(map, () => HostOrders.Apply(c));
					});
					if (result == null) CommandStatus = "Applied"; else Notify(result);
				} catch (Exception e) { Notify("Command execution failed: " + e.Message); }
				finally { lockSimDepth--; }
				return;
		}
		if (lockQueue.Count >= LockQueueLimit) { Notify("Order queue is full; the order was dropped"); return; }
		if (Squads.Refusal(c, PlayerName, true) is string squad) { Notify(squad); return; }
		QueueLockCommand(c);
		CommandStatus = "Order queued for the next lockstep batch";
	}

	internal static Intent LockstepLocalIntent(ActionKind action, int pawn, int x, int z, int value, string def, string stuff, int target, string map, int x2, int z2, string option) {
		return new Intent { Scope = new string('h', 32), Id = ++lockLocalId, Action = action, Map = map, Pawn = pawn, X = x, Z = z, Value = value, Def = def, Stuff = stuff, Target = target, X2 = x2, Z2 = z2, Option = option, Queued = NativeInputEvent.QueueHeld() };
	}

	internal static string LockstepMapId() => (lockHost != null ? Find.CurrentMap?.uniqueID.ToString() : View?.Map) ?? "";

	// ---- guest -----------------------------------------------------------------------

	internal static void LockstepOnRandSync(byte[] payload) {
		if (client == null) return;
		lockRand = LockstepWire.Rand(payload);
		lockRandReady = true;
		if (lockClient != null) { ApplyRand(lockRand); DevTools.LoadGodScopes(lockRand.GodScopes); return; }
		if (lockClient == null && lockLoadCompleted) LockstepOnClientLoaded();
	}

	static void ReceiveStep(Frame frame) {
		var clientState = lockClient;
		if (clientState == null || clientState.Phase == LockPhase.Faulted || clientState == lockBrokenClient) return;
		StepBatch batch;
		try { batch = LockstepWire.Decode(frame.Payload); }
		catch (Exception e) { FaultGuest(clientState, "Invalid step: " + e.Message); return; }
		if (batch.CheckpointRevision != checkpointReceiver.LastRevision) return;
		if (!lockClientCheckpointVerified) { FaultGuest(clientState, "Commit arrived before checkpoint acceptance"); return; }
		if (batch.Ticks > 1) { FaultGuest(clientState, "Step exceeds the simulation scheduler granularity"); return; }
#if RIMCOOP_QA
		// Simulates a broken commit stream over the otherwise reliable transport.
		if (!lockDroppedStep && GenCommandLine.CommandLineArgPassed("rimcoopdropstep") && batch.Ticks > 0) {
			lockDroppedStep = true;
			Log.Warning("[RimCoop QA] dropping batch from tick " + batch.FromTick);
			return;
		}
#endif
		// Steps are played from a small buffer at the host's pace (LatencyAdapt.cs); a step must follow
		// the last buffered one, not the tick the game is at now.
		int expected = GuestExpectedTick(clientState);
		if (batch.BatchId < GuestExpectedBatch(clientState)) {
			if (ConflictingCommit(batch.BatchId, frame.Payload))
				FaultGuest(clientState, "Conflicting committed step " + batch.BatchId);
			return;
		}
		if (!LockstepClient.CanAcceptAt(batch, expected, GuestExpectedBatch(clientState), GuestExpectedSequence(clientState))) {
			GuestStepGap(clientState, batch, expected);
			return;
		}
		RememberCommit(batch.BatchId, frame.Payload);
		QueueGuestStep(clientState, batch, frame.Payload.Length);
	}

	static void GuestStepGap(LockstepClient state, StepBatch? batch, int expected = -1) {
		if (expected < 0) expected = state.Tick;
		FaultGuest(state, "Step gap at tick " + state.Tick + ", expected batch " + GuestExpectedBatch(state)
			+ " from " + expected + ", got " + (batch?.BatchId.ToString() ?? "?") + " from " + (batch?.FromTick.ToString() ?? "?"));
	}

	static void FaultGuest(LockstepClient state, string reason) {
		if (state.Phase == LockPhase.Faulted) return;
		state.Phase = LockPhase.Faulted;
		SyncWarning = reason;
		CoopLog.Write("DESYNC", reason + "\n" + ClockDiagnostic());
		Log.Warning("[RimCoop] Lockstep fault at tick " + state.Tick + ": " + reason);
		ClearGuestSteps();
		if (client != null && client.Connected) client.Send(Kind.LockState, LockstepWire.Lock(LockPhase.Faulted, reason));
	}

	static void ReportGuestStepError(LockstepClient state, string reason) {
		lockBrokenClient = state;
		Log.Warning("[RimCoop] " + reason);
		CoopLog.Write("DESYNC", reason + "\n" + ClockDiagnostic());
		ClearGuestSteps();
		if (client != null && client.Connected) client.Send(Kind.LockState, LockstepWire.Lock(LockPhase.Resync, reason.Length > 512 ? reason.Substring(0, 512) : reason));
	}

	// ---- frames ----------------------------------------------------------------------

	internal static bool LockstepHandleHostFrame(Peer peer, Frame frame) {
		switch (frame.Kind) {
			case Kind.GravshipReceipt:
				var receipt = Wire.Decode(frame.Payload, r => (Tick: r.ReadInt32(), Failed: r.ReadBoolean()));
				GravshipCutscene.ApplyReceipt(peer, receipt.Tick, receipt.Failed);
				return true;
			case Kind.StepProgress:
				if (lockHost == null || lockWaiting.Contains(peer)) return true;
				var progress = LockstepWire.Progress(frame.Payload);
				if (!lockExpectCheckpoint.TryGetValue(peer, out long activeRevision) || activeRevision != progress.checkpoint) return true;
				if (progress.received > lockHost.Tick) throw new System.IO.InvalidDataException("Guest acknowledged an unpublished step");
				sustainableByPeer[peer] = progress.sustainableTps;
				queueByPeer[peer] = progress.received - progress.tick;
				if (lockPeerKeys.TryGetValue(peer, out var peerKey) && lockHost.Ack(peerKey, progress.tick)) {
					NoteStepAcked(peer, progress.tick);
					peerAckTick[peer] = progress.tick;
				}
				return true;
			case Kind.StepReady:
				if (lockHost == null || !lockAwaitingCheckpointReady || !lockWaiting.Contains(peer)) return true;
				var (tick, loaded, loadedDigest) = LockstepWire.CheckpointReady(frame.Payload);
				if (!lockExpectCheckpoint.TryGetValue(peer, out long expected) || loaded < expected) return true;
				if (loaded != expected || tick != lockHost.Tick)
					throw new System.IO.InvalidDataException("Checkpoint " + loaded + " loaded at tick " + tick + "; expected revision " + expected + " at tick " + lockHost.Tick);
				if (loadedDigest != checkpointDigest) {
					FaultHost("Checkpoint checksum mismatch at tick " + tick + " (revision " + loaded
						+ "): host " + checkpointDigest + ", peer " + loadedDigest);
					return true;
				}
				if (lockPeerKeys.TryGetValue(peer, out string? key) && lockHost.Ack(key, tick)) {
					peerAckTick[peer] = tick;
					verifiedTicks[peer] = tick;
					lockWaiting.Remove(peer);
					Log.Message("[RimCoop] Checkpoint checksum verified at tick " + tick + " (revision " + loaded + ").");
					LockstepResumeCheckpoint();
				}
				return true;
			case Kind.Repair: HandleRepairReply(peer, frame.Payload); return true;
			case Kind.Desync:
				var report = LockstepWire.PostTickDigest(frame.Payload);
				if (TakeGuestDesyncTrace(report.tick, report.detail)) return true;
				if (!lockWaiting.Contains(peer) && lockExpectCheckpoint.TryGetValue(peer, out long revision) && report.checkpoint == revision)
					LockstepCompareDigest(peer, report.tick, report.appliedSequence, report.digest, report.detail);
				return true;
			case Kind.EditPatch:
			case Kind.EditCheck:
				return HostHandleEditFrame(peer, frame);
			case Kind.ResyncRequest:
#if RIMCOOP_QA
				// The focused install scenario deliberately exercises a save/reload.
				int requested = LockstepWire.ResyncRequest(frame.Payload);
				if (!lockAwaitingCheckpointReady && !lockWaiting.Contains(peer))
					LockstepScheduleResync("QA checkpoint requested at tick " + requested);
#endif
				return true;
			case Kind.LockState:
				LockstepWire.Lock(frame.Payload, out LockPhase reportedPhase, out string faultReason);
				// From a guest, "resync" says that a step failed in its game, "faulted" that it could not follow
				// the steps (a gap or a bad one). The host's game is sound either way: everyone reloads it, and the
				// session stops only if the failure keeps coming back.
				if ((reportedPhase == LockPhase.Faulted || reportedPhase == LockPhase.Resync) && !lockWaiting.Contains(peer)) RecoverFromStepError(faultReason);
				return true;
			default:
				return false;
		}
	}

	internal static bool LockstepHandleClientFrame(Frame frame) {
		switch (frame.Kind) {
			case Kind.Step: ReceiveStep(frame); return true;
			case Kind.EditAnswer: GuestEditAnswer(frame); return true;
			case Kind.CheckpointAccepted:
				var accepted = LockstepWire.ReadyFull(frame.Payload);
				if (lockClient == null || lockClient.Phase == LockPhase.Faulted || accepted.checkpoint != checkpointReceiver.LastRevision) return true;
				if (lockClientCheckpointVerified) return true;
				if (accepted.tick != lockClient.Tick) {
					FaultGuest(lockClient, "Checkpoint acceptance tick differs from the loaded tick");
					return true;
				}
				lockClientCheckpointVerified = true;
				lockClient.Phase = LockPhase.Running;
				Log.Message("[RimCoop] Lockstep client ready at tick " + lockClient.Tick + ".");
				return true;
			case Kind.RandSync: LockstepOnRandSync(frame.Payload); return true;
			case Kind.FilthSync: lockFilthPayload = frame.Payload; return true;
			case Kind.PatherSync: lockPatherPayload = frame.Payload; return true;
			case Kind.LockState:
				LockstepWire.Lock(frame.Payload, out LockPhase phase, out string reason);
				if (lockClient != null) {
					if (lockClient.Phase == LockPhase.Faulted && phase != LockPhase.Resync) return true;
					if (phase == LockPhase.Resync) { ReportGuestDesyncTrace(reason); return true; }
					lockClient.Phase = phase;
					if (phase == LockPhase.Faulted) {
						Log.Warning("[RimCoop] Lockstep fault at tick " + lockClient.Tick + ": " + reason);
						ReportGuestDesyncTrace(reason);
						ClearGuestSteps();
						SyncWarning = reason;
					}
				}
				ReceivePauseNotice(phase, reason);
				return true;
			case Kind.Desync: return true;
			case Kind.Repair: ReceiveRepair(frame.Payload); return true;
			default: return false;
		}
	}

	// ---- determinism -----------------------------------------------------------------

	static uint CurrentRandSeed() => randSeedField?.GetValue(null) is uint seed ? seed : 0u;
	static uint CurrentRandIterations() => randIterationsField?.GetValue(null) is uint iterations ? iterations : 0u;

	static void ApplyRand(RandState state) {
		randSeedField?.SetValue(null, state.Seed);
		randIterationsField?.SetValue(null, state.Iterations);
	}

	// Desync logs cost nothing on the wire while the game agrees: each side keeps its recent state breakdowns, and
	// the full trace is built only when the host finds a difference. The guest then sends its trace once.
	static readonly Dictionary<int, (string digest, string detail)> guestDigestDetails = new Dictionary<int, (string, string)>();
	static int desyncTraceTick = -1;
	static string desyncHostTrace = "";

	static string DiagnosticTrace(int tick, string detail) {
		var lines = new List<string>();
		ThingTrace.Flush(tick, lines);
		return detail + "\n" + string.Join("\n", lines);
	}

	static byte[] PackDiagnosticTrace(int tick, string detail) {
		var lines = new List<string>();
		ThingTrace.Flush(tick, lines);
		var packed = DesyncDetail.Pack(detail + "\n" + string.Join("\n", lines));
		// If the full history exceeds the wire limit, send the state breakdown and a recent suffix.
		for (int first = lines.Count / 2; packed.Length == 0 && first > 0 && first < lines.Count; ) {
			packed = DesyncDetail.Pack(detail + "\noperation.partial=1\n" + string.Join("\n", lines.Skip(first)));
			int next = first + (lines.Count - first + 1) / 2;
			first = next;
		}
		return packed.Length == 0 ? DesyncDetail.Pack(detail) : packed;
	}

	/// <summary>Writes "Last desync host/guest.txt" in the log folder; the pair before it is kept as "Previous desync".</summary>
	static void WriteDesyncFile(string role, int tick, string trace) {
		if (string.IsNullOrEmpty(CoopLog.Folder)) return;
		try {
			string path = System.IO.Path.Combine(CoopLog.Folder, "Last desync " + role + ".txt");
			if (System.IO.File.Exists(path)) System.IO.File.Copy(path, System.IO.Path.Combine(CoopLog.Folder, "Previous desync " + role + ".txt"), true);
			System.IO.File.WriteAllText(path, "tick=" + tick + "\n" + trace);
			Log.Message("[RimCoop] Desync log written: " + path);
		} catch (Exception e) { Log.Warning("[RimCoop] Could not write the desync log: " + e.Message); }
	}

	/// <summary>The guest, told by the host that the states differ at a tick: keeps its trace and sends it once.</summary>
	static void ReportGuestDesyncTrace(string reason) {
		const string prefix = "State mismatch at tick ";
		if (!ThingTrace.Enabled || client == null || !reason.StartsWith(prefix, StringComparison.Ordinal) ||
		    !int.TryParse(reason.Substring(prefix.Length), out int tick) || !guestDigestDetails.TryGetValue(tick, out var kept)) return;
		try {
			WriteDesyncFile("guest", tick, DiagnosticTrace(tick, kept.detail));
			client.Send(Kind.Desync, LockstepWire.PostTickDigest(checkpointReceiver.LastRevision, executingSequence, tick, kept.digest, PackDiagnosticTrace(tick, kept.detail)));
		} catch (Exception e) { Log.Warning("[RimCoop] Could not send the desync log: " + e.Message); }
	}

	/// <summary>The host: the guest's trace for the difference found last, which arrives after the fault.</summary>
	static bool TakeGuestDesyncTrace(int tick, byte[] packed) {
		if (tick != desyncTraceTick) return false;
		string guest = DesyncDetail.Unpack(packed);
		if (!guest.Contains("\noperation.")) return false;
		desyncTraceTick = -1;
		WriteDesyncFile("guest", tick, guest);
		// Only now are both journals here: the cause goes into the resync window that is still open.
		var cause = DesyncCause.Find(desyncHostTrace, guest);
		if (cause != null) NoteDesyncCause(cause);
		var report = new List<string>(DesyncDetail.Diff(WithoutOperations(desyncHostTrace), WithoutOperations(guest)));
		report.Insert(0, CommandRngSummary(desyncHostTrace, guest));
		report.Add("Recorded operation differences (limited trace window):");
		report.AddRange(OperationDifferences(desyncHostTrace, guest));
		if (cause != null) report.Add("Earliest differing event in the journal: " + cause);
		CoopLog.Write("DESYNC", "Trace comparison at tick " + tick + ":\n" + string.Join("\n", report));
		return true;
	}

	static void LockstepDigestTick() {
		int tick = Find.TickManager.TicksGame;
		if (tick % LockDigestInterval != 0) return;
#if RIMCOOP_QA
		if (lockClient != null) InjectDesync(tick);
#endif
		string digest;
		try { digest = LockstepDigest(tick); } catch (Exception e) { if (!digestFailLogged) { digestFailLogged = true; Log.Warning("[RimCoop] Digest failed: " + e); } else Log.Warning("[RimCoop] Digest failed: " + e.Message); return; }
		if (lockHost != null) {
			lockDigests[tick] = (executingSequence, digest);
			lockDigestDetails[tick] = lockLastDetail;
			while (lockDigests.Count > 64) lockDigests.Remove(lockDigests.Keys.Min());
			while (lockDigestDetails.Count > 64) lockDigestDetails.Remove(lockDigestDetails.Keys.Min());
		} else if (lockClient != null && client != null) {
#if RIMCOOP_QA
			// Exercises the fault path: report a deliberately wrong digest once.
			if (!lockForcedDesync && GenCommandLine.CommandLineArgPassed("rimcoopforcedesync") && tick >= 600) {
				lockForcedDesync = true;
				digest = (digest[0] == 'A' ? 'B' : 'A') + digest.Substring(1);
				Log.Warning("[RimCoop QA] forced desync digest at tick " + tick);
			}
#endif
			byte[]? detail = null;
			if (ThingTrace.Enabled) {
				guestDigestDetails[tick] = (digest, lockLastDetail);
				while (guestDigestDetails.Count > TickTraceBuffer.Window / LockDigestInterval)
					guestDigestDetails.Remove(guestDigestDetails.Keys.Min());
			}
			try {
				// A very large colony's breakdown does not fit one message: send its beginning rather than nothing.
				var lines = WithoutState(lockLastDetail).Split('\n');
				detail = DesyncDetail.Pack(string.Join("\n", lines));
				for (int keep = lines.Length / 2; detail.Length == 0 && keep > 0; keep /= 2) detail = DesyncDetail.Pack(string.Join("\n", lines.Take(keep)) + "\ndigest.partial=1");
			} catch { }
			try { client.Send(Kind.Desync, LockstepWire.PostTickDigest(checkpointReceiver.LastRevision, executingSequence, tick, digest, detail)); } catch (Exception e) { Log.Warning("[RimCoop] Digest send failed: " + e.Message); }
		}
	}

	static int WorldPollutionHash() {
		int hash = 0;
		foreach (var layer in Find.WorldGrid.PlanetLayers.OrderBy(l => l.Key))
			foreach (var tile in layer.Value.Tiles)
				if (tile.pollution != 0f) hash = Gen.HashCombineInt(hash, Gen.HashCombineInt(tile.tile.tileId, BitConverter.ToInt32(BitConverter.GetBytes(tile.pollution), 0)));
		return hash;
	}

	// Covers every map (players may look at different maps; the current map is per player) plus
	// colony-wide state that commands change without moving pawns.
	static string LockstepDigest(int tick, bool postTick = true) {
		var parts = new List<string> { "tick=" + tick };
		// Checkpoint RNG arrives in RandSync. Compare the stream after simulation,
		// before the next commit installs its boundary state.
		if (postTick) parts.Add("rand=" + CurrentRandSeed() + ":" + CurrentRandIterations());
		var detail = new List<string>();
		int totalThings = 0;
		foreach (var map in Find.Maps.OrderBy(m => m.uniqueID)) {
			var pawns = map.mapPawns.AllPawnsSpawned.OrderBy(p => p.thingIDNumber).Select(CapturePawnState).ToArray();
			string m = "map" + map.uniqueID + ".";
			var pawnDetails = new List<string>();
			var thingDetails = new List<string>();
			foreach (var p in pawns)
				pawnDetails.Add(m + "pawn." + p.Id + "=" + p.X + "," + p.Z + " " + p.Job + " hp" + (int)Math.Round(p.Health * 1000f) + (p.Drafted ? " drafted" : "") + (p.Downed ? " downed" : "") + (p.Dead ? " dead" : "") + " r" + p.Relation);
			// Motes are pictures (floating text, smoke): many appear only where a player's camera looks
			// (MoteMaker checks ShouldSpawnMotesAt), so they are left out of the comparison.
			// One pass over the map's things (the digest runs every second of game time): count per def, then list in a fixed order.
			var defCounts = new Dictionary<string, int>();
			int things = 0;
			var allThings = map.listerThings.AllThings;
			for (int ti = 0; ti < allThings.Count; ti++) {
				var t = allThings[ti];
				if (t.Destroyed || t.def.category == ThingCategory.Mote) continue;
				things++;
				defCounts.TryGetValue(t.def.defName, out int n);
				defCounts[t.def.defName] = n + 1;
			}
			var defNames = new List<string>(defCounts.Keys);
			defNames.Sort(StringComparer.Ordinal);
			foreach (var name in defNames) thingDetails.Add(m + "things." + name + "=" + defCounts[name]);
			detail.AddRange(pawnDetails);
			detail.AddRange(thingDetails);
			if (ThingTrace.Enabled) {
				try {
					ThingTrace.Snapshot(map, detail);
					foreach (var pawn in map.mapPawns.AllPawnsSpawned)
						detail.Add(m + "state.pawn." + pawn.thingIDNumber + "=" + ThingTrace.PawnState(pawn));
				} catch (Exception e) { detail.Add(m + "state.error=" + e.GetType().Name); }
			}
			foreach (var g in map.designationManager.AllDesignations.GroupBy(d => d.def.defName).OrderBy(g => g.Key, StringComparer.Ordinal))
				detail.Add(m + "designations." + g.Key + "=" + g.Count());
			foreach (var z in map.zoneManager.AllZones.OrderBy(z => z.ID))
				detail.Add(m + "zone." + z.ID + "=" + z.GetType().Name + " " + z.CellCount);
			foreach (var a in map.areaManager.AllAreas)
				detail.Add(m + "area." + a.GetType().Name + "/" + a.ID + "=" + a.TrueCount);
			foreach (var b in map.listerBuildings.allBuildingsColonist.OfType<Building_WorkTable>().Where(b => b.billStack.Count > 0).OrderBy(b => b.thingIDNumber))
				detail.Add(m + "bills." + b.thingIDNumber + "=" + string.Join(",", b.billStack.Bills.Select(x => x.recipe.defName)));
			totalThings += things;
			string pawnsHash = SyncDigest.Pawns(pawns);
			string thingsHash = SyncDigest.Combine(thingDetails.ToArray());
			string mapHash = SyncDigest.Combine(pawnsHash, thingsHash, "things=" + things
				+ " zones=" + map.zoneManager.AllZones.Count + ":" + map.zoneManager.AllZones.Sum(z => z.CellCount)
				+ " designations=" + map.designationManager.AllDesignations.Count
				+ " areas=" + map.areaManager.AllAreas.Count + ":" + map.areaManager.AllAreas.Sum(a => a.TrueCount)
				+ " bills=" + map.listerBuildings.allBuildingsColonist.OfType<Building_WorkTable>().Sum(b => b.billStack.Count));
			detail.Add(m + "hash.pawns=" + pawnsHash);
			detail.Add(m + "hash.things=" + thingsHash);
			detail.Add(m + "hash=" + mapHash);
			parts.Add("map=" + map.uniqueID + ":" + mapHash);
		}
		var research = Find.ResearchManager.GetProject();
		parts.Add("research=" + (research?.defName ?? "-") + ":" + (research == null ? 0 : (int)Find.ResearchManager.GetProgress(research)));
		parts.Add("caravans=" + string.Join(",", Find.WorldObjects.Caravans.OrderBy(c => c.ID).Select(c => c.ID + "@" + c.Tile)));
		parts.Add("godMode=" + DebugSettings.godMode);
		// Relations, quests and world pollution: a difference there showed only much later, as a raid on one side.
		parts.Add("goodwill=" + string.Join(",", Find.FactionManager.AllFactionsListForReading.Where(f => !f.IsPlayer).Select(f => f.loadID + ":" + (f.RelationWith(Faction.OfPlayer, true) is FactionRelation r ? r.baseGoodwill + "/" + (int)r.kind : "-"))));
		parts.Add("quests=" + string.Join(",", Find.QuestManager.QuestsListForReading.Where(q => q.State == QuestState.NotYetAccepted || q.State == QuestState.Ongoing).Select(q => q.id + ":" + (int)q.State)));
		if (ModsConfig.BiotechActive && tick % (LockDigestInterval * 20) == 0) parts.Add("worldpollution=" + WorldPollutionHash());
		parts.Add("policies=" + PawnPolicyOrders.All().Count());
		// Storage, bill and policy settings that native windows edit (D-06): a missed local edit shows up here.
		var settingsDetail = new List<string>();
		try { parts.Add("settings=" + EditState.ColonySettingsHash(settingsDetail).Substring(0, 16)); } catch (Exception e) { parts.Add("settings=error:" + e.GetType().Name); }
		string digest = SyncDigest.Combine(parts.ToArray());
		// Breakdown only (not hashed): state that leads to a mismatch later, to show where it started.
		try {
			foreach (var map in Find.Maps)
				detail.Add("map" + map.uniqueID + ".lords=" + string.Join(",", map.lordManager.lords.Select(l => l.LordJob?.GetType().Name ?? "-").OrderBy(n => n, StringComparer.Ordinal)));
			foreach (var q in Find.QuestManager.QuestsListForReading.Where(q => q.State == QuestState.NotYetAccepted || q.State == QuestState.Ongoing)) detail.Add("quest." + q.id + "=" + q.State + " " + (q.root?.defName ?? "-"));
			detail.Add("colony.incidentqueue=" + string.Join(",", ((AccessTools.Field(typeof(IncidentQueue), "queuedIncidents")?.GetValue(Find.Storyteller.incidentQueue) as List<QueuedIncident>) ?? new List<QueuedIncident>()).Select(qi => (qi.FiringIncident?.def?.defName ?? "-") + "@" + qi.FireTick)));
			foreach (var g in Find.WorldObjects.AllWorldObjects.GroupBy(o => o.def.defName).OrderBy(g => g.Key, StringComparer.Ordinal)) detail.Add("world." + g.Key + "=" + g.Count());
			detail.Add("colony.worldpawns=" + Find.WorldPawns.AllPawnsAlive.Count + " alive, " + Find.WorldPawns.AllPawnsDead.Count + " dead");
			// The shared ID counters (things, jobs, bills...): a counter that moved on one peer only names the
			// cause of the next desync (two peers spawn the same animal under different IDs).
			detail.Add("colony.ids=" + string.Join(" ", idCounterFields.Select(f => f.Name.Replace("next", "").Replace("ID", "") + ":" + f.GetValue(Find.UniqueIDsManager))));
			foreach (var fa in Find.FactionManager.AllFactionsListForReading) if (!fa.IsPlayer && !fa.Hidden) detail.Add("faction." + fa.loadID + " " + fa.def.defName + "=" + fa.PlayerGoodwill + " " + fa.PlayerRelationKind);
		} catch (Exception e) { detail.Add("detail.error=" + e.GetType().Name); }
		detail.AddRange(settingsDetail);
		foreach (var part in parts) if (!part.StartsWith("map=", StringComparison.Ordinal)) { int eq = part.IndexOf('='); detail.Add("colony." + (eq < 0 ? part : part.Substring(0, eq) + "=" + part.Substring(eq + 1))); }
		lockLastDetail = string.Join("\n", detail);
#if RIMCOOP_QA
		if (!lockDumpDone && Find.CurrentMap != null) {
			lockDumpDone = true;
			var current = Find.CurrentMap;
			string top = string.Join(",", current.listerThings.AllThings.GroupBy(t => t.def.defName).OrderByDescending(g => g.Count()).Take(10).Select(g => g.Key + "=" + g.Count()));
			Log.Message("[RimCoop QA THINGS " + (lockHost != null ? "HOST" : "CLIENT") + "] total=" + current.listerThings.AllThings.Count(t => !t.Destroyed) + " destroyed=" + current.listerThings.AllThings.Count(t => t.Destroyed) + " top=" + top);
		}
		// Rand is reported for diagnostics only; it is synchronised per batch and consumed by UI.
		if (postTick) Log.Message("[RimCoop QA DIGEST " + (lockHost != null ? "HOST" : "CLIENT") + "] tick=" + tick + " rand=" + CurrentRandSeed() + ":" + CurrentRandIterations() + " map=all/" + Find.Maps.Count + " pawns=" + digest.Substring(0, 12) + " things=" + totalThings);
		// Desync diagnostics: the hashed parts plus a per-pawn, per-area and per-zone breakdown, so the
		// QA scorer can name what differs at the first mismatching tick.
		if (GenCommandLine.CommandLineArgPassed("rimcoopdigestparts")) {
			var qaDetail = new List<string>(parts);
			foreach (var map in Find.Maps) {
				qaDetail.Add("pawnlist" + map.uniqueID + "=" + string.Join(";", map.mapPawns.AllPawnsSpawned.OrderBy(p => p.thingIDNumber).Select(p =>
					p.thingIDNumber + "@" + p.Position.x + "," + p.Position.z + ":" + (p.CurJob?.def.defName ?? "-") + ":"
					+ (int)Math.Round(p.health.summaryHealth.SummaryHealthPercent * 1000f) + ":"
					+ (p.Drafted ? "D" : "") + (p.Downed ? "d" : "") + (p.Dead ? "x" : "") + ":"
					+ (p.Faction == Faction.OfPlayer ? 1 : p.HostileTo(Faction.OfPlayer) ? 2 : 0))));
				// What the pathfinder reads and the digest does not: the path cost grid, walkability and the regions' count.
				try {
					var pg = map.pathing.Normal.pathGrid; var walk = map.pathing.Normal.pathGrid;
					ulong h = 14695981039346656037UL, hw = 14695981039346656037UL;
					for (int ci = 0; ci < map.cellIndices.NumGridCells; ci++) {
						h = (h ^ (ulong)(uint)pg.Cost(map.cellIndices.IndexToCell(ci))) * 1099511628211UL;
						hw = (hw ^ (walk.Walkable(map.cellIndices.IndexToCell(ci)) ? 1UL : 0UL)) * 1099511628211UL;
					}
					int regions = 0; foreach (var r in map.regionGrid.AllRegions_NoRebuild_InvalidAllowed) regions++;
					qaDetail.Add("pathgrid" + map.uniqueID + "=cost:" + h.ToString("X") + ",walk:" + hw.ToString("X") + ",regions:" + regions + ",dirty:" + (map.regionDirtyer.AnyDirty ? 1 : 0));
				} catch (Exception e) { qaDetail.Add("pathgrid" + map.uniqueID + "=error:" + e.GetType().Name); }
				qaDetail.Add("arealist" + map.uniqueID + "=" + string.Join(";", map.areaManager.AllAreas.Select(a => a.GetType().Name + "/" + a.ID + ":" + a.TrueCount)));
				qaDetail.Add("zonelist" + map.uniqueID + "=" + string.Join(";", map.zoneManager.AllZones.Select(z => z.GetType().Name + "/" + z.ID + ":" + z.CellCount)));
				qaDetail.Add("designationlist" + map.uniqueID + "=" + string.Join(";", map.designationManager.AllDesignations.GroupBy(d => d.def.defName).OrderBy(g => g.Key).Select(g => g.Key + ":" + g.Count())));
			}
			var project = Find.ResearchManager.GetProject();
			qaDetail.Add("researchprogress=" + (project == null ? "-" : Find.ResearchManager.GetProgress(project).ToString("R", System.Globalization.CultureInfo.InvariantCulture)));
			Log.Message("[RimCoop QA DIGESTPARTS " + (lockHost != null ? "HOST" : "CLIENT") + "] " + string.Join(" | ", qaDetail));
		}
#endif
		return digest;
	}

	static void LockstepCompareDigest(Peer peer, int tick, long sequence, string digest, byte[] guestDetail) {
		if (lockHost == null || lockHost.Phase == LockPhase.Faulted || !lockDigests.TryGetValue(tick, out var sample)) return;
		// A restart is already on its way: later samples of the same divergence add nothing.
		if (lockResyncInProgress.Length > 0 || lockResyncDeferred.Length > 0) return;
		if (sample.sequence != sequence) {
			FaultHost("Applied command sequence mismatch at tick " + tick + ": " + sample.sequence + " vs " + sequence);
			return;
		}
		string mine = sample.hash;
		// Samples taken before a repair reached the guest still show the old difference.
		if (repairWatch.TryGetValue(peer, out var watch) && tick <= watch.tick) return;
		if (mine == digest) { if (!verifiedTicks.TryGetValue(peer, out int prior) || tick > prior) verifiedTicks[peer] = tick; NoteCleanSample(peer); return; }
		DevJournal.NoteDesync(tick, null);
#if RIMCOOP_QA
		RandCallTrace.Dump("HOST");
#endif
		var report = new List<string>();
		DesyncClass? differs = null;
		DesyncCause? cause = null;
		try {
			string guest = DesyncDetail.Unpack(guestDetail);
			if (guest.Length > 0 && lockDigestDetails.TryGetValue(tick, out string? hostDetail)) {
				var diff = DesyncDetail.Diff(WithoutState(WithoutOperations(hostDetail)), WithoutState(WithoutOperations(guest)));
				DevJournal.NoteDesync(tick, diff.FirstOrDefault());
				report.Add(diff.Count == 0 ? "No differences in the available state breakdown." : "State differences:");
				report.AddRange(diff);
				differs = DesyncClass.Of(WithoutState(hostDetail), guest, IsFilthDef);
				cause = DesyncCause.Find(hostDetail, guest);
				if (cause != null) report.Add("Earliest differing object event in the journal: " + cause);

				if (ThingTrace.Enabled) {
					desyncTraceTick = tick;
					desyncHostTrace = DiagnosticTrace(tick, hostDetail);
					WriteDesyncFile("host", tick, desyncHostTrace);
				}
			} else report.Add("No comparable state breakdown received.");
		} catch (Exception e) { report.Add("Could not complete the breakdown: " + e.Message); }
		long revision = lockExpectCheckpoint.TryGetValue(peer, out long loaded) ? loaded : checkpointRevision;
		string refusal = TrySilentRepair(peer, tick, differs);
		report.Add(refusal.Length == 0 ? "Silent repair sent." : "No silent repair: " + refusal);
		CoopLog.RecordDesync(tick, revision, lockPeerKeys.TryGetValue(peer, out var key) ? key : "peer", mine, digest, report);
		NoteDesyncStats(tick, differs, refusal, cause);
		if (refusal.Length == 0) {
			Log.Warning("[RimCoop] State differs at tick " + tick + " (" + string.Join(", ", differs!.Parts) + "): repaired without a resync.");
			return;
		}
		SyncWarning = "DESYNC at tick " + tick;
		Log.Error("[RimCoop] DESYNC at tick " + tick + ": host " + mine + ", peer " + digest);
		if (cause != null) NoteDesyncCause(cause);
		RecoverFromMismatch(tick);
	}

	/// <summary>The states differ: every player restarts from a fresh checkpoint of the host's game.</summary>
	static void RecoverFromMismatch(int tick) {
		string reason = "State mismatch at tick " + tick;
		CoopLog.Write("DESYNC", reason + "\n" + ClockDiagnostic());
		// "Resync" with this reason asks the guest for its trace, while it still has the state that differed.
		var payload = LockstepWire.Lock(LockPhase.Resync, reason);
		foreach (var peer in guests) if (peer.Connected) peer.Send(Kind.LockState, payload);
		LockstepScheduleResync(reason);
	}

	/// <summary>One line naming the first command whose RNG use differs, and the mod that owns its definition.</summary>
	static string CommandRngSummary(string host, string guest) {
		try {
			var verdict = CommandRngReport.Analyze(host, guest);
			string line = "First command with different RNG use: " + verdict.Summary;
			string? mod = verdict.Found ? ModOfDef(verdict.Def) : null;
			if (mod != null) line += " Its definition comes from the mod \"" + mod + "\": look for it in the output of tools/modscan.";
			return line;
		} catch (Exception e) { return "First command with different RNG use: could not be determined (" + e.GetType().Name + ")."; }
	}

	/// <summary>The mod that defines a thing, terrain or recipe by name; null for the base game and DLC or an unknown name.</summary>
	static string? ModOfDef(string defName) {
		if (string.IsNullOrEmpty(defName) || defName == "-") return null;
		string name = defName.Replace(' ', '_');
		Def? def = DefDatabase<ThingDef>.GetNamedSilentFail(name);
		def ??= DefDatabase<TerrainDef>.GetNamedSilentFail(name);
		def ??= DefDatabase<RecipeDef>.GetNamedSilentFail(name);
		var pack = def?.modContentPack;
		return pack == null || pack.IsOfficialMod ? null : pack.Name;
	}

	static string WithoutOperations(string detail) =>
		string.Join("\n", detail.Split('\n').Where(line => !line.StartsWith("operation.", StringComparison.Ordinal)));

	// The per-object breakdown is kept for the desync log and is not part of the regular report to the host.
	static string WithoutState(string detail) =>
		string.Join("\n", detail.Split('\n').Where(line => !line.Contains(".state.")));

	static List<string> OperationDifferences(string host, string guest) {
		string[] hostLines = host.Split('\n').Where(IsOperationEvent).ToArray();
		string[] guestLines = guest.Split('\n').Where(IsOperationEvent).ToArray();
		// The two traces are built at different moments, so their oldest ticks differ: compare what both still have.
		int firstTick = hostLines.Length > 0 && guestLines.Length > 0 ? Math.Max(OperationTick(hostLines[0]), OperationTick(guestLines[0])) : 0;
		if (host.Contains("\noperation.partial=1") && hostLines.Length > 0) firstTick = Math.Max(firstTick, OperationTick(hostLines[0]) + 1);
		if (guest.Contains("\noperation.partial=1") && guestLines.Length > 0) firstTick = Math.Max(firstTick, OperationTick(guestLines[0]) + 1);
		return DesyncDetail.Diff(
			string.Join("\n", hostLines.Where(line => OperationTick(line) >= firstTick)),
			string.Join("\n", guestLines.Where(line => OperationTick(line) >= firstTick)), 12);
	}

	static bool IsOperationEvent(string line) => OperationTick(line) >= 0;

	static int OperationTick(string line) =>
		line.StartsWith("operation.", StringComparison.Ordinal) && line.Length > 21 && line[20] == '.' &&
		int.TryParse(line.Substring(10, 10), out int tick) ? tick : -1;

	// Existing explicit recovery path and world-transition checkpoint handling.
	internal static void RequestResync(string reason, bool urgent = false) => LockstepScheduleResync(reason, urgent);

	/// <summary>Stops a guest whose state changed outside the shared simulation.</summary>
	internal static void StopGuestForExternalChange(string reason) {
		if (lockClient != null) FaultGuest(lockClient, reason);
	}

#if RIMCOOP_QA
	internal static void GuestRequestResync(string reason) {
		if (client == null || lockClient == null) return;
		Log.Message("[RimCoop QA] " + reason);
		client.Send(Kind.ResyncRequest, LockstepWire.ResyncRequest(lockClient.Tick));
	}
#endif

	static void LockstepScheduleResync(string reason, bool urgent = false) {
		if (lockHost == null || lockHost.Phase == LockPhase.Faulted) return;
		if (GravshipCutscene.Running) { lockResyncDeferred = reason; return; }
		if (lockHostReloadPending || checkpointCaptureQueued || worldBusy) return;
		// The host is in a window that changes only its own copy (HostOnlyWindows): the resync waits for it.
		if (HostOnlyWindows.AnyOpen) { lockResyncDeferred = reason; return; }
		double now = Time.realtimeSinceStartup;
		if (!urgent && now < lockNextResyncAt) {
			if (lockResyncDeferred.Length == 0) Log.Warning("[RimCoop] Resync due (" + reason + ") right after the previous one; it runs in " + (lockNextResyncAt - now).ToString("F0") + " s.");
			lockResyncDeferred = reason;
			return;
		}
		lockResyncDeferred = "";
		lockResyncInProgress = reason;
		lockNextResyncAt = now + ResyncCooldownSeconds;
		HoldReason("HoldResync");
		lockHost.Phase = LockPhase.Paused;
		lockAccumulator = 0;
		lockStallSince = 0;
		foreach (var guest in guests.ToArray()) if (guest.Connected) checkpointWaiting.Add(guest);
		Log.Warning("[RimCoop] Resync scheduled: " + reason + ". A fresh checkpoint will restart every peer.");
		DiagResync(reason);
	}
}
}

namespace RimCoop {
/// <summary>Hands tick advancement to the lockstep session while one is active.</summary>
[HarmonyLib.HarmonyPatch(typeof(TickManager), nameof(TickManager.TickManagerUpdate))]
static class LockstepTickPatch {
 static bool Prefix() => !Session.LockstepControllingClock;
}

/// <summary>
/// The things that may need hauling are a HashSet: its order depends on the history of additions and removals.
/// A guest's storage edit is applied locally and reverted (EditWatch) before the shared command arrives, which
/// removes and re-adds things only on that guest, so haulers walked the set in another order and picked other
/// things (a HaulToCell desync). Inside the shared simulation the set is handed out sorted by thing ID instead.
/// </summary>
[HarmonyLib.HarmonyPatch(typeof(ListerHaulables), nameof(ListerHaulables.ThingsPotentiallyNeedingHauling))]
static class OrderedHaulablesPatch {
 sealed class Cache { public int Count = -1, Version = -1; public HashSet<Thing>? Source; public readonly List<Thing> Sorted = new List<Thing>(); }
 static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ListerHaulables, Cache> caches = new System.Runtime.CompilerServices.ConditionalWeakTable<ListerHaulables, Cache>();
 static readonly FieldInfo? versionField = AccessTools.Field(typeof(HashSet<Thing>), "_version") ?? AccessTools.Field(typeof(HashSet<Thing>), "version") ?? AccessTools.Field(typeof(HashSet<Thing>), "m_version");
 static void Postfix(ListerHaulables __instance, ref ICollection<Thing> __result) {
  if (!Session.InSimulation || !(__result is HashSet<Thing> set)) return;
  var cache = caches.GetValue(__instance, _ => new Cache());
  int version = versionField?.GetValue(set) is int v ? v : -2;
  if (version == -2 || !ReferenceEquals(cache.Source, set) || cache.Version != version || cache.Count != set.Count) {
   cache.Sorted.Clear();
   cache.Sorted.AddRange(set);
   cache.Sorted.Sort((a, b) => a.thingIDNumber.CompareTo(b.thingIDNumber));
   cache.Source = set; cache.Version = version; cache.Count = set.Count;
  }
  __result = cache.Sorted;
 }
}

/// <summary>
/// Map generation that the shared simulation itself starts (a caravan arriving at a site, an ambush, a caravan
/// meeting, transport pods landing, settling) is queued by RimWorld as a long event and runs on a later frame,
/// outside the shared tick. The host stops its clock while the event runs, a guest may still be playing buffered
/// steps, so the map was entered at different ticks (or, in one log, only on the host: the guest still had the
/// caravan on the world map). Such events run right away instead, inside the tick, the same on every peer.
/// </summary>
[HarmonyLib.HarmonyPatch(typeof(LongEventHandler), nameof(LongEventHandler.QueueLongEvent), new[] { typeof(Action), typeof(string), typeof(bool), typeof(Action<Exception>), typeof(bool), typeof(bool), typeof(Action) })]
static class SimulationMapEventPatch {
 static bool Prefix(Action action, string textKey, Action<Exception> exceptionHandler, Action callback) {
  if (!Session.InSimulation || action == null || (textKey != "GeneratingMapForNewEncounter" && textKey != "GeneratingMap" && textKey != "SpawningColonists" && textKey != "GeneratingLabyrinth" && textKey != "GeneratingCitadel")) return true; // GeneratingCitadel: RimCities
  var clock = System.Diagnostics.Stopwatch.StartNew();
  try { action(); }
  catch (Exception e) { if (exceptionHandler != null) exceptionHandler(e); else Log.Error("[RimCoop] Map generation inside the shared clock failed: " + e); }
  try { callback?.Invoke(); } catch (Exception e) { Log.Error("[RimCoop] Map generation callback failed: " + e); }
  CoopLog.Write("MOD", "Generated a map inside the shared clock at tick " + Find.TickManager.TicksGame + " (" + textKey + ", " + clock.ElapsedMilliseconds + " ms).");
  return false;
 }
}

/// <summary>
/// In a co-op session the game advances only through the shared clock. On some computers RimWorld ran one
/// extra tick right after a checkpoint load (outside TickManagerUpdate), so the host restarted at tick N+1
/// while guests loaded the same save at N: every guest hit a step gap and asked for a resync, forever.
/// Any tick outside the shared simulation is skipped and the first one is logged with where it came from.
/// </summary>
[HarmonyLib.HarmonyPatch(typeof(TickManager), nameof(TickManager.DoSingleTick))]
[HarmonyLib.HarmonyPriority(HarmonyLib.Priority.First)]
static class StrayTickGuardPatch {
 // A tick started from inside a running tick. RimWorld does this when a gravship reaches a new map and the
 // player's own "pause on load" option is on (GravshipUtility.ArriveNewMap): one player's game ran an extra
 // tick, the clocks split by one and the session froze (host at 1244, guest at 1243).
 static int depth;
 static bool Prefix(out bool __state) {
  __state = false;
  if (!Session.InCoopSession) return true;
  if (!Session.InSimulation) { Session.NoteStrayTick(); return false; }
  if (depth > 0) { Session.NoteStrayTick(); return false; }
  depth++;
  __state = true;
  return true;
 }
 static void Finalizer(bool __state) { if (__state) depth--; }
}
}
