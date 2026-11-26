#if RIMCOOP_QA
using System;
using System.IO;
using System.Linq;
using RimWorld;
using Verse;
namespace RimCoop {
static class AssignmentFixture {
 static Thing? ore;static Pawn? worker;static bool mined;
 public static string Signature(Map map){var state=WorkOrders.Capture(map);return state.Manual+"|"+string.Join(",",state.Work.Select(d=>d.Def))+"|"+string.Join(";",state.Pawns.Select(p=>p.Id+":"+string.Join(",",p.Priorities)+":"+string.Join(",",p.Hours)));}
 public static void Update(Map map,string path){
  if(ore==null&&File.Exists(path+".assign")){
   int id=int.Parse(File.ReadAllText(path+".assign"));worker=map.mapPawns.AllPawnsSpawned.Single(p=>p.thingIDNumber==id);if(worker.WorkTypeIsDisabled(WorkTypeDefOf.Mining)||worker.workSettings.GetPriority(WorkTypeDefOf.Mining)!=1)throw new Exception("Remote mining priority not active");
   var cell=map.AllCells.First(c=>!c.Fogged(map)&&c.Standable(map)&&c.GetThingList(map).Count==0&&map.zoneManager.ZoneAt(c)==null&&c.DistanceToSquared(worker.Position)>4&&c.DistanceToSquared(worker.Position)<64&&worker.CanReach(c,Verse.AI.PathEndMode.Touch,Danger.Deadly));
   ore=ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("MineableSteel"));GenSpawn.Spawn(ore,cell,map);GameSmoke.Publish(path+".assigntarget",ore.thingIDNumber.ToString());Log.Message("[RimCoop QA] Assignment-controlled mining fixture ready");
  }
  if(ore!=null&&worker!.CurJobDef==JobDefOf.Mine&&worker.CurJob.targetA.Thing==ore)mined=true;
 }
 public static void Verify(){if(worker==null||ore==null||!ore.Destroyed||!mined||worker.workSettings.GetPriority(WorkTypeDefOf.Mining)!=1||worker.timetable.GetAssignment(0)!=TimeAssignmentDefOf.Sleep||worker.timetable.GetAssignment(23)!=TimeAssignmentDefOf.Joy)throw new Exception("Assignment-controlled work or schedule not confirmed");Log.Message("[RimCoop QA] Remote priorities drove native mining; schedule endpoints confirmed");}
}
}
#endif
