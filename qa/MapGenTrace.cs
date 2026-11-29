#if RIMCOOP_QA
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// QA: one line per map generation step run inside the shared simulation, with the Rand draws the step made,
/// the thing ID counter and the number of things on the map afterwards. The host's and the guest's lines
/// must be identical; the first line that differs names the step whose result went apart.
/// </summary>
[HarmonyPatch]
static class MapGenTrace {
 static readonly FieldInfo seedField = AccessTools.Field(typeof(Rand), "seed");
 static readonly FieldInfo iterationsField = AccessTools.Field(typeof(Rand), "iterations");
 static readonly FieldInfo nextThing = AccessTools.Field(typeof(UniqueIDsManager), "nextThingID");

 static IEnumerable<MethodBase> TargetMethods() =>
  GenTypes.AllSubclassesNonAbstract(typeof(GenStep))
   .Select(t => AccessTools.DeclaredMethod(t, nameof(GenStep.Generate), new[] { typeof(Map), typeof(GenStepParams) }))
   .Where(m => m != null && !m.IsAbstract).Distinct();

 static void Prefix(out string __state) {
  __state = Session.InSimulation ? seedField.GetValue(null) + ":" + iterationsField.GetValue(null) + ":" + nextThing.GetValue(Find.UniqueIDsManager) : "";
 }

 static void Postfix(GenStep __instance, Map map, string __state) {
  if (__state.Length == 0) return;
  Log.Message("[RimCoop QA MAPGEN " + (Session.Hosting ? "HOST" : "CLIENT") + "] tick=" + Find.TickManager.TicksGame + " map=" + map.uniqueID +
   " step=" + (__instance.def?.defName ?? __instance.GetType().Name) + " rand " + __state + "->" + iterationsField.GetValue(null) +
   " thing=" + nextThing.GetValue(Find.UniqueIDsManager) + " things=" + map.listerThings.AllThings.Count + Made(map, __state));
 }

 /// <summary>What a small step put on the map: def and cell of every thing it created.</summary>
 static string Made(Map map, string state) {
  int first = int.Parse(state.Substring(state.LastIndexOf(':') + 1));
  var made = map.listerThings.AllThings.Where(t => t.thingIDNumber >= first).OrderBy(t => t.thingIDNumber).ToList();
  if (made.Count == 0 || made.Count > 60) return "";
  return " made=" + string.Join(",", made.Select(t => t.def.defName + "@" + t.Position.x + "/" + t.Position.z));
 }
}
}
#endif
