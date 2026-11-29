using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// Rerolling the map of a world tile, synchronized for every player, with a preview (<see cref="TilePreview"/>).
///
/// The game seeds a new map with HashCombineInt(world seed, tile) in MapGenerator.GenerateMap; every
/// generation step derives its own seed from that one. RimCoop mixes a per-tile reroll number into it
/// (<see cref="RerolledMapSeeds"/>, saved with the world): number 0 is the game's own map, every reroll
/// gives a different one. A selected tile without a map gets a "Tile map" button among the world map buttons that opens
/// the preview window: the player browses variants on their own computer (nothing changes) and picks one;
/// the pick is a command, so the number changes for every player at the same tick and a map generated
/// there later is the same everywhere. Without a co-op session it applies at once.
/// Pocket maps (Anomaly) and tiles that already have a map are left alone.
/// </summary>
[StaticConstructorOnStartup]
internal static class MapReroll {
 const string Kind = "coop.mapreroll";
 static Texture2D? icon;   // loaded on first draw (main thread); Adjust may run on a preview thread

 internal static void Register() => ModSupport.Register(Kind, Apply);

 /// <summary>A tile got a new variant (on every peer, inside the shared simulation).</summary>
 internal static event System.Action<PlanetTile, int>? Changed;

 internal static string Key(PlanetTile tile) => (tile.Layer?.LayerID ?? 0) + ":" + tile.tileId;

 internal static bool HasMap(PlanetTile tile) => Find.WorldObjects.MapParentAt(tile) is MapParent p && p.HasMap;

 /// <summary>The seed the game computed, changed for a rerolled tile (called from the transpiled GenerateMap).</summary>
 public static int Adjust(int seed, MapParent? parent, bool pocketMap) {
  if (parent == null || pocketMap) return seed;
  return Mix(seed, RerolledMapSeeds.Get()?.Count(parent.Tile) ?? 0);
 }

 /// <summary>The map seed for reroll number <paramref name="n"/> (0: the game's own).</summary>
 internal static int Mix(int seed, int n) => n == 0 ? seed : Gen.HashCombineInt(seed, 0x52434F00 + n);

 internal const int MaxVariant = 9999;

 // ---- the button ----

 /// <summary>The "Tile map" button among the world map buttons of a selected tile without a map (with
 /// "Jump to", "Send caravan"): the game's own map icon, the picked variant in the label.</summary>
 internal static IEnumerable<Gizmo> Gizmos() {
  if (Current.ProgramState != ProgramState.Playing || Find.WorldSelector.NumSelectedObjects > 0) yield break;
  var tile = Find.WorldSelector.SelectedTile;
  if (!tile.Valid || HasMap(tile) || Find.WorldGrid[tile] == null) yield break;
  int n = RerolledMapSeeds.Get()?.Count(tile) ?? 0;
  icon ??= ContentFinder<Texture2D>.Get("UI/Commands/ShowMap");
  yield return new Command_Action {
   defaultLabel = n == 0 ? CoopUi.T("MapPreview.Button") : CoopUi.T("MapPreview.ButtonVariant", n),
   defaultDesc = n == 0 ? CoopUi.T("MapReroll.Tip") : CoopUi.T("MapReroll.TipRerolled", n),
   icon = icon,
   action = () => OpenPreview(tile),
  };
 }

 /// <summary>Opens the preview window (only this player's interface: RimCoop's gizmo capture presses window-only buttons locally).</summary>
 internal static void OpenPreview(PlanetTile tile) {
  if (!tile.Valid || Find.WorldGrid == null || tile.tileId >= Find.WorldGrid.TilesCount) return;
  Find.WindowStack.TryRemove(typeof(TilePreviewWindow), doCloseSound: false);
  Find.WindowStack.Add(new TilePreviewWindow(tile));
 }

 /// <summary>The player picks variant <paramref name="n"/> for the tile (0: the original map).</summary>
 internal static void Send(PlanetTile tile, int n) {
  Log.Message("[RimCoop] Map variant " + n + " picked for tile " + tile + ".");
  if (!Session.LockstepInputActive) { Change(tile, n, true); return; }
  ModSupport.Submit(Kind, null, Key(tile), z: n);
 }

 static string? Apply(Intent c) {
  var p = c.Option.Split(':');
  if (p.Length != 2 || !int.TryParse(p[0], out int layer) || !int.TryParse(p[1], out int id) || c.Z < 0 || c.Z > MaxVariant) return "Invalid command";
  var tile = new PlanetTile(id, layer);
  if (!tile.Valid || tile.Layer == null) return "Invalid tile";
  return Change(tile, c.Z, Session.IsLocalScope(c.Scope));
 }

