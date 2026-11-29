#if RIMCOOP_QA
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// QA (-rimcooppawngentrace): one line per pawn generated inside the shared simulation, with the Rand state
/// and the thing ID counter before and after, and what the pawn came out with (name, backstories, traits,
/// apparel, weapon, inventory, genes). The host's and the guest's lines must be identical; the first line that
/// differs names the pawn whose generation went apart.
/// </summary>
[HarmonyPatch(typeof(PawnGenerator), nameof(PawnGenerator.GeneratePawn), typeof(PawnGenerationRequest))]
static class PawnGenTrace {
 static readonly bool on = GenCommandLine.CommandLineArgPassed("rimcooppawngentrace");
 static readonly FieldInfo seedField = AccessTools.Field(typeof(Rand), "seed");
 static readonly FieldInfo iterationsField = AccessTools.Field(typeof(Rand), "iterations");
 static readonly FieldInfo nextThing = AccessTools.Field(typeof(UniqueIDsManager), "nextThingID");

 static bool Prepare() => on;

 static void Prefix(out string __state) {
  __state = Session.InSimulation ? "rand=" + seedField.GetValue(null) + ":" + iterationsField.GetValue(null) + " thing=" + nextThing.GetValue(Find.UniqueIDsManager) : "";
 }

 static void Postfix(Pawn __result, PawnGenerationRequest request, string __state) {
  if (__state.Length == 0 || __result == null) return;
  var p = __result;
  var sb = new StringBuilder("[RimCoop QA PAWNGEN ").Append(Session.Hosting ? "HOST" : "CLIENT").Append("] tick=").Append(Find.TickManager.TicksGame)
   .Append(" kind=").Append(request.KindDef?.defName).Append(" before ").Append(__state)
   .Append(" after rand=").Append(iterationsField.GetValue(null)).Append(" thing=").Append(nextThing.GetValue(Find.UniqueIDsManager))
   .Append(" id=").Append(p.thingIDNumber).Append(" name=").Append(p.Name?.ToStringFull)
   .Append(" bs=").Append(p.story?.Childhood?.defName).Append('/').Append(p.story?.Adulthood?.defName)
   .Append(" traits=").Append(p.story == null ? "" : string.Join(",", p.story.traits.allTraits.Select(t => t.def.defName + t.Degree)))
   .Append(" xeno=").Append(p.genes?.Xenotype?.defName)
   .Append(" apparel=").Append(p.apparel == null ? "" : string.Join(",", p.apparel.WornApparel.Select(a => a.thingIDNumber + ":" + a.def.defName + "/" + a.Stuff?.defName)))
   .Append(" eq=").Append(p.equipment == null ? "" : string.Join(",", p.equipment.AllEquipmentListForReading.Select(a => a.thingIDNumber + ":" + a.def.defName)))
   .Append(" inv=").Append(p.inventory == null ? "" : string.Join(",", p.inventory.innerContainer.Select(a => a.thingIDNumber + ":" + a.def.defName + "x" + a.stackCount)));
  Log.Message(sb.ToString());
 }
}
}
#endif
