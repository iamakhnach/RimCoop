#if RIMCOOP_QA
using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// Mini test of "objects got different ids on host and guest" (-rimcoopqathingids, QA_GUEST_ARGS / QA_HOST_ARGS):
/// every thing id taken outside the shared simulation is logged with its call chain, each chain once.
/// </summary>
[HarmonyPatch(typeof(ThingIDMaker), nameof(ThingIDMaker.GiveIDTo))]
static class QaLocalThingIds {
 static readonly bool on = GenCommandLine.CommandLineArgPassed("rimcoopqathingids");
 static readonly HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
 static void Postfix(Thing t) {
  // Also before the session is running (the guest loading the colony): the id counters must match from the start.
  if (!on || Session.InSimulation || Current.Game == null || Current.ProgramState != ProgramState.Playing) return;
  string stack = new System.Diagnostics.StackTrace(1, false).ToString();
  if (seen.Count < 300 && seen.Add(stack)) Log.Message("[RimCoop QA THINGID] " + t.def?.defName + " id=" + t.thingIDNumber + " active=" + Session.LockstepInputActive + " tick=" + Find.TickManager.TicksGame + "\n" + stack);
 }
}
}
#endif
