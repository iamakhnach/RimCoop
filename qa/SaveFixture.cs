#if RIMCOOP_QA
using System;
using System.IO;
using System.Linq;
using RimCoop.Core;
using RimWorld;
using Verse;
namespace RimCoop {
static class SaveFixture {
 static string path="",name="",assignments="",research="";static int stage,pawnId,savedTick,marker,markerX,markerZ;static Game? original;static MapView? zones;static double deadline;
 static MapView Zones(Map map){var view=new MapView{Revision=1,Width=map.Size.x,Height=map.Size.z};ZoneOrders.Capture(map,view);return view;}
 public static void Start(string casePath,int actor){
  path=casePath;pawnId=actor;original=Current.Game;savedTick=Find.TickManager.TicksGame;zones=Zones(Find.CurrentMap);assignments=AssignmentFixture.Signature(Find.CurrentMap);research=ResearchFixture.Signature();deadline=UnityEngine.Time.realtimeSinceStartup+180;name="RimCoop-QA-"+Guid.NewGuid().ToString("N");stage=1;
  LongEventHandler.QueueLongEvent(()=>{System.Threading.Thread.Sleep(32000);GameDataSaveLoader.SaveGame(name);},"SavingLongEvent",true,e=>Log.Error("[RimCoop QA] Save event failed: "+e));
  Log.Message("[RimCoop QA] Native save queued with 32-second background barrier");
 }
 static bool HasMarker(Map map)=>map.listerThings.AllThings.Any(t=>t.thingIDNumber==marker&&t.def==ThingDefOf.Steel&&t.stackCount==29&&t.Position.x==markerX&&t.Position.z==markerZ);
 public static bool Update(){
  if(UnityEngine.Time.realtimeSinceStartup>deadline)throw new Exception("Save/load QA timed out in stage "+stage);
  if(LongEventHandler.AnyEventNowOrWaiting||Scribe.mode!=LoadSaveMode.Inactive)return false;
  if(stage==1){
   if(!File.Exists(GenFilePaths.FilePathForSavedGame(name)))throw new Exception("Native save file missing");
   var map=Find.CurrentMap;var actor=map.mapPawns.AllPawnsSpawned.Single(p=>p.thingIDNumber==pawnId);if(actor.Drafted)throw new Exception("Expected saved pawn to be undrafted");
   var steel=ThingMaker.MakeThing(ThingDefOf.Steel);steel.stackCount=29;var at=map.AllCells.First(c=>!c.Fogged(map)&&c.Standable(map)&&c.GetThingList(map).Count==0);GenSpawn.Spawn(steel,at,map);marker=steel.thingIDNumber;markerX=at.x;markerZ=at.z;actor.drafter.Drafted=true;
   GameSmoke.Publish(path+".rollback",string.Join(Environment.NewLine,new[]{marker,pawnId,savedTick,markerX,markerZ}));Log.Message("[RimCoop QA] Native save completed; post-save mutation created");stage=2;
  }
  if(stage==2&&File.Exists(path+".load")){stage=3;GameDataSaveLoader.LoadGame(name);Log.Message("[RimCoop QA] Native load queued");return false;}
  if(stage==3&&Current.ProgramState==ProgramState.Playing&&Current.Game.PlayerHasControl&&!ReferenceEquals(original,Current.Game)){
   Find.TickManager.CurTimeSpeed=TimeSpeed.Paused;var map=Find.CurrentMap;var actor=map.mapPawns.AllPawnsSpawned.Single(p=>p.thingIDNumber==pawnId);
   if(actor.Drafted||HasMarker(map)||Find.TickManager.TicksGame>savedTick+120)throw new Exception("Native loaded state did not roll back mutations: draft="+actor.Drafted+" tick="+Find.TickManager.TicksGame+" saved="+savedTick+" collision="+string.Join(",",map.listerThings.AllThings.Where(t=>t.thingIDNumber==marker).Select(t=>t.def.defName+":"+t.stackCount)));
   var restored=Zones(map);if(!zones!.ZoneCells.SequenceEqual(restored.ZoneCells)||!ZoneWire.Frames(zones,Kind.MapZones).Select(f=>Convert.ToBase64String(f.Payload)).SequenceEqual(ZoneWire.Frames(restored,Kind.MapZones).Select(f=>Convert.ToBase64String(f.Payload))))throw new Exception("Zone settings changed during native save/load");
   if(assignments!=AssignmentFixture.Signature(map))throw new Exception("Assignments changed during native save/load");Log.Message("[RimCoop QA] Remote work priorities and all timetable hours survived save/load");
   if(research!=ResearchFixture.Signature())throw new Exception("Research changed during save/load");Log.Message("[RimCoop QA] Active research and exact native progress survived save/load");
   GameSmoke.Publish(path+".loaded","READY");Log.Message("[RimCoop QA] New Game instance restored tick, pawn and zone settings; post-save item absent");stage=4;
  }
  if(stage==4&&File.Exists(path+".done")){
   if(File.ReadAllText(path+".done")!="PASS")throw new Exception("Save/load client failed: "+File.ReadAllText(path+".done"));
   var actor=Find.CurrentMap.mapPawns.AllPawnsSpawned.Single(p=>p.thingIDNumber==pawnId);if(actor.Drafted||Find.TickManager.CurTimeSpeed!=TimeSpeed.Paused||HasMarker(Find.CurrentMap))throw new Exception("State changed after client recovery");
   Log.Message("[RimCoop QA] Save/load and automatic client reconnect verified on authority");return true;
  }
  return false;
 }
}
}
#endif
