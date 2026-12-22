using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>The schedule tab's "paste" writes the list of hours itself, past SetAssignment, so it changed one game only.</summary>
[HarmonyPatch(typeof(PawnColumnWorker_CopyPasteTimetable), "PasteTo")]
static class TimetablePastePatch {
 static readonly FieldInfo clipboard = AccessTools.Field(typeof(PawnColumnWorker_CopyPasteTimetable), "clipboard");
 static bool Prefix(Pawn p) {
  if (!SharedCalls.Capturing) return true;
  if (clipboard.GetValue(null) is List<TimeAssignmentDef> hours && hours.Count == 24) SharedCalls.PasteTimetable(p, string.Join(",", hours.Select(h => h.defName)));
  return false;
 }
}
}
