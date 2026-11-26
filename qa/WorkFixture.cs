#if RIMCOOP_QA
using System;
using System.Linq;
using RimWorld;
using Verse;
namespace RimCoop {
static class WorkFixture {
 static Thing? ore,tree,berry,grass,chunk,wall,item;static bool mined,chopped,harvested,cut,deconstructed;
 public static void Update(Map map,Pawn pawn,string path){
  if(ore==null&&System.IO.File.Exists(path+".work")){
   IntVec3 Empty()=>map.AllCells.First(c=>c.DistanceToSquared(pawn.Position)>4&&c.DistanceToSquared(pawn.Position)<225&&c.Standable(map)&&!c.Fogged(map)&&c.GetThingList(map).Count==0);
   Thing Spawn(string def){var t=ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(def));var at=Empty();if(t is Plant)map.terrainGrid.SetTerrain(at,TerrainDefOf.Soil);GenSpawn.Spawn(t,at,map);if(t is Plant p)p.Growth=1;t.SetForbidden(false,warnOnFail:false);return t;}
   ore=Spawn("MineableSteel");tree=Spawn("Plant_TreeOak");berry=Spawn("Plant_Berry");grass=Spawn("Plant_Grass");chunk=Spawn("ChunkSlagSteel");item=Spawn("Steel");
   var info=System.IO.File.ReadAllLines(path);var atWall=new IntVec3(int.Parse(info[5]),0,int.Parse(info[6]));wall=atWall.GetThingList(map).First(t=>t.def==ThingDefOf.Wall&&t.Stuff==ThingDefOf.WoodLog);
   foreach(var worker in map.mapPawns.FreeColonistsSpawned){
    foreach(var work in new[]{WorkTypeDefOf.Mining,WorkTypeDefOf.PlantCutting,WorkTypeDefOf.Growing,WorkTypeDefOf.Construction,WorkTypeDefOf.Hauling})if(!worker.WorkTypeIsDisabled(work))worker.workSettings.SetPriority(work,1);
    worker.skills.GetSkill(SkillDefOf.Mining).Level=20;worker.skills.GetSkill(SkillDefOf.Plants).Level=20;
    for(int hour=0;hour<24;hour++)worker.timetable.SetAssignment(hour,TimeAssignmentDefOf.Work);
   }
   GameSmoke.Publish(path+".worktargets",string.Join(Environment.NewLine,new[]{ore.thingIDNumber,tree.thingIDNumber,berry.thingIDNumber,grass.thingIDNumber,chunk.thingIDNumber,wall.thingIDNumber,item.thingIDNumber}));
   Log.Message("[RimCoop QA] Colony work fixtures ready");
  }
  if(ore==null)return;
  foreach(var worker in map.mapPawns.FreeColonistsSpawned){var job=worker.CurJob;if(job==null)continue;var target=job.targetA.Thing;
   if(target==ore&&job.def==JobDefOf.Mine)mined=true;if(target==tree&&(job.def==JobDefOf.HarvestDesignated||job.def==JobDefOf.CutPlantDesignated))chopped=true;if(target==berry&&job.def==JobDefOf.HarvestDesignated)harvested=true;if(target==grass&&job.def==JobDefOf.CutPlantDesignated)cut=true;if(target==wall&&job.def==JobDefOf.Deconstruct)deconstructed=true;
  }
 }
 public static void Verify(){
  if(ore==null||!ore.Destroyed||!mined)throw new Exception("Native mining was not confirmed");
  if(tree==null||(!tree.Destroyed&&((Plant)tree).Growth>=0.9f)||!chopped)throw new Exception("Native wood harvesting was not confirmed");
  if(berry==null||(!berry.Destroyed&&((Plant)berry).Growth>=0.9f)||!harvested)throw new Exception("Native plant harvesting was not confirmed");
  if(grass==null||!grass.Destroyed||!cut)throw new Exception("Native cutting was not confirmed");
  if(wall==null||!wall.Destroyed||!deconstructed)throw new Exception("Native deconstruction was not confirmed");
  Log.Message("[RimCoop QA] Native worker jobs confirmed: mine, chop, harvest, cut, deconstruct");
 }
}
}
#endif
