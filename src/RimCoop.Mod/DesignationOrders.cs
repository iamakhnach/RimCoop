using System;
using System.Linq;
using RimCoop.Core;
using RimWorld;
using Verse;
namespace RimCoop {
public static class DesignationOrders {
 public static Designator? Create(ColonyTask task){switch(task){
  case ColonyTask.Mine:return new Designator_Mine();case ColonyTask.Cut:return new Designator_PlantsCut();case ColonyTask.Chop:return new Designator_PlantsHarvestWood();case ColonyTask.Harvest:return new Designator_PlantsHarvest();
  case ColonyTask.Deconstruct:return new Designator_Deconstruct();case ColonyTask.Haul:return new Designator_Haul();case ColonyTask.Forbid:return new Designator_Forbid();case ColonyTask.Unforbid:return new Designator_Unforbid();case ColonyTask.Cancel:return new Designator_Cancel();
  case ColonyTask.Hunt:return new Designator_Hunt();case ColonyTask.Strip:return new Designator_Strip();case ColonyTask.Claim:return new Designator_Claim();case ColonyTask.Uninstall:return new Designator_Uninstall();default:return null;
 }}
 public static string? Apply(Intent c,Map map){
  if(map!=Find.CurrentMap)return "Host changed map; wait for its new view";
  if(DebugSettings.godMode)return "Remote colony orders are disabled in god mode";
  var task=(ColonyTask)c.Value;var designator=Create(task);if(designator==null)return "Unknown colony order";
  var reason=ApplyOne(designator,c.Target!=0?new BatchTarget{Thing=c.Target}:new BatchTarget{X=c.X,Z=c.Z},map);
  if(reason==null)designator.Finalize(true);return reason;
 }
 // A grouped drag: one designator for all targets, finalized once. Succeeds if any target was accepted.
 public static string? ApplyMany(Intent c,Map map){
  if(map!=Find.CurrentMap)return "Host changed map; wait for its new view";
  if(DebugSettings.godMode)return "Remote colony orders are disabled in god mode";
  System.Collections.Generic.List<BatchTarget> targets;try{targets=TargetList.Decode(c.Option);}catch(System.IO.InvalidDataException){return "Invalid target list";}
  var designator=Create((ColonyTask)c.Value);if(designator==null)return "Unknown colony order";
  int applied=0;string? first=null;
  foreach(var target in targets){var reason=ApplyOne(designator,target,map);if(reason==null)applied++;else if(first==null)first=reason;}
  if(applied==0)return first??"Order cannot be applied";
  designator.Finalize(true);return null;
 }
 static string? ApplyOne(Designator designator,BatchTarget t,Map map){
  if(t.IsThing){
   var target=map.listerThings.AllThings.FirstOrDefault(x=>x.thingIDNumber==t.Thing);
   if(target==null||target.Destroyed||!target.Spawned||target.Position.Fogged(map))return "Target no longer exists or is hidden";
   var acceptance=designator.CanDesignateThing(target);if(!acceptance.Accepted)return string.IsNullOrEmpty(acceptance.Reason)?"Order cannot be applied to this target":acceptance.Reason;
   designator.DesignateThing(target);return null;
  }
  var cell=new IntVec3(t.X,0,t.Z);if(!cell.InBounds(map))return "Cell is outside the map";
  var accepted=designator.CanDesignateCell(cell);if(!accepted.Accepted)return string.IsNullOrEmpty(accepted.Reason)?"Order cannot be applied here":accepted.Reason;
  designator.DesignateSingleCell(cell);return null;
 }
 public static ushort Marks(Thing t,Map map){
  TaskMarks marks=TaskMarks.None;
  foreach(var designation in map.designationManager.AllDesignationsOn(t)){
   var d=designation.def;if(d==DesignationDefOf.CutPlant)marks|=TaskMarks.Cut;else if(d==DesignationDefOf.HarvestPlant)marks|=TaskMarks.Harvest;else if(d==DesignationDefOf.Deconstruct)marks|=TaskMarks.Deconstruct;else if(d==DesignationDefOf.Haul)marks|=TaskMarks.Haul;else if(d==DesignationDefOf.Hunt)marks|=TaskMarks.Hunt;else if(d==DesignationDefOf.Strip)marks|=TaskMarks.Strip;else if(d==DesignationDefOf.Uninstall)marks|=TaskMarks.Uninstall;
  }
  if(t.def.mineable&&map.designationManager.DesignationAt(t.Position,DesignationDefOf.Mine)!=null)marks|=TaskMarks.Mine;
  if(t.TryGetComp<CompForbiddable>()?.Forbidden==true)marks|=TaskMarks.Forbidden;return (ushort)marks;
 }
}
}
