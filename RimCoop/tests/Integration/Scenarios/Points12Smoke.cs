#if RIMCOOP_QA
using System;
using System.IO;
using System.Linq;
using RimCoop.Core;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;
namespace RimCoop {
static class Points12Smoke {
 static string path="",mapId="",token="",project="",bill="",saveName="",saved="",saveScope="";static int stage,miner,researcher,cook,ore,inside,outside,stove,area;static double deadline;static int waitTick;static float before;
 static Pawn? actor;static Thing? innerOre,outerOre;static Building_Bed? bed;static Game? game;static bool mined,areaMined,researched,crafted,slept,joy,fast;
 static Pawn Pawn(Map map,int id)=>map.mapPawns.AllPawnsSpawned.Single(p=>p.thingIDNumber==id);
 static Thing Spawn(Map map,string def,IntVec3 center){var d=DefDatabase<ThingDef>.GetNamed(def);var t=ThingMaker.MakeThing(d,d.MadeFromStuff?ThingDefOf.WoodLog:null);var at=map.AllCells.First(c=>c.DistanceToSquared(center)<900&&GenAdj.OccupiedRect(c,Rot4.North,d.size).All(v=>v.InBounds(map)&&!v.Fogged(map)&&v.Standable(map)&&v.GetThingList(map).Count==0));return GenSpawn.Spawn(t,at,map);}
 static void Publish(string suffix,string text)=>GameSmoke.Publish(path+suffix,text);
 static void Send(ActionKind kind,int pawn=0,int value=0,int target=0,string def="",string stuff="",int x=0,int z=0,int x2=0,int z2=0,string option="")=>Session.SendOrder(kind,pawn,x,z,value,def,stuff,target,mapId,x2,z2,option);
 static ProductionBillView? Bill=>Session.Production?.Tables.FirstOrDefault(t=>t.Id==stove)?.Bills.FirstOrDefault(b=>b.Id==bill);
 static string Signature(Map map){var works=WorkOrders.Capture(map);var areas=AreaOrders.Capture(map);var prod=(Building_WorkTable)map.listerThings.AllThings.Single(t=>t.thingIDNumber==stove);return works.Manual+"|"+string.Join(";",works.Pawns.Select(p=>p.Id+":"+string.Join(",",p.Priorities)+":"+string.Join(",",p.Hours)))+"|"+string.Join(";",areas.Pawns.Select(p=>p.Id+":"+p.Area))+"|"+string.Join(";",prod.billStack.Bills.Cast<Bill_Production>().Select(b=>b.GetUniqueLoadID()+":"+b.repeatMode.defName+":"+b.targetCount+":"+b.pauseWhenSatisfied+":"+b.unpauseWhenYouHave+":"+b.includeEquipped+":"+b.includeTainted+":"+b.ingredientSearchRadius+":"+b.RenamableLabel));}
 public static void Update(){
  if(!GenCommandLine.TryGetCommandLineArg("rimcoopqacase",out path))return;
  bool client=GenCommandLine.CommandLineArgPassed("rimcoopqapoints12client");Application.runInBackground=true;
  try{double now=Time.realtimeSinceStartup;if(stage==99)return;if(stage==0)deadline=now+420;if(now>deadline)throw new Exception("Timeout stage "+stage+" "+Session.CommandStatus);
   if(client)Client();else Host();
  }catch(Exception e){Log.Error("[RimCoop POINTS12] FAIL "+(client?"client":"host")+" stage="+stage+" "+e);Publish(".done","FAIL");stage=99;Session.Stop();Application.Quit();}
 }
 static void Host(){
  if(stage==0){if(Current.ProgramState!=ProgramState.Playing||!Current.Game.PlayerHasControl)return;var map=Find.CurrentMap;var pawns=map.mapPawns.AllPawnsSpawned.Where(p=>HostOrders.Controllable(p)&&p.workSettings?.EverWork==true).ToList();miner=pawns.First(p=>!p.WorkTypeIsDisabled(WorkTypeDefOf.Mining)).thingIDNumber;researcher=pawns.First(p=>!p.WorkTypeIsDisabled(WorkTypeDefOf.Research)).thingIDNumber;cook=pawns.First(p=>!p.WorkTypeIsDisabled(DefDatabase<WorkTypeDef>.GetNamed("Cooking"))).thingIDNumber;actor=Pawn(map,miner);Find.PlaySettings.useWorkPriorities=true;
   foreach(var p in pawns){foreach(var w in WorkTypeDefsUtility.WorkTypeDefsInPriorityOrder)if(!p.WorkTypeIsDisabled(w))p.workSettings.SetPriority(w,0);for(int h=0;h<24;h++)p.timetable.SetAssignment(h,TimeAssignmentDefOf.Work);p.needs.food.CurLevelPercentage=1;p.needs.rest.CurLevelPercentage=1;p.needs.joy.CurLevelPercentage=1;foreach(var s in new[]{SkillDefOf.Mining,SkillDefOf.Intellectual,SkillDefOf.Cooking})p.skills.GetSkill(s).Level=20;p.jobs.EndCurrentJob(JobCondition.InterruptForced);}
   bed=(Building_Bed)Spawn(map,"Bed",actor.Position);Spawn(map,"HorseshoesPin",actor.Position);Spawn(map,"SimpleResearchBench",Pawn(map,researcher).Position);var table=Spawn(map,"FueledStove",Pawn(map,cook).Position);stove=table.thingIDNumber;table.TryGetComp<CompRefuelable>().Refuel(50);var rice=Spawn(map,"RawRice",table.Position);rice.stackCount=75;ore=Spawn(map,"MineableSteel",actor.Position).thingIDNumber;
   Find.TickManager.CurTimeSpeed=TimeSpeed.Paused;token=Guid.NewGuid().ToString("N");Session.Host("127.0.0.1",30514,token);Session.AllowBuild=Session.AllowControl=Session.AllowOrders=true;mapId=map.uniqueID.ToString();Publish("",string.Join("\n",new[]{token,mapId,miner.ToString(),researcher.ToString(),cook.ToString(),ore.ToString(),stove.ToString()}));stage=1;Log.Message("[RimCoop POINTS12] Host fixtures ready");
  }
  if(stage==1){var map=Find.CurrentMap;var m=Pawn(map,miner);var r=Pawn(map,researcher);var c=Pawn(map,cook);if(m.CurJobDef==JobDefOf.Mine)mined=true;if(r.CurJobDef==JobDefOf.Research)researched=true;if(c.CurJobDef==JobDefOf.DoBill)crafted=true;
   if(innerOre==null&&m.playerSettings.AreaRestrictionInPawnCurrentMap is Area_Allowed a){var cell=a.ActiveCells.First(v=>v.Standable(map)&&v.GetThingList(map).Count==0&&v.DistanceToSquared(m.Position)>1);innerOre=ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("MineableSteel"));GenSpawn.Spawn(innerOre,cell,map);var far=map.AllCells.First(v=>!v.Fogged(map)&&v.Standable(map)&&v.GetThingList(map).Count==0&&v.DistanceToSquared(m.Position)>225&&v.DistanceToSquared(m.Position)<400);outerOre=ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("MineableSteel"));GenSpawn.Spawn(outerOre,far,map);Publish(".areaore",innerOre.thingIDNumber+"\n"+outerOre.thingIDNumber);}
   if(innerOre!=null&&m.CurJobDef==JobDefOf.Mine&&m.CurJob.targetA.Thing==innerOre)areaMined=true;
   if(File.Exists(path+".sleep")&&!slept){m.needs.rest.CurLevelPercentage=0;m.jobs.EndCurrentJob(JobCondition.InterruptForced);slept=true;}
   if(slept&&!File.Exists(path+".slept")&&m.CurJobDef==JobDefOf.LayDown&&m.CurJob.targetA.Thing==bed){Publish(".slept","PASS");Log.Message("[RimCoop POINTS12] Native Sleep timetable selected bed rest");}
   if(File.Exists(path+".joy")&&!joy){m.needs.rest.CurLevelPercentage=1;m.needs.joy.CurLevelPercentage=0;m.jobs.EndCurrentJob(JobCondition.InterruptForced);joy=true;}
   if(joy&&!File.Exists(path+".joydone")&&m.CurJobDef?.joyKind!=null){Publish(".joydone","PASS");Log.Message("[RimCoop POINTS12] Native Joy timetable selected recreation");}
   if(File.Exists(path+".workagain")){File.Delete(path+".workagain");m.needs.joy.CurLevelPercentage=1;m.jobs.EndCurrentJob(JobCondition.InterruptForced);}
   if(File.Exists(path+".fast")&&!fast){DebugSettings.fastResearch=true;fast=true;}
   if(fast&&Find.ResearchManager.GetProject()==null){DebugSettings.fastResearch=false;foreach(var w in Find.WindowStack.Windows.Where(w=>w is Dialog_NodeTree).ToArray())w.Close();}
   if(File.Exists(path+".save")){if(!mined||!areaMined||!researched||!crafted||!slept||!joy||innerOre?.Destroyed!=true||outerOre?.Destroyed!=true)throw new Exception("Native actions not all confirmed");saved=Signature(map);game=Current.Game;saveName="RimCoop-Points12-"+Guid.NewGuid().ToString("N");LongEventHandler.QueueLongEvent(()=>GameDataSaveLoader.SaveGame(saveName),"SavingLongEvent",true,e=>Log.Error(e.ToString()));stage=2;Log.Message("[RimCoop POINTS12] Native mine, area release, sleep, joy, research and cooking confirmed");}
  }
  if(stage==2&&!LongEventHandler.AnyEventNowOrWaiting&&Scribe.mode==LoadSaveMode.Inactive&&File.Exists(GenFilePaths.FilePathForSavedGame(saveName))){Publish(".saved","READY");stage=3;}
  if(stage==3&&File.Exists(path+".load")){GameDataSaveLoader.LoadGame(saveName);stage=4;}
  if(stage==4&&!LongEventHandler.AnyEventNowOrWaiting&&Scribe.mode==LoadSaveMode.Inactive&&Current.Game.PlayerHasControl&&!ReferenceEquals(game,Current.Game)){Find.TickManager.CurTimeSpeed=TimeSpeed.Paused;if(saved!=Signature(Find.CurrentMap))throw new Exception("Assignments/bills changed across native save/load");Publish(".loaded","PASS");stage=5;Log.Message("[RimCoop POINTS12] Native save/load preserved assignments and advanced bill settings");}
  if(stage==5&&File.Exists(path+".done")){if(File.ReadAllText(path+".done")!="PASS")throw new Exception("Client failed");Log.Message("[RimCoop POINTS12] PASS host");Session.Stop();stage=99;Application.Quit();}
 }
 static void Client(){
  if(stage==0){if(Current.ProgramState!=ProgramState.Entry||!File.Exists(path))return;var d=File.ReadAllLines(path);mapId=d[1];miner=int.Parse(d[2]);researcher=int.Parse(d[3]);cook=int.Parse(d[4]);ore=int.Parse(d[5]);stove=int.Parse(d[6]);Session.Join("127.0.0.1",30514,d[0]);stage=1;}
  if(Session.View==null||Session.Map==null||Session.Works==null||Session.Areas==null||Session.Research==null||Session.Production==null)return;
  if(stage==1){Send(ActionKind.Work,miner,1,def:"Mining");Send(ActionKind.Schedule,miner,-1,def:"Work");Send(ActionKind.Designate,value:(int)ColonyTask.Mine,target:ore);Session.Speed(3);stage=2;}
  if(stage==2&&!Session.Map.Entities.Any(e=>e.Id==ore)){Session.Speed(0);Send(ActionKind.Area,value:(int)AreaAction.Create,def:"QA allowed");stage=3;}
  if(stage==3&&Session.Areas.Areas.Any(a=>a.Label=="QA allowed")){area=Session.Areas.Areas.First(a=>a.Label=="QA allowed").Id;var m=Session.View.Pawns.Single(p=>p.Id==miner);Send(ActionKind.Area,value:(int)AreaAction.Add,target:area,x:m.X-3,z:m.Z-3,x2:m.X+3,z2:m.Z+3);Send(ActionKind.Area,miner,(int)AreaAction.Assign,area);stage=4;}
  if(stage==4&&File.Exists(path+".areaore")){var ids=File.ReadAllLines(path+".areaore").Select(int.Parse).ToArray();inside=ids[0];outside=ids[1];if(!Session.Map.Entities.Any(e=>e.Id==inside)||!Session.Map.Entities.Any(e=>e.Id==outside))return;Send(ActionKind.Designate,value:(int)ColonyTask.Mine,target:inside);Send(ActionKind.Designate,value:(int)ColonyTask.Mine,target:outside);Session.Speed(3);stage=5;}
  if(stage==5&&!Session.Map.Entities.Any(e=>e.Id==inside)){if(!Session.Map.Entities.Any(e=>e.Id==outside))throw new Exception("Miner crossed assigned restriction");waitTick=Session.View.Tick+300;stage=6;}
  if(stage==6&&Session.View.Tick>=waitTick){if(!Session.Map.Entities.Any(e=>e.Id==outside))throw new Exception("Outside ore mined before release");Send(ActionKind.Area,value:(int)AreaAction.Delete,target:area);stage=7;}
  if(stage==7&&!Session.Map.Entities.Any(e=>e.Id==outside)&&Session.Areas.Pawns.First(p=>p.Id==miner).Area==0){Send(ActionKind.Schedule,miner,-1,def:"Sleep");Publish(".sleep","READY");stage=8;Log.Message("[RimCoop POINTS12] Area restricted native miner; deletion released assignment and outside mining");}
  if(stage==8&&File.Exists(path+".slept")){Send(ActionKind.Schedule,miner,-1,def:"Joy");Publish(".joy","READY");stage=9;}
  if(stage==9&&File.Exists(path+".joydone")){Send(ActionKind.Schedule,miner,-1,def:"Work");Publish(".workagain","READY");var p=Session.Research.Projects.Where(p=>p.Category==""&&p.Available).OrderBy(p=>p.Cost).First();project=p.Def;before=p.Progress;Send(ActionKind.Work,researcher,1,def:"Research");Send(ActionKind.Research,value:1,def:project);stage=10;}
  if(stage==10&&Session.Research.Projects.Single(p=>p.Def==project).Progress>before){Publish(".fast","READY");stage=11;Log.Message("[RimCoop POINTS12] Ordinary native research progress observed before QA acceleration");}
  if(stage==11&&Session.Research.Projects.Single(p=>p.Def==project).Finished){Send(ActionKind.Work,researcher,0,def:"Research");Send(ActionKind.Work,cook,1,def:"Cooking");Send(ActionKind.Schedule,cook,-1,def:"Work");Send(ActionKind.Bill,value:(int)BillAction.Add,target:stove,def:"CookMealSimple");stage=12;Log.Message("[RimCoop POINTS12] Native researcher completed selected project");}
  if(stage==12&&Session.Production.Tables.First(t=>t.Id==stove).Bills.Count>0){bill=Session.Production.Tables.First(t=>t.Id==stove).Bills.First().Id;Send(ActionKind.Bill,value:(int)BillAction.Store,target:stove,def:"CookMealSimple",stuff:bill,x:1);Session.Speed(3);stage=13;}
  if(stage==13&&Bill?.Count==0&&Session.Map.Entities.Any(e=>e.Def=="MealSimple")){Session.Speed(0);Send(ActionKind.Bill,value:(int)BillAction.Repeat,target:stove,def:"CookMealSimple",stuff:bill,x:10,z:2);Send(ActionKind.Bill,value:(int)BillAction.Hysteresis,target:stove,def:"CookMealSimple",stuff:bill,x:1,z:3);Send(ActionKind.Bill,value:(int)BillAction.Inclusion,target:stove,def:"CookMealSimple",stuff:bill,x:1,z:1);Send(ActionKind.Bill,value:(int)BillAction.Radius,target:stove,def:"CookMealSimple",stuff:bill,x:77);Send(ActionKind.Bill,value:(int)BillAction.Rename,target:stove,def:"CookMealSimple",stuff:bill,option:"QA meals");stage=14;Log.Message("[RimCoop POINTS12] Native cook completed remotely created bill and produced a meal");}
  if(stage==14&&Bill?.Options.PauseWhenSatisfied==true&&Bill.Options.ResumeAt==3&&Bill.Options.IncludeEquipped&&Bill.Radius==77&&Bill.Label=="QA meals"&&Session.View.Speed==0){saveScope=Session.ConnectionScope;Publish(".save","READY");stage=15;}
  if(stage==15&&File.Exists(path+".saved")&&!Session.HostBusy&&Session.ConnectionScope!=saveScope){saveScope=Session.ConnectionScope;Publish(".load","READY");stage=16;}
  if(stage==16&&File.Exists(path+".loaded")&&!Session.HostBusy&&Session.ConnectionScope!=saveScope&&Bill?.Options.ResumeAt==3&&Bill.Options.PauseWhenSatisfied&&Bill.Options.IncludeEquipped&&Bill.Radius==77){Publish(".done","PASS");Log.Message("[RimCoop POINTS12] PASS client: work, timetable, areas, research completion, production, settings, save/load");Session.Stop();stage=99;Application.Quit();}
 }
}
}
#endif