 static string? Change(PlanetTile tile, int n, bool tell) {
  if (HasMap(tile)) return "This tile already has a map";
  var store = RerolledMapSeeds.Get();
  if (store == null) return "Invalid tile";
  store.Set(tile, n);
  try { Changed?.Invoke(tile, n); } catch (System.Exception e) { Log.Warning("[RimCoop] Map reroll listener failed: " + e.Message); }
  if (tell) Messages.Message(n == 0 ? CoopUi.T("MapReroll.DoneReset") : CoopUi.T("MapReroll.Done", n), new GlobalTargetInfo(tile), MessageTypeDefOf.NeutralEvent, false);
  return null;
 }
}

/// <summary>Reroll numbers per tile ("layer:tile" → number), saved with the world.</summary>
public sealed class RerolledMapSeeds : WorldComponent {
 Dictionary<string, int> rerolls = new Dictionary<string, int>();

 public RerolledMapSeeds(World world) : base(world) { }

 internal static RerolledMapSeeds? Get() => Find.World?.GetComponent<RerolledMapSeeds>();

 internal int Count(PlanetTile tile) => rerolls.TryGetValue(MapReroll.Key(tile), out int n) ? n : 0;
 internal void Set(PlanetTile tile, int n) { if (n == 0) rerolls.Remove(MapReroll.Key(tile)); else rerolls[MapReroll.Key(tile)] = n; }

 public override void ExposeData() {
  base.ExposeData();
  Scribe_Collections.Look(ref rerolls, "rerolls", LookMode.Value, LookMode.Value);
  if (Scribe.mode == LoadSaveMode.PostLoadInit && rerolls == null) rerolls = new Dictionary<string, int>();
 }
}

/// <summary>Before GenerateMap sets Rand.Seed from the map seed, the seed passes through MapReroll.Adjust.</summary>
[HarmonyPatch(typeof(MapGenerator), nameof(MapGenerator.GenerateMap))]
static class MapRerollSeedPatch {
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod) {
  var list = instructions.ToList();
  var setSeed = AccessTools.PropertySetter(typeof(Rand), nameof(Rand.Seed));
  var ps = __originalMethod.GetParameters();
  int parentArg = System.Array.FindIndex(ps, p => typeof(MapParent).IsAssignableFrom(p.ParameterType));
  int pocketArg = System.Array.FindIndex(ps, p => p.ParameterType == typeof(bool) && p.Name.ToLowerInvariant().Contains("pocket"));
  bool done = false;
  for (int i = 1; i < list.Count; i++) {
   if (done || !list[i].Calls(setSeed) || !list[i - 1].IsLdloc()) continue;
   var load = list[i - 1];
   var store = LocalStore(load);
   if (store == null || parentArg < 0) break;
   var inject = new List<CodeInstruction> {
    new CodeInstruction(load.opcode, load.operand),
    CodeInstruction.LoadArgument(parentArg),
    pocketArg >= 0 ? CodeInstruction.LoadArgument(pocketArg) : new CodeInstruction(OpCodes.Ldc_I4_0),
    new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(MapReroll), nameof(MapReroll.Adjust))),
    store,
   };
   inject[0].labels.AddRange(load.labels); load.labels.Clear();
   list.InsertRange(i - 1, inject);
   done = true;
  }
  if (!done) Log.Warning("[RimCoop] Map reroll: MapGenerator.GenerateMap has changed; rerolled tiles keep the game's map.");
  return list;
 }

 static CodeInstruction? LocalStore(CodeInstruction load) {
  if (load.opcode == OpCodes.Ldloc_0) return new CodeInstruction(OpCodes.Stloc_0);
  if (load.opcode == OpCodes.Ldloc_1) return new CodeInstruction(OpCodes.Stloc_1);
  if (load.opcode == OpCodes.Ldloc_2) return new CodeInstruction(OpCodes.Stloc_2);
  if (load.opcode == OpCodes.Ldloc_3) return new CodeInstruction(OpCodes.Stloc_3);
  if (load.opcode == OpCodes.Ldloc_S) return new CodeInstruction(OpCodes.Stloc_S, load.operand);
  if (load.opcode == OpCodes.Ldloc) return new CodeInstruction(OpCodes.Stloc, load.operand);
  return null;
 }
}

[HarmonyPatch(typeof(WorldGrid), nameof(WorldGrid.GetGizmos))]
static class MapRerollButtonPatch {
 static IEnumerable<Gizmo> Postfix(IEnumerable<Gizmo> __result) {
  foreach (var g in __result) yield return g;
  foreach (var g in MapReroll.Gizmos()) yield return g;
 }
}
}
