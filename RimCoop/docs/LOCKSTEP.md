# Lockstep architecture

Status: implemented in the mod. Protocol: **30**.

## Why

The v0.14 build is host-authoritative: the host applies orders, streams a schematic map and
pawn snapshots, while the guest loads the same save and keeps simulating on its own. The two
`Verse.Game` instances diverge; `SyncDigest` only reports the drift. A finished co-op mod
needs one shared simulation.

## Model

All peers run the same deterministic simulation, tick by tick. The host owns the clock and
the command order; peers never apply a player order on their own initiative.

```
host                                          guest
 |-- Step{batch, fromTick, ticks, cmds[]} --->|
 |   apply cmds, simulate N ticks             |   apply cmds, simulate N ticks
 |<------------- StepReady{tick} -------------|
 |-- Step ... ------------------------------->|
```

A batch is the only way the clock advances. A guest that has not received a batch does not
simulate. The host stops issuing batches when a guest falls too far behind (backpressure),
so the simulation pauses for everyone instead of desynchronizing.

## Messages (protocol 28)

| Kind          | Direction | Payload                                                     |
|---------------|-----------|-------------------------------------------------------------|
| `Step`        | host→peer | `int batchId, int fromTick, short ticks, Intent[] commands` |
| `StepReady`   | peer→host | `int tick` (last simulated tick)                            |
| `RandSync`    | host→peer | `uint seed, uint iterations, int tick`                      |
| `Desync`      | peer→host | `int tick, string digest`                                   |
| `LockState`   | host→peer | `byte state` (running/paused/resync), `string reason`       |

Existing `Command` frames still carry player input to the host. The host validates them
with `AuthorityPolicy`, assigns a global order, and includes them in the next `Step`.
`Snapshot` / map deltas remain available for the pre-load lobby and diagnostics, but they
no longer drive the guest's native game.

## Command decisions

- The host decides *when* a command executes: it is queued and placed into the next batch.
  A command received mid-batch executes one batch later.
- The batch order is the execution order on every peer. There is no per-peer ordering.
- Simulation actions (draft, move, attack, build, designations, zones, bills, policies,
  research, care) are executed by all peers. UI-only requests (`Info`, map selection in
  `World`) stay host-only and are answered out of band.
- Permission checks happen once, on the host, when the command enters the queue.

## Clock

