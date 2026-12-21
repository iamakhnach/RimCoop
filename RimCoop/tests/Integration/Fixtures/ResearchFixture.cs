#if RIMCOOP_QA
using System;
using System.IO;
using System.Linq;
using RimWorld;
using Verse;
namespace RimCoop {
static class ResearchFixture {
 static Pawn? worker;static bool working;static float before;static string project="";
 public static string Signature(){var d=Find.ResearchManager.GetProject();return d==null?"":d.defName+":"+Find.ResearchManager.GetProgress(d).ToString("R",System.Globalization.CultureInfo.InvariantCulture);}
 public static void Update(Map map,string path){
  if(worker==null&&File.Exists(path+".research")){
   AssignmentFixture.Verify();worker=map.mapPawns.AllPawnsSpawned.Single(p=>p.thingIDNumber==int.Parse(File.ReadAllText(path+".research")));
   var def=DefDatabase<ThingDef>.GetNamed("SimpleResearchBench");
   var at=map.AllCells.First(c=>GenAdj.OccupiedRect(c,Rot4.North,def.size).All(v=>v.InBounds(map)&&!v.Fogged(map)&&v.Standable(map)&&v.GetThingList(map).Count==0)&&c.DistanceToSquared(worker.Position)<400);
   GenSpawn.Spawn(ThingMaker.MakeThing(def,ThingDefOf.WoodLog),at,map);
   foreach(var work in WorkTypeDefsUtility.WorkTypeDefsInPriorityOrder)if(!worker.WorkTypeIsDisabled(work))worker.workSettings.SetPriority(work,work==WorkTypeDefOf.Research?1:0);
   for(int h=0;h<24;h++)worker.timetable.SetAssignment(h,TimeAssignmentDefOf.Work);
   project=DefDatabase<ResearchProjectDef>.AllDefs.Where(d=>d.baseCost>0&&d.knowledgeCategory==null&&d.CanStartNow).OrderBy(d=>d.baseCost).First().defName;
   before=Find.ResearchManager.GetProgress(DefDatabase<ResearchProjectDef>.GetNamed(project));GameSmoke.Publish(path+".researchready",project);Log.Message("[RimCoop QA] Native research bench and worker ready");
  }
  if(worker?.CurJobDef==JobDefOf.Research)working=true;
 }
 public static void Verify(){var d=DefDatabase<ResearchProjectDef>.GetNamed(project);if(!working||d.ProgressReal<=before||Find.ResearchManager.GetProject()!=d)throw new Exception("Native researcher progress not confirmed");Log.Message("[RimCoop QA] Remote research selection drove native researcher and progress");}
}
}
#endif
