using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using Verse;
namespace RimCoop {
public static class BuildOrders {
 static IEnumerable<BuildableDef> Definitions()=>DefDatabase<ThingDef>.AllDefs.Where(d=>d.category==ThingCategory.Building).Cast<BuildableDef>().Concat(DefDatabase<TerrainDef>.AllDefs);
 static bool SharedGodMode=>Session.InSimulation&&DebugSettings.godMode;
 static bool Eligible(BuildableDef def,bool godMode)=>def.designationCategory!=null
  &&(godMode||def.blueprintDef!=null&&def.IsResearchFinished&&!DebugSettings.godMode)
  &&new Designator_Build(def).Visible;
 static string Cost(BuildableDef d,ThingDef? stuff)=>string.Join(", ",d.CostListAdjusted(stuff,errorOnNullStuff:false).Select(c=>c.count+" "+c.thingDef.LabelCap));
 public static List<BuildOption> Catalogue(){
  var options=new List<BuildOption>();
  foreach(var def in Definitions().OrderBy(d=>d.label)){
   if(!Eligible(def,false))continue;
   var o=new BuildOption{Def=def.defName,Label=def.LabelCap,Category=def.designationCategory.LabelCap,Width=def.Size.x,Height=def.Size.z,Rotatable=def is ThingDef td&&td.rotatable};
   if(def is ThingDef thing&&thing.MadeFromStuff){foreach(var stuff in DefDatabase<ThingDef>.AllDefs.Where(d=>d.IsStuff&&d.stuffProps.CanMake(thing)).OrderBy(d=>d.label))o.Materials.Add(new MaterialOption{Def=stuff.defName,Label=stuff.LabelCap,Cost=Cost(def,stuff)});if(o.Materials.Count==0)continue;}
   else o.Cost=Cost(def,null);options.Add(o);
  }return options;
 }
 public static string? Apply(Intent c,Map map){
  if(map!=Find.CurrentMap)return "Host changed map; wait for its new view";
  if(c.Action==ActionKind.Cancel){
   var t=map.listerThings.AllThings.FirstOrDefault(t=>t.thingIDNumber==c.Pawn);
   if(t==null||!(t is Blueprint||t is RimWorld.Frame)||t.Faction!=Faction.OfPlayer||map.fogGrid.IsFogged(t.Position))return "Construction no longer exists or is not yours";
   t.Destroy(DestroyMode.Cancel);return null;
  }
  if(c.Action!=ActionKind.Build)return "Unknown building command";
  var designator=Designator(c,out string? error);if(designator==null)return error;
  var reason=Place(designator,c.X,c.Z,map);if(reason!=null)return reason;
  designator.Finalize(true);return null;
 }
 // A grouped drag of one building type: every acceptable cell is placed, finalized once.
 public static string? ApplyMany(Intent c,Map map){
  if(map!=Find.CurrentMap)return "Host changed map; wait for its new view";
  System.Collections.Generic.List<BatchTarget> targets;try{targets=TargetList.Decode(c.Option);}catch(System.IO.InvalidDataException){return "Invalid target list";}
  var designator=Designator(c,out string? error);if(designator==null)return error;
  int applied=0;string? first=null;
  foreach(var t in targets){if(t.IsThing){first??="Invalid building cell";continue;}var reason=Place(designator,t.X,t.Z,map);if(reason==null)applied++;else if(first==null)first=reason;}
  if(applied==0)return first??"Cannot place building here";
  designator.Finalize(true);return null;
 }
 static Designator_Build? Designator(Intent c,out string? error){
  error=null;
  var def=Definitions().FirstOrDefault(d=>d.defName==c.Def);if(def==null||!Eligible(def,SharedGodMode)){error="Building is unavailable or research is incomplete";return null;}
  if(c.Value<0||c.Value>3||c.Value!=0&&!(def is ThingDef td&&td.rotatable)){error="Invalid building rotation";return null;}
  ThingDef? stuff=null;
  // The material name may be followed by the tool's style settings (BuildStyle).
  string material=BuildStyle.Material(c.Stuff);
  if(def is ThingDef thing&&thing.MadeFromStuff){stuff=string.IsNullOrEmpty(material)?GenStuff.DefaultStuffFor(thing):DefDatabase<ThingDef>.GetNamedSilentFail(material);if(stuff==null||!stuff.IsStuff||!stuff.stuffProps.CanMake(thing)){error="Invalid building material";return null;}}
  else if(material!=""){error="This building does not accept a material";return null;}
  // Use the actual designator to preserve refunds, place workers and terrain semantics.
  var designator=new Designator_Build(def);
  AccessTools.Field(typeof(Designator_Build),"stuffDef").SetValue(designator,stuff);
  AccessTools.Field(typeof(Designator_Place),"placingRot").SetValue(designator,new Rot4(c.Value));
  BuildStyle.Apply(designator,c.Stuff);
  return designator;
 }
 static string? Place(Designator_Build designator,int x,int z,Map map){
  var cell=new IntVec3(x,0,z);if(!cell.InBounds(map))return "Cell is outside the map";
  var stuff=AccessTools.Field(typeof(Designator_Build),"stuffDef").GetValue(designator) as ThingDef;
  var rotation=(Rot4)AccessTools.Field(typeof(Designator_Place),"placingRot").GetValue(designator);
  var acceptance=GenConstruct.CanPlaceBlueprintAt(designator.PlacingDef,cell,rotation,map,godMode:SharedGodMode,stuffDef:stuff);
  if(!acceptance.Accepted)return string.IsNullOrEmpty(acceptance.Reason)?"Cannot place building here":acceptance.Reason;
  designator.DesignateSingleCell(cell);return null;
 }
}
}
