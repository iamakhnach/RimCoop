#if RIMCOOP_QA
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// QA leak detector. In lockstep only the shared simulation may change simulation state. This counts
/// calls, made outside a tick while a session runs, to methods that read or write state the simulation
/// depends on (paths, reachability, regions, reservations, jobs, unique ID counters). Every 5 s of real
/// time a peer that made such calls logs "[RimCoop QA UILEAK HOST|CLIENT] tick=… Type.Method=count …".
/// A call listed here is not necessarily a desync, but a desync caused by player UI must go through one.
/// </summary>
[HarmonyPatch]
static class UiLeakProbe {
 static readonly (string type, string[] methods)[] Watched = {
  ("Verse.PathFinder", new[] { "FindPathNow", "CreateRequest", "PushRequest", "PathFinderTick" }),
  ("Verse.PathFinderMapData", new[] { "GatherData" }),
  ("Verse.Reachability", new[] { "CanReach", "CanReachNonLocal", "ClearCache", "ClearCacheFor" }),
  ("Verse.RegionAndRoomUpdater", new[] { "TryRebuildDirtyRegionsAndRooms" }),
  ("Verse.RegionDirtyer", new[] { "Notify_WalkabilityChanged", "Notify_ThingAffectingRegionsSpawned", "Notify_ThingAffectingRegionsDespawned", "SetAllDirty" }),
  ("Verse.AI.ReservationManager", new[] { "Reserve", "Release", "ReleaseAllForTarget", "ReleaseAllClaimedBy" }),
  ("Verse.AI.Pawn_JobTracker", new[] { "StartJob", "EndCurrentJob", "TryTakeOrderedJob", "StopAll" }),
  ("Verse.AI.Pawn_PathFollower", new[] { "StartPath", "StopDead" }),
  ("RimWorld.UniqueIDsManager", null!),
 };
 static readonly Dictionary<string, int> counts = new Dictionary<string, int>();
 static float nextReport;

 static IEnumerable<MethodBase> TargetMethods() {
  foreach (var (typeName, names) in Watched) {
   var type = AccessTools.TypeByName(typeName);
   if (type == null) continue;
   foreach (var m in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)) {
    if (m.IsAbstract || m.ContainsGenericParameters || m.GetMethodBody() == null || m.IsSpecialName) continue;
    bool wanted = names == null ? m.Name.StartsWith("GetNext", StringComparison.Ordinal) : names.Contains(m.Name);
    if (wanted) yield return m;
   }
  }
 }

 static void Prefix(MethodBase __originalMethod) {
  if (!Session.LockstepActive || Session.InSimulation || Current.ProgramState != ProgramState.Playing) return;
  if (LongEventHandler.AnyEventNowOrWaiting || Scribe.mode != LoadSaveMode.Inactive) return;
  string key = __originalMethod.DeclaringType!.Name + "." + __originalMethod.Name;
  counts.TryGetValue(key, out int n);
  counts[key] = n + 1;
 }

 internal static void Report() {
  float now = Time.realtimeSinceStartup;
  if (now < nextReport) return;
  nextReport = now + 5f;
  if (counts.Count == 0 || Current.Game == null) return;
  Log.Message("[RimCoop QA UILEAK " + (Session.Hosting ? "HOST" : "CLIENT") + "] tick=" + Find.TickManager.TicksGame + " "
   + string.Join(" ", counts.OrderBy(e => e.Key).Select(e => e.Key + "=" + e.Value)));
  counts.Clear();
 }
}
}
#endif
