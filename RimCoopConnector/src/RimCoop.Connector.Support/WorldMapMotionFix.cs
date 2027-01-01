using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// World Map in Motion keeps the trips of visitors who left the colony, and lets a caravan meet them. Its world map
/// drawing removes finished trips once a real second, so only on the computers that look at the map. In co-op the
/// list is cleaned by the shared tick alone.
/// </summary>
[ForMod(WorldMapMotionTrips.PackageId)]
[HarmonyPatch]
static class WorldMapMotionTrips {
 internal const string PackageId = "choco.worldmapinmotion";

 static bool Prepare() => TargetMethod() != null;
 static MethodBase TargetMethod() => AccessTools.Method("WorldMapLife.WMLTrips:Cleanup");

 static bool Prefix() => !Session.LockstepControllingClock || Session.InSimulation;
}

/// <summary>
/// The check for a meeting runs when a caravan steps to the next tile, but it looked at this player's own windows
/// and at the route caches that this player's world map had filled (a route's length depends on the season it was
/// found in). In co-op it asks the colony's decisions instead of the windows, and keeps routes of its own.
/// </summary>
[ForMod(WorldMapMotionTrips.PackageId)]
[HarmonyPatch]
static class WorldMapMotionMeeting {
 static bool Prepare() => TargetMethod() != null && Routes != null;
 static MethodBase TargetMethod() => AccessTools.Method("WorldMapLife.WMLMeet:Check");

 static Type? Routes => AccessTools.TypeByName("WorldMapLife.WMLRoutes");

 /// <summary>One of the mod's route caches: what the shared simulation found and what the screen found.</summary>
 sealed class Cache {
  readonly IDictionary live;
  readonly Dictionary<object, object?> shared = new Dictionary<object, object?>();
  readonly Dictionary<object, object?> local = new Dictionary<object, object?>();
  public Cache(string field) => live = (IDictionary)AccessTools.Field(Routes, field).GetValue(null);
  static void Move(IDictionary from, Dictionary<object, object?> to) { to.Clear(); foreach (DictionaryEntry e in from) to[e.Key] = e.Value; }
  void Fill(Dictionary<object, object?> from) { live.Clear(); foreach (var e in from) live[e.Key] = e.Value; }
  public void Enter(bool newWorld) { Move(live, local); if (newWorld) shared.Clear(); Fill(shared); }
  public void Leave() { Move(live, shared); Fill(local); }
 }

 sealed class State {
  public object? World, Layer;
  public int RoadsVersion;
 }

 static Cache[]? caches;
 static object? sharedWorld;

 static FieldInfo Field(string name) => AccessTools.Field(Routes, name);

 static void Prefix(out object? __state) {
  __state = null;
  if (!Session.LockstepControllingClock || Find.World == null) return;
  caches ??= new[] { new Cache("pathCache"), new Cache("costCache"), new Cache("pathVersion") };
  bool newWorld = !ReferenceEquals(sharedWorld, Find.World);
  sharedWorld = Find.World;
  var state = new State { World = Field("cacheWorld").GetValue(null), Layer = Field("townsLayer").GetValue(null), RoadsVersion = (int)Field("roadsVersion").GetValue(null) };
  foreach (var cache in caches) cache.Enter(newWorld);
  // The mod empties its caches when the world or the layer is new to it; the shared routes must survive that.
  Field("cacheWorld").SetValue(null, Find.World);
  Field("townsLayer").SetValue(null, Find.WorldGrid.Surface);
  Field("roadsVersion").SetValue(null, 0);
  Forget();
  __state = state;
 }

 static void Finalizer(object? __state) {
  if (__state is not State state || caches == null) return;
  foreach (var cache in caches) cache.Leave();
  Field("cacheWorld").SetValue(null, state.World);
  Field("townsLayer").SetValue(null, state.Layer);
  Field("roadsVersion").SetValue(null, state.RoadsVersion);
  Forget();
 }

 /// <summary>The town list of this frame and the chosen destinations are picked anew.</summary>
 static void Forget() {
  Field("townsFrame").SetValue(null, -1);
  var plans = (Array)Field("plans").GetValue(null);
  Array.Clear(plans, 0, plans.Length);
 }

 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
  var waiting = AccessTools.Method(typeof(WorldMapMotionMeeting), nameof(Waiting));
  int replaced = 0;
  foreach (var code in instructions) {
   if (code.operand is MethodInfo { Name: "WindowOfType" } m && m.DeclaringType == typeof(WindowStack)) {
    code.opcode = OpCodes.Call;
    code.operand = waiting;
    replaced++;
   }
   yield return code;
  }
  if (replaced != 1) Log.Warning("[RimCoopConnector] World Map in Motion: the meeting check has changed, replaced " + replaced);
 }

 /// <summary>Is a meeting still waiting for an answer: the same for every player.</summary>
 static Dialog_NodeTreeWithFactionInfo? Waiting(WindowStack stack) =>
  Session.LockstepControllingClock
   ? Decisions.PendingList.Select(p => p.Window).OfType<Dialog_NodeTreeWithFactionInfo>().FirstOrDefault()
   : stack.WindowOfType<Dialog_NodeTreeWithFactionInfo>();
}
}
