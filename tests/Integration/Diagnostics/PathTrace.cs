#if RIMCOOP_QA
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Verse;
using Verse.AI;

namespace RimCoop {
/// <summary>
/// -rimcooppathtrace: every path the shared simulation receives is logged on host and guest as
/// "[RimCoop QA PATH HOST|CLIENT] tick=… pawn=… from=x,z to=x,z mode=… created=… found=… nodes=… hash=…".
/// Comparing both logs for a pawn shows whether the same request produced a different path (the path
/// finder is not deterministic) or the requests already differed (the pawn's state diverged earlier).
/// </summary>
static class PathTrace {
 internal static readonly bool on = GenCommandLine.CommandLineArgPassed("rimcooppathtrace");
 internal static readonly AccessTools.FieldRef<PathRequest, Pawn> pawnRef = AccessTools.FieldRefAccess<PathRequest, Pawn>("pawn");
 internal static readonly AccessTools.FieldRef<PathRequest, IntVec3> startRef = AccessTools.FieldRefAccess<PathRequest, IntVec3>("start");
 internal static readonly AccessTools.FieldRef<PathRequest, LocalTargetInfo> destRef = AccessTools.FieldRefAccess<PathRequest, LocalTargetInfo>("dest");
 internal static readonly AccessTools.FieldRef<PathRequest, PathEndMode> modeRef = AccessTools.FieldRefAccess<PathRequest, PathEndMode>("endMode");
 internal static readonly AccessTools.FieldRef<PathRequest, int> createdRef = AccessTools.FieldRefAccess<PathRequest, int>("tickCreated");
 static readonly AccessTools.FieldRef<PawnPath, List<IntVec3>> nodesRef = AccessTools.FieldRefAccess<PawnPath, List<IntVec3>>("nodes");

 static string Hash(PawnPath? path, out int count) {
  count = 0;
  if (path == null || !path.Found) return "-";
  var nodes = nodesRef(path);
  if (nodes == null) return "-";
  count = nodes.Count;
  unchecked {
   uint h = 2166136261;
   foreach (var c in nodes) { h = (h ^ (uint)c.x) * 16777619; h = (h ^ (uint)c.z) * 16777619; }
   return h.ToString("X8");
  }
 }

 internal static void Write(string pawn, string from, string to, string mode, int created, PawnPath? path, string kind) {
  if (int.TryParse(pawn, out int id) && !QaScenarios.TracePawn(id)) return;
  string hash = Hash(path, out int nodes);
  Log.Message("[RimCoop QA PATH " + (Session.Hosting ? "HOST" : "CLIENT") + "] tick=" + Find.TickManager.TicksGame + " pawn=" + pawn
   + " from=" + from + " to=" + to + " mode=" + mode + " created=" + created + " " + kind + " found=" + (path != null && path.Found ? 1 : 0)
   + " nodes=" + nodes + " hash=" + hash);
 }
}

[HarmonyPatch(typeof(PathRequest), "Resolve")]
static class PathTraceAsync {
 static void Prefix(PathRequest __instance, PawnPath p) {
  if (!PathTrace.on || !Session.InSimulation || __instance == null) return;
  var dest = PathTrace.destRef(__instance);
  var pawn = PathTrace.pawnRef(__instance);
  PathTrace.Write(pawn?.thingIDNumber.ToString() ?? "-", PathTrace.startRef(__instance).x + "," + PathTrace.startRef(__instance).z,
   dest.Cell.x + "," + dest.Cell.z, PathTrace.modeRef(__instance).ToString(), PathTrace.createdRef(__instance), p, "async");
 }
}

[HarmonyPatch]
static class PathTraceSync {
 static IEnumerable<MethodBase> TargetMethods() {
  foreach (var m in typeof(PathFinder).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
   if (m.Name == "FindPathNow") yield return m;
 }

 static void Postfix(object[] __args, PawnPath __result) {
  if (!PathTrace.on || !Session.InSimulation) return;
  var start = (IntVec3)__args[0];
  var dest = (LocalTargetInfo)__args[1];
  string pawn = __args.Length > 2 && __args[2] is Pawn p ? p.thingIDNumber.ToString() : "-";
  PathTrace.Write(pawn, start.x + "," + start.z, dest.Cell.x + "," + dest.Cell.z, "-", Find.TickManager.TicksGame, __result, "sync");
 }
}
}
#endif