- `ticks` per batch is bounded (`1..64`); the host chooses the rate from the game speed.
- The host keeps at most `Window` ticks between its own tick and the slowest acknowledged
  peer. Beyond that it stops issuing batches until acks arrive. The window is sized in time
  (`LatencyAdapt.cs`): about twice the slowest guest's measured step round trip plus 0.25 s,
  between 1 and 6 s, converted to ticks at the current speed (at least 120, at most 3600 so
  that digest checks still find the host's digest).
- A guest does not run a batch the moment it arrives: it keeps a small buffer (0.06–0.6 s,
  from how uneven the arrivals are) and plays it at the measured arrival rate, faster when the
  buffer grows and slower when it runs low. A new batch must follow the last buffered one.
- A guest that is `ResyncLag` ticks behind, or fails to ack within a timeout, is asked to
  reload.
- `Step.fromTick` must equal the tick after the receiver's last buffered step. A mismatch is a desync, not a
  recoverable state: the guest requests a resync.

## RNG

`Verse.Rand` is a counter stream: `seed` plus `iterations`, with a compressed state
(`seed | iterations << 32`). It is **not** part of the save file. After a checkpoint load
the host sends `RandSync` with its current compressed state and the checkpoint tick; the
guest writes `seed` and `iterations` through reflection before the first batch. From then
on both streams advance identically because both execute the same calls in the same order.

Per-object `randomKey` values are already saved with the game, so objects stay stable.

## Join / resync

1. Host enters `LockState.paused`, stops issuing batches.
2. Host captures a checkpoint **while paused** and records `tick`.
3. Host sends `GameStateBegin/Chunk/End`, then `RandSync{seed, iterations, tick}`.
4. Guest loads the save, applies the RNG state, replies `StepReady{tick}`.
5. Host verifies the tick, sets `LockState.running`, and resumes batches from that tick.

Existing peers are paused for the duration (a join is a short freeze, like an autosave).

## Desync detection

Every `DigestInterval` ticks (60 by default) each peer computes a digest of the
simulation-relevant state and sends `Desync{tick, digest}`. The host compares it with its
own value for that tick and logs `[RimCoop] DESYNC at tick …`. On mismatch the session is
paused and flagged; recovery is a full resync (reload from the host).

Digest v1 covers: tick, ordered pawn id/position/job/health/flags, per-map thing counts,
and the RNG state. It will be extended as coverage grows (inventories, needs, world
objects).

## Silent repair (protocol 70)

A digest mismatch first goes to `DesyncClass`. When only research, storage/bill/policy settings, filth,
designations, or the cells of existing zones and areas differ, the host reads its values at the current
batch boundary and sends them to that guest as `Repair`; the guest applies them before the same batch,
without a pause. Five matching digests confirm it. A second mismatch before that, a refusal by the guest,
a fourth repair within 300 s, or anything else in the difference leads to the usual resync. The digest
compares things and zones by count only, so a confirmed repair proves less than a reload does; the repair
therefore sends the whole content of each differing kind. Host setting `silentRepair`, on by default.
Every event is written to `Desync stats.tsv` in the log folder.

## Tick control

`TickManager.TickManagerUpdate` is patched: when a session is active the native update is
skipped and `Session` drives `TickManager.DoSingleTick()` itself, only for authorized
ticks. This keeps the UI, rendering and input running while the simulation advances at the
host's pace.

Autosave runs on the host only; the guest's autosave is suppressed.

## Remaining determinism risks

- Floating point is deterministic for the same binary and order, so identical builds are
  required (already enforced by the content fingerprint).
- Some third-party mods use wall-clock time or `System.Random`; such mods are out of scope
  and must be declared unsupported.
- Any code that iterates a `HashSet`/`Dictionary` whose insertion order differs between
  peers can diverge. The digest is the safety net; desync reports identify the tick.

## Validation

- Unit tests for batch framing, ordering, window/backpressure, tick mismatch and digest.
- QA harness: two game processes load one save, exchange batches, and compare digests for
  several thousand ticks.
- Manual LAN session with building, combat and a save/load cycle.

## Current status (implementation)

Implemented:

- Protocol 28 messages and codecs (`RimCoop.Core/Lockstep.cs`).
- Host clock with backpressure window and per-peer acknowledgements.
- Client clock that only accepts a batch starting at its own tick.
- Tick gating via `LockstepTickPatch`; the session drives `DoSingleTick`.
- Host and guest input both captured into the batch queue.
- `Rand` seed/iteration sync message and a 60-tick digest report.
- QA probes `-rimcoopautohost` / `-rimcoopautoclient=host:port:code`.
- 12 unit tests in `tests/RimCoop.LockstepTests`.

Verified: single host runs at ~60 ticks/s under lockstep control; a second game process
connects, receives the checkpoint, switches to the Play scene, loads it, answers `StepReady`
and ticks in lockstep with the host. Desync reporting fires.

Open issue: the checkpoint save carries fewer `Filth` objects than the host's live map
(host `Filth_RubbleRock=3730`, client `2637`; all other defs identical). The two states
therefore consume `Rand` at slightly different rates and diverge. Next: reconcile the filth
layer after load (or find why the save drops it), then require matching digests for
thousands of ticks before enabling gameplay.


## Round 2 result

- The checkpoint loses `Filth`; a `FilthSync` snapshot now rebuilds the host's live filth
  layer on the joining peer (verified: identical thing composition, 4969 filth objects).
- `Rand` state travels in every `Step` and is applied before commands/ticks, which removes
  the large UI-driven drift (thousands of draws -> about ten).
- Remaining: pawn-state digests diverge ~170 ticks after the clock resumes even though the
  thing counts match. Next step is a finer per-tick pawn hash (position/job/health/flags)
  to identify the first differing pawn and subsystem.


## Round 3 result

Per-tick pawn tracing (`-rimcooppawntrace`) shows the first difference at tick 619, three
ticks after the resume at 616: two wandering pawns advance one tick later on the client and
re-converge at 623. The clock and the game tick agree (`AlignHostTick` never fires), so this
is a one-tick difference in restored job/path progress, not a tick number mismatch. The
aggregate digest first differs at 840.

Next: trace `CurJob.targetA`, `pather.Destination`, `pather.nextCell`, the job queue,
`TicksAbs` and `gameStartAbsTick` over ticks 616-623 to find which saved field is restored
one tick differently (likely `pather` or the `MapPreTick`/`TickManager` order after forcing
`ticksGameInt`).


## Round 4 result

Tick bases match (`TicksAbs` and `gameStartAbsTick` equal). Idle pawns show a cosmetic
`pather.Destination = 0,0` after load. The first real difference at tick 884 is a *moving*
pawn (45898): host `20,217` vs client `19,218`, with the same destination (`23,216`) and the
same path state flags — the path progress is one cell behind. `Pawn_PathFollower.ExposeData`
saves `nextCell`, `nextCellCostLeft/Total`, `lastMovedTick` and `curPath`, so the next step is
to trace exactly those fields on ticks 883-886 and align the first `PatherTick` after load.


## Round 5 result — root cause of the one-tick lag

`Pawn_PathFollower.ExposeData` saves `moving`, `nextCell`, `nextCellCostLeft/Total`,
`lastMovedTick`, `destination` but **not `curPath`**. After a load every moving pawn has
`curPath == null`, so the first `PatherTick` returns at `if (moving && curPath == null)
return;`: the pawn loses one tick and then asks for a new path. Traces confirm it: the host
decrements `nextCellCostLeft` and enters the next cell while the client keeps `nl` unchanged
and `lastMovedTick` one tick behind.

Fix direction: a `PatherSync` message carrying the remaining path (`PeekNextCells`), or
forcing a deterministic repath on both peers at checkpoint time. The former is exact and
does not depend on the async pathfinder.


## Round 6 result

`PatherSync` (protocol 30) ships the remaining `curPath` nodes plus `nextCell`,
`nextCellCostLeft/Total` and `lastMovedTick`; the client rebuilds a `PawnPath` and installs
it before the first batch (verified: 26/26 paths restored, moving-pawn lag gone).

The first real difference moved to tick 712 and changed nature: a pawn starting `GotoWander`
picks a different target (`244,144` vs `246,138`) while position, job, path costs and
`lastMovedTick` match. Next: trace `CurJob.startTick`, `mindState.lastJobEndTick`,
`mindState.nextMoveOrderIsWait` and the Rand state before/after `DoSingleTick` to separate an
in-tick RNG difference from hidden state.


## Round 7 result — order-dependent AI picks

The first real difference is now a wander *target* (`WanderUtility.GetColonyWanderRoot`),
chosen with `RandomElement()`/`Shuffle()` over `listerBuildings.allBuildingsColonist` and
`FreeColonistsSpawned`. After a save/load these collections are rebuilt in a different order
than the host's live ones, so identical `Rand` picks different entries. `AllPawnsSpawned` is
a read-only view over the private `MapPawns.pawnsSpawned`; `FreeColonistsSpawned` is computed.
Next: normalise the private backing lists by `thingIDNumber` on both peers at resume, then
extend to other collections used by `RandomElement`/`Shuffle`.


## Round 8 result — every peer continues from the same checkpoint

The QA Rand call-site tracer (`-rimcooprandcalls`) wraps `MurmurHash.GetInt`, keeps only calls
that actually advanced `Rand.iterations` outside a `Rand.PushState` block, and records the first
frames outside `Verse.Rand`. On the first resumed tick the host consumed 60-80 draws while the
client consumed about 45:

- the host's steam geysers were mid-spray, the client's were rebuilt with default timers
  (`IntermittentSteamSprayer` has no `ExposeData`);
- `FleckMaker`/`FleckStatic` and `EffecterMaintainer` drew on the simulation stream, and active
  effecters are not saved;
- a temperature checksum over 8,928 sampled cells showed the host at 60,972.8 and the client at
  60,521.8: room temperatures, rooms/regions and the `SteadyEnvironmentEffects.cycleIndex` cursor
  are rebuilt by the loader rather than restored from the save.

The join flow therefore now reloads the captured checkpoint on the host as well:

1. Pause the clock and capture the save (as before).
2. The host reloads exactly those bytes through `GameDataSaveLoader.LoadGame`.
3. Once the host is back in Play, the same bytes are streamed to every guest (including
   already-connected ones), so all peers start from an identically reconstructed game.
4. `FilthSync`/`PatherSync` are skipped on this path: both peers get exactly what the save
   rebuilds. `Rand` is still sent after the load, and each batch also carries its own state.

Supporting changes:

- `VisualRandIsolation` pushes/pops a `Rand` state around flecks, motes, effecters, footprints,
  ripples and lava/fish overlays, so visual-only draws cannot shift the shared stream.
- `NormalizeTransients` resets the steady-effects cursor and the steam-sprayer phases on both
  peers, because those cursors are not persisted.
- A digest mismatch now schedules a full resync: the host pauses, captures a fresh checkpoint,
  reloads it, and restarts every guest from it (`Resync scheduled ...`).

Verified with two game processes (QA build):

- 0 DESYNC over 2,585 ticks while the guest issued draft/release orders; both peers applied them
  at ticks 805 and 985.
- Temperature checksums identical at resume: 126,239.7 over 8,928 samples on both peers.
- Rand call sequences for the first five resumed ticks identical, including call sites.
- 0 DESYNC over the preceding 1,834-tick run.
- Final long run: 0 DESYNC over 5,032 ticks after the resume at tick 767 (both peers ended at
  tick 5799), covering weather and storyteller activity.
- Forced-desync test: a wrong digest at tick 1140 triggered a resync; the host restarted at
  tick 1143 and the guest came up at the same tick (its clock is anchored to the tick stored in
  the loaded save, not to a possibly later `RandSync`). Both peers then ran to tick 3240, 2,097
  ticks after the resync, without another DESYNC.
- Guest command sequence (`-rimcoopautocommands`): draft, move, designate mine, build a granite
  wall and release all applied at the same tick on both peers (620, 680, 739, 800, 889), each
  reported `ok`; the wall blueprint appeared in the map, and the run continued for 1,852 ticks
  without DESYNC.
- Rejoin test: the guest was dropped at tick 939, a fresh guest connected, the host captured a
  new checkpoint and restarted at tick 2268; both peers ran to tick 2893 without DESYNC.
