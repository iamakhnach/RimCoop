#if RIMCOOP_QA
using System;
using System.Linq;
using RimWorld;
using Verse;
namespace RimCoop {
static class ZoneFixture {
 static Thing? chunk;static IntVec3 storage,growing,spare;static bool hauling,sowing;static double nextReport;
 public static void Update(Map map,Pawn pawn,string path){
  if(chunk==null&&System.IO.File.Exists(path+".zones")){
   bool Suitable(IntVec3 at,int size)=>Enumerable.Range(0,size).All(dx=>Enumerable.Range(0,size).All(dz=>{var c=at+new IntVec3(dx,0,dz);return c.InBounds(map)&&!c.Fogged(map)&&c.Standable(map)&&map.zoneManager.ZoneAt(c)==null&&c.GetThingList(map).All(t=>t is Plant)&&pawn.CanReach(c,Verse.AI.PathEndMode.OnCell,Danger.Deadly);}));
   IntVec3 Area(int distance)=>map.AllCells.First(c=>c.DistanceToSquared(pawn.Position)>distance&&c.DistanceToSquared(pawn.Position)<1600&&Suitable(c,2)&&c.DistanceToSquared(storage)>36&&c.DistanceToSquared(growing)>36);
   storage=Area(16);growing=Area(25);spare=Area(25);
   foreach(var at in new[]{storage,growing,spare})for(int dx=0;dx<2;dx++)for(int dz=0;dz<2;dz++){var c=at+new IntVec3(dx,0,dz);foreach(var t in c.GetThingList(map).ToArray())t.Destroy();map.terrainGrid.SetTerrain(c,TerrainDefOf.Soil);}
   var itemCell=map.AllCells.First(c=>c.DistanceToSquared(storage)>25&&c.DistanceToSquared(storage)<100&&Suitable(c,1)&&c.GetThingList(map).Count==0);
   chunk=ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("ChunkMarble"));GenSpawn.Spawn(chunk,itemCell,map);chunk.SetForbidden(false,false);
   foreach(var worker in map.mapPawns.FreeColonistsSpawned){foreach(var work in DefDatabase<WorkTypeDef>.AllDefs)if(!worker.WorkTypeIsDisabled(work))worker.workSettings.SetPriority(work,4);if(!worker.WorkTypeIsDisabled(WorkTypeDefOf.Growing))worker.workSettings.SetPriority(WorkTypeDefOf.Growing,1);if(!worker.WorkTypeIsDisabled(WorkTypeDefOf.Hauling))worker.workSettings.SetPriority(WorkTypeDefOf.Hauling,1);worker.skills.GetSkill(SkillDefOf.Plants).Level=20;}
   GameSmoke.Publish(path+".zonetargets",string.Join(Environment.NewLine,new[]{storage.x,storage.z,growing.x,growing.z,spare.x,spare.z,chunk.thingIDNumber}));Log.Message("[RimCoop QA] Zone fixtures ready");
  }
  if(chunk==null)return;
  if(UnityEngine.Time.realtimeSinceStartup>=nextReport){nextReport=UnityEngine.Time.realtimeSinceStartup+10;Log.Message("[RimCoop QA] Zone workers: temp="+map.mapTemperature.OutdoorTemp+" haul="+hauling+" sow="+sowing+" jobs="+string.Join(",",map.mapPawns.FreeColonistsSpawned.Select(p=>p.LabelShort+":"+p.CurJobDef?.defName)));}
  foreach(var worker in map.mapPawns.FreeColonistsSpawned){var job=worker.CurJob;if(job==null)continue;if(job.def==JobDefOf.HaulToCell&&job.targetA.Thing==chunk)hauling=true;if(job.def==JobDefOf.Sow&&job.targetA.Cell.x>=growing.x&&job.targetA.Cell.x<=growing.x+1&&job.targetA.Cell.z>=growing.z&&job.targetA.Cell.z<=growing.z+1)sowing=true;}
 }
 public static void Verify(Map map){
  var stock=map.zoneManager.ZoneAt(storage) as Zone_Stockpile;var grow=map.zoneManager.ZoneAt(growing) as Zone_Growing;
  if(stock==null||grow==null||stock.settings.Priority!=StoragePriority.Critical||stock.settings.filter.AllowedThingDefs.Count()!=1||!stock.settings.filter.Allows(chunk!.def))throw new Exception("Zone storage settings not confirmed");
  if(!hauling||!chunk!.Spawned||map.zoneManager.ZoneAt(chunk.Position)!=stock)throw new Exception("Native hauling into remote stockpile not confirmed");
  if(!sowing||!grow.Cells.Any(c=>c.GetPlant(map)?.def.defName=="Plant_Rice"&&c.GetPlant(map).sown))throw new Exception("Native sowing in remote zone not confirmed");
  if(map.zoneManager.ZoneAt(spare)!=null)throw new Exception("Temporary zone deletion not confirmed");
  Log.Message("[RimCoop QA] Native haul and sow confirmed in remotely configured zones");
 }
}
}
#endif
