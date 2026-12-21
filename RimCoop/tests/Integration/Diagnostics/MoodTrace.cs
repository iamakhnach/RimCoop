#if RIMCOOP_QA
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// -rimcoopmoodtrace (part of QA_TRACE=full): every mood update of the shared simulation is logged on
/// host and guest: "[RimCoop QA MOOD HOST|CLIENT] tick=… pawn=… level=… instant=… thoughts=Def/stage/offset;…".
/// QA runs 20261027-200732 and -211452 split at a colonist's inspiration check, which depends only on
/// mood; the first MOOD line that differs names the thought the peers disagreed on, and when.
/// Thoughts are read under a pushed Rand state, so the trace never changes what the game draws.
/// </summary>
[HarmonyPatch(typeof(Need_Mood), nameof(Need_Mood.NeedInterval))]
static class MoodTrace {
 internal static readonly bool on = GenCommandLine.CommandLineArgPassed("rimcoopmoodtrace");
 static readonly AccessTools.FieldRef<Need, Pawn> pawnRef = AccessTools.FieldRefAccess<Need, Pawn>("pawn");
 static readonly List<Thought> thoughts = new List<Thought>();

 static void Postfix(Need_Mood __instance) {
  if (!on || !Session.InSimulation) return;
  var pawn = pawnRef(__instance);
  if (pawn == null) return;
  Rand.PushState();
  try {
   thoughts.Clear();
   string list;
   try {
    __instance.thoughts.GetAllMoodThoughts(thoughts);
    list = string.Join(";", thoughts.Select(t => t.def.defName + "/" + t.CurStageIndex + "/" + t.MoodOffset().ToString("R", CultureInfo.InvariantCulture)).OrderBy(s => s, System.StringComparer.Ordinal));
   } catch (System.Exception e) { list = "ERR:" + e.GetType().Name; }
   Log.Message("[RimCoop QA MOOD " + (Session.Hosting ? "HOST" : "CLIENT") + "] tick=" + Find.TickManager.TicksGame + " pawn=" + pawn.thingIDNumber
    + " level=" + __instance.CurLevel.ToString("R", CultureInfo.InvariantCulture) + " instant=" + __instance.CurInstantLevel.ToString("R", CultureInfo.InvariantCulture)
    + " inspired=" + (pawn.Inspired ? 1 : 0) + " thoughts=" + list);
  } finally { thoughts.Clear(); Rand.PopState(); }
 }
}
}
#endif
