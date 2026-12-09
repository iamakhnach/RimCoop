#if RIMCOOP_QA
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
using RimCoop.Core;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;
namespace RimCoop {
// Compiled only with -p:Qa=true; mutates only an isolated quicktest colony.
static class GameSmoke {
 static double nextReport;static int stage;static double deadline,finishAt,nextPing;static Task<Peer>? joining;static Peer? peer;
 static readonly MapReceiver received=new MapReceiver();static readonly Dictionary<long,Outcome> outcomes=new Dictionary<long,Outcome>();
 static Pawn? meleeRat,finishRat;static bool finishVerified;static Thing? rangedRat;
 static ColonyView? colony;static Thing? item;static Pawn? pawn;static IntVec3 destination;static int itemId;static long prior;static Intent? draft;static string oldScope="",roomToken="",casePath="";
 internal static void Publish(string path,string text){string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";File.WriteAllText(temp,text);if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);}
 static void Connect(){
  string token=Guid.NewGuid().ToString("N");roomToken=token;Session.Host("127.0.0.1",30513,token);Session.AllowControl=true;Session.AllowOrders=true;Session.AllowBuild=true;
  string fp=Session.Fingerprint();joining=Task.Run(()=>Listener.Connect("127.0.0.1",30513,token,fp));nextPing=0;
 }
 static Intent Send(long id,ActionKind action,int value=0,int x=0,int z=0,string? scope=null){
  var c=new Intent{Id=id,Scope=scope??colony!.Scope,Action=action,Map=colony!.Map,Pawn=pawn?.thingIDNumber??0,Value=value,X=x,Z=z};peer!.Send(Kind.Command,IntentWire.Encode(c));return c;
 }
 static bool Result(long id,bool accepted){if(!outcomes.TryGetValue(id,out var r))return false;if(r.Accepted!=accepted)throw new Exception("Unexpected result for "+id+": "+r.Reason);return true;}
 public static void Update(){

  if(GenCommandLine.CommandLineArgPassed("rimcoopqapoints12")||GenCommandLine.CommandLineArgPassed("rimcoopqapoints12client")){Points12Smoke.Update();return;}
  if(GenCommandLine.CommandLineArgPassed("rimcoopqaclient")){ClientSmoke.Update();return;}
  Application.runInBackground=true;
  if(!GenCommandLine.CommandLineArgPassed("rimcoopqa")||stage==99)return;
  try{
   double now=Time.realtimeSinceStartup;
   if(stage==80){if(SaveFixture.Update()){Find.WindowStack.Add(new CoopWindow());stage=81;finishAt=now+3;}return;}
   if(stage==81){if(now>=finishAt){if(GenCommandLine.TryGetCommandLineArg("rimcoopqashot",out string shot))ScreenCapture.CaptureScreenshot(shot);stage=82;finishAt=now+3;}return;}
   if(stage==82){if(now>=finishAt){Session.Stop();stage=99;Log.Message("[RimCoop QA] PASS map, spawn, deletion, pause, draft, move, duplicate, permission, reconnect, expired scope");Application.Quit();}return;}
   if(stage==0){if(Current.ProgramState!=ProgramState.Playing||Find.CurrentMap==null)return;Screen.SetResolution(1280,900,false);Connect();stage=1;deadline=now+100;Log.Message("[RimCoop QA] Host started on generated test colony");}
   if(stage==16&&now>=nextReport){nextReport=now+10;Log.Message("[RimCoop QA] External wait: tick="+Find.TickManager.TicksGame+" forcedPause="+Find.TickManager.ForcePaused+" windows="+string.Join(",",Find.WindowStack.Windows.Select(w=>w.GetType().Name+":"+w.forcePause))+" speed="+Find.TickManager.CurTimeSpeed+" pawn="+pawn?.Position+" job="+pawn?.CurJobDef?.defName+" meleeDead="+meleeRat?.Dead+" meleeDowned="+meleeRat?.Downed+" meleeSpawned="+meleeRat?.Spawned+" corpse="+meleeRat?.Corpse?.thingIDNumber);}
   if(now>deadline)throw new Exception("Timed out in stage "+stage);
   if(joining!=null&&joining.IsCompleted){peer=joining.GetAwaiter().GetResult();joining=null;Log.Message("[RimCoop QA] Socket observer connected");}
   if(peer==null)return;if(!peer.Connected)throw new Exception(peer.Error);
   if(now>=nextPing){nextPing=now+3;peer.Send(Kind.Ping,Array.Empty<byte>());}
   while(peer.Poll(out var f)){
    if(MapWire.IsMessage(f.Kind)){if(received.Accept(f))peer.Send(Kind.MapAck,DeltaWire.Ack(received.Current!));}
    else if(f.Kind==Kind.Snapshot)colony=Wire.Snapshot(f.Payload);
    else if(f.Kind==Kind.CommandResult){var o=IntentWire.Result(f.Payload);outcomes[o.Id]=o;}
   }
   if(stage==1&&received.Current!=null&&colony!=null){
    var v=received.Current;var map=Find.CurrentMap;if(v.Width!=map.Size.x||v.Terrain.Length!=map.Size.x*map.Size.z||v.Palette.Count<1)throw new Exception("Map mismatch");
    Log.Message("[RimCoop QA] Real map received: "+v.Width+"x"+v.Height+", "+v.Entities.Count+" entities");
    item=ThingMaker.MakeThing(ThingDefOf.Steel);item.stackCount=23;var cell=map.AllCells.First(c=>c.Standable(map)&&!map.fogGrid.IsFogged(c));GenSpawn.Spawn(item,cell,map);itemId=item.thingIDNumber;prior=v.Revision;stage=2;
   }
   if(stage==2&&received.Current!=null&&received.Current.Revision>prior&&received.Current.Entities.Any(e=>e.Id==itemId&&e.Count==23)){
    Log.Message("[RimCoop QA] Spawn and stack count replicated");prior=received.Current.Revision;item!.Destroy(DestroyMode.Vanish);stage=3;
   }
   if(stage==3&&received.Current!=null&&received.Current.Revision>prior&&!received.Current.Entities.Any(e=>e.Id==itemId)){
    Log.Message("[RimCoop QA] Deletion replicated");Send(1,ActionKind.Speed,0);stage=4;
   }
   if(stage==4&&Result(1,true)&&Find.TickManager.CurTimeSpeed==TimeSpeed.Paused){
    Log.Message("[RimCoop QA] Remote pause applied to real TickManager");pawn=Find.CurrentMap.mapPawns.AllPawnsSpawned.First(p=>HostOrders.Controllable(p)&&p.workSettings!=null&&!p.WorkTypeIsDisabled(WorkTypeDefOf.Construction)&&!p.WorkTagIsDisabled(WorkTags.Violent));draft=Send(2,ActionKind.Draft,1);stage=8;
   }
   if(stage==8&&Result(2,true)&&pawn!.Drafted){
    Log.Message("[RimCoop QA] Remote draft applied to real colonist");peer.Send(Kind.Command,IntentWire.Encode(draft!));outcomes.Remove(2);stage=9;
   }
   if(stage==9&&Result(2,true)&&outcomes[2].Replayed){
    Log.Message("[RimCoop QA] Duplicate command received cached result");Send(3,ActionKind.Move,x:-1,z:-1);stage=10;
   }
   if(stage==10&&Result(3,false)){
    Log.Message("[RimCoop QA] Invalid destination rejected");var map=Find.CurrentMap;
    destination=map.AllCells.First(c=>c.DistanceToSquared(pawn!.Position)>=16&&c.DistanceToSquared(pawn.Position)<=36&&!map.fogGrid.IsFogged(c)&&c.Standable(map)&&FloatMenuOptionProvider_DraftedMove.PawnCanGoto(pawn,c).Accepted);
    Send(4,ActionKind.Move,x:destination.x,z:destination.z);Send(5,ActionKind.Speed,1);stage=11;
   }
   if(stage==11&&Result(4,true)&&Result(5,true)&&pawn!.Position==destination){
    Log.Message("[RimCoop QA] Real colonist reached remotely ordered destination");Send(6,ActionKind.Speed,0);Session.AllowOrders=false;Send(7,ActionKind.Draft,0);stage=12;
   }
   if(stage==12&&Result(6,true)&&Result(7,false)){
    if(!pawn!.Drafted)throw new Exception("Denied order modified pawn");Log.Message("[RimCoop QA] Revoked pawn permission prevented undraft");Session.AllowOrders=true;Send(8,ActionKind.Draft,0);stage=13;
   }
   if(stage==13&&Result(8,true)&&!pawn!.Drafted){
    Log.Message("[RimCoop QA] Remote undraft applied");oldScope=colony!.Scope;peer.Dispose();peer=null;received.Reset();outcomes.Clear();colony=null;Session.Stop();Connect();stage=5;
   }
   if(stage==5&&received.Current!=null&&colony!=null){
    if(colony.Scope==oldScope)throw new Exception("Connection scope reused");Log.Message("[RimCoop QA] Fresh connection received full live map");Send(1,ActionKind.Draft,1,scope:oldScope);stage=15;
   }
   if(stage==15&&Result(1,false)){
    if(pawn!.Drafted)throw new Exception("Expired command modified pawn");Log.Message("[RimCoop QA] Expired connection command rejected");
    if(GenCommandLine.TryGetCommandLineArg("rimcoopqacase",out casePath)){
     var map=Find.CurrentMap;destination=map.AllCells.First(c=>c.DistanceToSquared(pawn.Position)>=16&&c.DistanceToSquared(pawn.Position)<=36&&!map.fogGrid.IsFogged(c)&&c.Standable(map)&&FloatMenuOptionProvider_DraftedMove.PawnCanGoto(pawn,c).Accepted);
     pawn.workSettings.SetPriority(WorkTypeDefOf.Construction,1);
     var buildCell=map.AllCells.First(c=>c.DistanceToSquared(pawn.Position)>9&&c.DistanceToSquared(pawn.Position)<100&&c.GetThingList(map).Count==0&&GenConstruct.CanPlaceBlueprintAt(ThingDefOf.Wall,c,Rot4.North,map,stuffDef:ThingDefOf.WoodLog).Accepted);
     var wood=ThingMaker.MakeThing(ThingDefOf.WoodLog);wood.stackCount=75;var woodCell=map.AllCells.First(c=>c.DistanceToSquared(buildCell)>0&&c.DistanceToSquared(buildCell)<16&&c.GetThingList(map).Count==0&&c.Standable(map));GenSpawn.Spawn(wood,woodCell,map);wood.SetForbidden(false);
     Publish(casePath,string.Join(Environment.NewLine,new[]{roomToken,pawn.thingIDNumber.ToString(),map.uniqueID.ToString(),destination.x.ToString(),destination.z.ToString(),buildCell.x.ToString(),buildCell.z.ToString()}));stage=16;deadline=now+600;Log.Message("[RimCoop QA] Ready for separate game client");
    }else {Find.WindowStack.Add(new CoopWindow{MapSource=()=>received.Current});stage=6;finishAt=now+5;}
   }
   if(stage==16&&File.Exists(casePath+".combat")&&meleeRat==null){
    var map=Find.CurrentMap;pawn!.skills.GetSkill(SkillDefOf.Shooting).Level=20;pawn.skills.GetSkill(SkillDefOf.Melee).Level=20;
    pawn.equipment.DestroyAllEquipment();pawn.equipment.AddEquipment((ThingWithComps)ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("Gun_BoltActionRifle")));
    var cell=map.AllCells.First(c=>c.DistanceToSquared(pawn.Position)>0&&c.DistanceToSquared(pawn.Position)<=4&&c.Standable(map)&&!map.fogGrid.IsFogged(c)&&pawn.CanReach(c,PathEndMode.Touch,Danger.Deadly));
    meleeRat=PawnGenerator.GeneratePawn(DefDatabase<PawnKindDef>.GetNamed("Rat"));GenSpawn.Spawn(meleeRat,cell,map);Publish(casePath+".target",meleeRat.thingIDNumber.ToString());Log.Message("[RimCoop QA] Melee combat fixture spawned");
   }
   if(stage==16&&File.Exists(casePath+".ranged")&&rangedRat==null){
    var map=Find.CurrentMap;var cell=map.AllCells.First(c=>c.DistanceToSquared(pawn!.Position)>=100&&c.DistanceToSquared(pawn.Position)<=225&&c.Standable(map)&&!map.fogGrid.IsFogged(c)&&GenSight.LineOfSight(pawn.Position,c,map));
    rangedRat=ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("Turret_MiniTurret"),ThingDefOf.Steel);rangedRat.SetFaction(Faction.OfAncientsHostile);GenSpawn.Spawn(rangedRat,cell,map);if(!rangedRat.HostileTo(Faction.OfPlayer))throw new Exception("Ranged fixture is not hostile");Publish(casePath+".rangedtarget",rangedRat.thingIDNumber.ToString());Log.Message("[RimCoop QA] Ranged combat fixture spawned");
   }
   if(stage==16&&File.Exists(casePath+".finish")&&finishRat==null){
    var map=Find.CurrentMap;var cell=map.AllCells.First(c=>c.DistanceToSquared(pawn!.Position)>0&&c.DistanceToSquared(pawn.Position)<=4&&c.Standable(map)&&!map.fogGrid.IsFogged(c)&&pawn.CanReach(c,PathEndMode.Touch,Danger.Deadly));
    finishRat=PawnGenerator.GeneratePawn(DefDatabase<PawnKindDef>.GetNamed("Rat"));GenSpawn.Spawn(finishRat,cell,map);HealthUtility.DamageUntilDowned(finishRat,allowBleedingWounds:false);
    if(finishRat.Dead||!finishRat.Downed)throw new Exception("Cannot prepare downed regression fixture");
    var oldJob=JobMaker.MakeJob(JobDefOf.AttackMelee,finishRat);oldJob.killIncappedTarget=false;
    if(!pawn!.jobs.TryTakeOrderedJob(oldJob)||pawn.CurJobDef!=JobDefOf.AttackMelee)throw new Exception("Cannot prepare prior melee job");
    Publish(casePath+".finishtarget",finishRat.thingIDNumber.ToString());Log.Message("[RimCoop QA] Regression fixture: existing melee job with finish flag false");
   }
   if(stage==16&&finishRat!=null&&!finishVerified&&pawn!.CurJobDef==JobDefOf.AttackMelee&&pawn.CurJob.targetA.Thing==finishRat&&pawn.CurJob.killIncappedTarget){finishVerified=true;Log.Message("[RimCoop QA] Regression: explicit finish flag retained on existing melee job");}
   if(stage==16){WorkFixture.Update(Find.CurrentMap,pawn!,casePath);ZoneFixture.Update(Find.CurrentMap,pawn!,casePath);AssignmentFixture.Update(Find.CurrentMap,casePath);ResearchFixture.Update(Find.CurrentMap,casePath);}
   if(stage==16&&File.Exists(casePath+".save")){
    WorkFixture.Verify();ZoneFixture.Verify(Find.CurrentMap);ResearchFixture.Verify();
    if(File.ReadAllText(casePath+".save")!="READY"||pawn!.Drafted||Find.TickManager.CurTimeSpeed!=TimeSpeed.Paused)throw new Exception("Separate game client verification failed");
    if(finishRat==null||!finishRat.Dead||!finishVerified)throw new Exception("Finish-off regression failed");if(meleeRat==null||!meleeRat.Dead||rangedRat==null||(!rangedRat.Destroyed&&rangedRat.HitPoints>=rangedRat.MaxHitPoints))throw new Exception("Combat was not confirmed on authority");Log.Message("[RimCoop QA] Authority confirmed melee death and ranged damage");if(Session.DeltaTransfers<1)throw new Exception("No delta transfers observed");Log.Message("[RimCoop QA] Map traffic: full="+Session.FullTransfers+", delta="+Session.DeltaTransfers+", fullBytes="+Session.FullBytes+", deltaBytes="+Session.DeltaBytes);var info=File.ReadAllLines(casePath);var builtAt=new IntVec3(int.Parse(info[5]),0,int.Parse(info[6]));if(builtAt.GetThingList(Find.CurrentMap).Any(t=>t.def==ThingDefOf.Wall&&t.Stuff==ThingDefOf.WoodLog))throw new Exception("Constructed wall was not deconstructed on host");Log.Message("[RimCoop QA] Remote wall construction and deconstruction confirmed by colony AI");Log.Message("[RimCoop QA] Separate game client verified against authoritative pawn");peer!.Dispose();peer=null;SaveFixture.Start(casePath,pawn!.thingIDNumber);stage=80;
   }
   if(stage==6&&now>=finishAt){if(GenCommandLine.TryGetCommandLineArg("rimcoopqashot",out string shot))ScreenCapture.CaptureScreenshot(shot);stage=7;finishAt=now+3;}
   if(stage==7&&now>=finishAt){Session.Stop();peer!.Dispose();stage=99;Log.Message("[RimCoop QA] PASS map, spawn, deletion, pause, draft, move, duplicate, permission, reconnect, expired scope");Application.Quit();}
  }catch(Exception e){stage=99;Log.Error("[RimCoop QA] FAIL "+e);peer?.Dispose();Session.Stop();Application.Quit();}
 }
}
}
#endif
