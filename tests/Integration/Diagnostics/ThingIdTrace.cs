#if RIMCOOP_QA
using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>Names the native caller that consumes each ID in the selected range.</summary>
[HarmonyPatch(typeof(UniqueIDsManager), nameof(UniqueIDsManager.GetNextThingID))]
static class ThingIdTrace {
 static int first = int.MaxValue, last;
 static readonly AccessTools.FieldRef<UniqueIDsManager, int> next = AccessTools.FieldRefAccess<UniqueIDsManager, int>("nextThingID");
 internal static int NextId => next(Find.UniqueIDsManager);

 internal static void TraceFixture() {
  first = NextId;
  last = first + 127;
 }


 static bool Prepare() {
  if (!GenCommandLine.TryGetCommandLineArg("rimcoopthingids", out string arg))
   return GenCommandLine.TryGetCommandLineArg("rimcoopqascenarioonly", out string scenario) && scenario == "s-id-deathrest";
  string[] bounds = arg.Split(':');
  return bounds.Length == 2 &&
   int.TryParse(bounds[0], NumberStyles.None, CultureInfo.InvariantCulture, out first) &&
   int.TryParse(bounds[1], NumberStyles.None, CultureInfo.InvariantCulture, out last) &&
   last >= first && last - first < 256;
 }

 static void Postfix(int __result) {
  if (__result < first || __result > last || Current.Game == null) return;
  var frames = new StackTrace().GetFrames();
  var callers = frames?.Skip(1).Select(frame => frame.GetMethod())
   .TakeWhile(method => method?.DeclaringType != typeof(Session)).Take(8)
   .Select(method => method?.DeclaringType?.Name + "." + method?.Name) ?? Array.Empty<string>();
  Log.Message($"[RimCoop QA THINGID {(Session.Hosting ? "HOST" : "CLIENT")}] " +
   $"tick={Find.TickManager?.TicksGame ?? -1} checkpoint={Session.QaCheckpointRevision} batch={ThingTrace.QaBatchId} id={__result} " +
   $"shared={Session.InSimulation} via={string.Join("<", callers)}");
 }
}
}
#endif
