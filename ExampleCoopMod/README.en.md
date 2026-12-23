# Making your mod work in co-op

[Русский](README.md)

A small mod that works in co-op: the "co-op example" tab in the bottom bar, all code in
[`src/CoopExample.cs`](src/CoopExample.cs). It uses only the public
[Multiplayer API](https://github.com/rwmt/MultiplayerAPI) (NuGet `RimWorld.MultiplayerAPI` 0.6.0), so the same code is
meant for RimCoop (with RimCoop Connector) and for the Multiplayer mod. Without them `MP.enabled` is `false` and the mod
behaves as an ordinary single-player mod.

## How co-op works

Every player runs their own copy of the game, and all copies compute the same thing. Only the players' actions travel
over the network. So anything that changes the game must happen for everyone, on the same tick, with the same data.
What a player only sees (windows, scrolling, selection, camera) stays theirs.

## Rules

1. **Register once at startup:** `MP.RegisterAll()` in a `[StaticConstructorOnStartup]`.
2. **A button never changes the game itself.** It calls a `[SyncMethod]`. The window only reads and calls.
3. **Pass what depends on the player as arguments:** map, picked cell, selected things. Do not ask for camera, mouse or
   selection inside the call (or declare it with `SyncContext`).
4. **Randomness only through `Rand`.** `System.Random`, `UnityEngine.Random`, `DateTime.Now`,
   `Time.realtimeSinceStartup`, threads and hash-order iteration differ between computers.
5. **Keep shared state in the game** (`GameComponent`, `MapComponent`, `ThingComp`) and save it in `ExposeData`. A static
   field never reaches a player who joins later.
6. **Fields a slider or checkbox writes:** `MP.RegisterSyncField`, then `MP.WatchBegin()`, `MP.Watch(...)`, draw,
   `MP.WatchEnd()`.
7. **Your own class as an argument:** a `[SyncWorker]` method, `ISyncSimple` (all fields) or `ISynchronizable`.
8. **A dialog with choices:** mark the method that opens the `Dialog_NodeTree` with `[SyncDialogNodeTree]`.
9. **A shared window** (deal, vote, ritual set-up): a session (`ExposableSession` or `SemiPersistentSession`). Everyone
   holds the session, each player has their own window. While `IsCurrentlyPausing` is `true` the game stands still. Open
   the window from `GetBlockingWindowOptions`. Create sessions only in synchronized methods and only when
   `MP.IsInMultiplayer`.
10. **A letter with a time limit:** `MP.RegisterDefaultLetterChoice`, or it has no default answer.
11. **A thing filter in your window:** wrap the drawing in `MP.SetThingFilterContext(context)` and
    `MP.SetThingFilterContext(null)`, where `context` derives from `ThingFilterContext`.
12. **Counts in your session's trade or cargo list:** implement `ISessionWithTransferables` and draw the list between
    `MP.SetCurrentSessionWithTransferables(session)` and `...(null)` in `try/finally`.
13. **Messages and sounds** only for the player who acted: `MP.IsExecutingSyncCommandIssuedBySelf`.
14. **Never branch game logic on** `MP.PlayerName`, `MP.IsHosting`, per-computer mod settings or the language. Settings
    that affect the game must match for everyone (RimCoop compares them at join).

`ref` parameters travel by value, `out` parameters are not sent, and nothing returns to the caller. A synchronized method
runs later in co-op, so do not expect its result on the next line.

## Where RimCoop differs from the Multiplayer mod

- `MP.GetPlayers()` gives ids and names. Other players' selection is empty and `CurrentMap` is this computer's map, so do
  not use them in game logic.
- There is one clock: a pausing session or `[PauseLock]` on any map stops the whole game.
- The public API is supported. Mods that reflect into the Multiplayer mod's internal classes (`Multiplayer.Client...`)
  will not find them here.

## Build

```bash
dotnet build -c Release ExampleCoopMod/src/CoopExample.csproj
```

The built mod is `ExampleCoopMod/Mod`: copy that folder into the game's `Mods`. `0MultiplayerAPI.dll` is shipped in
`Assemblies` with the mod (MIT), as mods for the Multiplayer mod do.

## Testing

Start a two-player game, press every button as host and as guest, and check that the result is the same and RimCoop
reports no desync. Also: a guest who joins while the vote is open sees it.
