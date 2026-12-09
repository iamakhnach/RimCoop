#if RIMCOOP_QA
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// QA (-rimcoopfilthtrace): one line per filth drop that may spread to a neighbouring cell, with the Rand
/// state and everything FilthMaker looks at in the eight neighbours. Comparing the host's and the guest's
/// line for the tick where their filth first differs shows whether the random draw or the cells differed.
/// Cheap enough not to change the game's timing, unlike the full Rand call-site trace.
/// </summary>
[HarmonyPatch]
static class FilthTrace {
 static readonly bool on = GenCommandLine.CommandLineArgPassed("rimcoopfilthtrace");
 static readonly FieldInfo seedField = AccessTools.Field(typeof(Rand), "seed");
 static readonly FieldInfo iterationsField = AccessTools.Field(typeof(Rand), "iterations");

 static bool Prepare() => on;

 static MethodBase TargetMethod() => AccessTools.Method(typeof(FilthMaker), nameof(FilthMaker.TryMakeFilth),
  new[] { typeof(IntVec3), typeof(Map), typeof(ThingDef), typeof(IEnumerable<string>), typeof(bool), typeof(Filth).MakeByRefType(), typeof(FilthSourceFlags) });

 static void Prefix(IntVec3 c, Map map, ThingDef filthDef, bool shouldPropagate) {
  if (!shouldPropagate || map == null || !Session.InSimulation) return;
  var sb = new StringBuilder();
  sb.Append("[RimCoop QA FILTH ").Append(Session.Hosting ? "HOST" : "CLIENT").Append("] tick=").Append(Find.TickManager.TicksGame)
   .Append(" rand=").Append(seedField.GetValue(null)).Append(':').Append(iterationsField.GetValue(null))
   .Append(' ').Append(filthDef.defName).Append('@').Append(c.x).Append(',').Append(c.z).Append(" here=").Append(Cell(c, map, filthDef)).Append(" adj=");
  for (int i = 0; i < 8; i++) { var n = c + GenAdj.AdjacentCells[i]; sb.Append(n.x).Append(',').Append(n.z).Append('=').Append(Cell(n, map, filthDef)).Append(' '); }
  Log.Message(sb.ToString());
 }

 static string Cell(IntVec3 c, Map map, ThingDef def) {
  if (!c.InBounds(map)) return "out";
  var s = new StringBuilder();
  s.Append(c.WalkableByAny(map) ? 'w' : '-').Append(c.Roofed(map) ? 'r' : '-').Append((int)c.GetTerrain(map).filthAcceptanceMask);
  // The room without rebuilding regions (a rebuild here would change what the game does next).
  var region = map.regionGrid.GetRegionAt_NoRebuild_InvalidAllowed(c);
  if (region == null) s.Append("/noregion");
  else {
   s.Append(region.valid ? "/R" : "/r!").Append(region.id);
   var room = region.District?.Room;
   if (room != null) s.Append("/room").Append(room.ID).Append(room.TouchesMapEdge ? 'e' : '-').Append(room.UsesOutdoorTemperature ? 'o' : '-');
  }
  foreach (var t in c.GetThingList(map)) {
   if (t is Filth f) s.Append('/').Append(f.def.defName).Append(f.thickness);
   else if (t.def.category == ThingCategory.Building) s.Append("/B:").Append(t.def.defName);
  }
  return s.ToString();
 }
}
}
#endif
