#if RIMCOOP_QA
using System;
using System.IO;
using System.Linq;
using RimCoop.Core;
using UnityEngine;
using Verse;
namespace RimCoop {
static class ClientSmoke {
 static CoopWindow? window;static int stage,pawnId,x,z,bx,bz,blueprint,meleeTarget,rangedTarget,finishTarget;static int[] workTargets=Array.Empty<int>();static bool finishDowned;static double nextReport;static string casePath="",map="";static double deadline,finish;
 static bool Marked(int i,TaskMarks flag)=>Session.Map!=null&&Session.Map.Entities.Any(e=>e.Id==workTargets[i]&&(e.Tasks&(ushort)flag)!=0);
 public static void Update(){
  try{
   Application.runInBackground=true;double now=Time.realtimeSinceStartup;
   if(stage==99)return;
   if(stage==0){
    if(Current.ProgramState!=ProgramState.Entry)return;
    if(!GenCommandLine.TryGetCommandLineArg("rimcoopqacase",out casePath)||!File.Exists(casePath))return;
    var data=File.ReadAllLines(casePath);pawnId=int.Parse(data[1]);map=data[2];x=int.Parse(data[3]);z=int.Parse(data[4]);bx=int.Parse(data[5]);bz=int.Parse(data[6]);
    Screen.SetResolution(1280,900,false);Session.Join("127.0.0.1",30513,data[0]);deadline=now+600;stage=1;Log.Message("[RimCoop CLIENT QA] Connecting from main menu in separate process");
   }
   if(now>deadline)throw new Exception("Client timed out in stage "+stage+": "+Session.Status+" "+Session.CommandStatus);
   var view=Session.View;var pawn=view?.Pawns.FirstOrDefault(p=>p.Id==pawnId);
   if(now>=nextReport){nextReport=now+10;Log.Message("[RimCoop CLIENT QA] Progress stage="+stage+" tick="+view?.Tick+" pawn="+pawn?.X+","+pawn?.Z+" destination="+x+","+z+" job="+pawn?.Job+" speed="+view?.Speed+" result="+Session.CommandStatus+" connection="+Session.Status);}
   if(stage==1&&Session.Connected&&Session.Map!=null&&view?.Map==map&&pawn!=null&&pawn.Controllable&&view.CanOrder){
    Session.Map!.Revision+=1000000;Log.Message("[RimCoop CLIENT QA] Deliberately invalidated map baseline");Log.Message("[RimCoop CLIENT QA] Map and controllable colonist received");Session.SendOrder(ActionKind.Draft,pawnId,value:1);stage=2;
   }
   if(stage==2&&pawn!=null&&pawn.Drafted){
    Log.Message("[RimCoop CLIENT QA] Draft confirmed through host snapshot");Session.SendOrder(ActionKind.Move,pawnId,x,z);Session.Speed(1);stage=3;
   }
   if(stage==3&&pawn!=null&&pawn.X==x&&pawn.Z==z){
    Log.Message("[RimCoop CLIENT QA] Movement confirmed through host snapshot");Session.Speed(0);Session.SendOrder(ActionKind.Draft,pawnId,value:0);stage=4;
   }
   if(stage==4&&pawn!=null&&!pawn.Drafted&&view!.Speed==0&&Session.ClientMapRecoveries>0&&Session.ClientDeltaCommits>0){
    Log.Message("[RimCoop CLIENT QA] Delta commits="+Session.ClientDeltaCommits+", successful baseline recovery="+Session.ClientMapRecoveries);
    if(!Session.BuildOptions.Any(o=>o.Def=="Wall"&&o.Materials.Any(m=>m.Def=="WoodLog")))return;
    Session.SendOrder(ActionKind.Build,0,bx,bz,def:"Wall",stuff:"WoodLog");stage=20;
   }
   if(stage==20&&Session.Map!=null){
    var bp=Session.Map.Entities.FirstOrDefault(e=>e.Category==4&&e.X==bx&&e.Z==bz);
    if(bp!=null){blueprint=bp.Id;Log.Message("[RimCoop CLIENT QA] Remote wall blueprint replicated");Session.RetryLast();stage=21;}
   }
   if(stage==21&&Session.LastOutcome?.Replayed==true){
    if(Session.Map!.Entities.Count(e=>e.Category==4&&e.X==bx&&e.Z==bz)!=1)throw new Exception("Duplicate build executed twice");
    Log.Message("[RimCoop CLIENT QA] Duplicate build returned cached result");Session.SendOrder(ActionKind.Cancel,blueprint);stage=22;
   }
   if(stage==22&&Session.Map!=null&&!Session.Map.Entities.Any(e=>e.Id==blueprint)){
    Log.Message("[RimCoop CLIENT QA] Cancelled blueprint removed through delta");Session.SendOrder(ActionKind.Build,0,bx,bz,def:"MissingBuilding",stuff:"WoodLog");stage=23;
   }
   if(stage==23&&Session.LastOutcome!=null){
    if(Session.LastOutcome.Accepted)throw new Exception("Unknown building accepted");Session.SendOrder(ActionKind.Build,0,bx,bz,def:"Wall",stuff:"MissingStuff");stage=24;
   }
   if(stage==24&&Session.LastOutcome!=null){
    if(Session.LastOutcome.Accepted)throw new Exception("Invalid material accepted");Session.SendOrder(ActionKind.Build,0,-1,-1,def:"Wall",stuff:"WoodLog");stage=25;
   }
   if(stage==25&&Session.LastOutcome!=null){
    if(Session.LastOutcome.Accepted)throw new Exception("Out of bounds build accepted");Log.Message("[RimCoop CLIENT QA] Invalid building, material and location rejected");
    Session.SendOrder(ActionKind.Build,0,bx,bz,def:"Wall",stuff:"WoodLog");stage=30;
   }
   if(stage==30&&Session.Map!=null&&Session.Map.Entities.Any(e=>e.Category==4&&e.X==bx&&e.Z==bz)){
    Session.Speed(3);stage=31;
   }
   if(stage==31&&Session.Map!=null&&Session.Map.Entities.Any(e=>e.Category==0&&e.Def=="Wall"&&e.X==bx&&e.Z==bz)){
    Log.Message("[RimCoop CLIENT QA] Blueprint completed by colony AI and replicated as a real wall");Session.Speed(0);stage=32;
   }
   if(stage==32&&view!.Speed==0){GameSmoke.Publish(casePath+".combat","ready");stage=40;}
   if(stage==40&&File.Exists(casePath+".target")){
    meleeTarget=int.Parse(File.ReadAllText(casePath+".target"));
    if(view!.Pawns.Any(p=>p.Id==meleeTarget&&p.Relation==0)){Session.SendOrder(ActionKind.Attack,pawnId,value:1,target:meleeTarget);stage=41;}
   }
   if(stage==41&&Session.LastOutcome!=null){if(Session.LastOutcome.Accepted)throw new Exception("Undrafted pawn attacked");Session.SendOrder(ActionKind.Draft,pawnId,value:1);stage=42;}
   if(stage==42&&pawn!.Drafted){Session.SendOrder(ActionKind.Attack,pawnId,target:pawnId);stage=43;}
   if(stage==43&&Session.LastOutcome!=null){if(Session.LastOutcome.Accepted)throw new Exception("Self attack accepted");Session.SendOrder(ActionKind.Attack,pawnId,target:int.MaxValue);stage=44;}
   if(stage==44&&Session.LastOutcome!=null){if(Session.LastOutcome.Accepted)throw new Exception("Missing target accepted");Log.Message("[RimCoop CLIENT QA] Undrafted, self and missing-target attacks rejected");Session.SendOrder(ActionKind.Attack,pawnId,value:1,target:meleeTarget);stage=45;}
   if(stage==45&&Session.LastOutcome!=null){if(!Session.LastOutcome.Accepted)throw new Exception(Session.LastOutcome.Reason);Session.Speed(3);stage=46;}
   if(stage==46){
    var target=view!.Pawns.FirstOrDefault(p=>p.Id==meleeTarget);
    if(target!=null&&target.Downed&&!finishDowned){finishDowned=true;Log.Message("[RimCoop CLIENT QA] Explicit finish-off command for downed target");Session.SendOrder(ActionKind.Attack,pawnId,value:3,target:meleeTarget);}
    if(Session.Map!.Entities.Any(e=>e.RelatedPawn==meleeTarget)){Log.Message("[RimCoop CLIENT QA] Melee death replicated with matching corpse identity");Session.SendOrder(ActionKind.Stop,pawnId);Session.Speed(0);stage=47;}
   }
   if(stage==47&&view!.Speed==0){GameSmoke.Publish(casePath+".ranged","ready");stage=48;}
   if(stage==48&&File.Exists(casePath+".rangedtarget")){
    rangedTarget=int.Parse(File.ReadAllText(casePath+".rangedtarget"));
    if(Session.Map!.Entities.Any(e=>e.Id==rangedTarget)){Session.SendOrder(ActionKind.Draft,pawnId,value:1);Session.SendOrder(ActionKind.Attack,pawnId,value:2,target:rangedTarget);stage=49;}
   }
   if(stage==49&&Session.LastOutcome!=null){if(!Session.LastOutcome.Accepted)throw new Exception(Session.LastOutcome.Reason);Session.Speed(3);stage=50;}
   if(stage==50&&(Session.Map!.Entities.Any(e=>e.Id==rangedTarget&&e.HitPoints<e.MaxHitPoints))){Log.Message("[RimCoop CLIENT QA] Native ranged attack caused replicated damage");Session.SendOrder(ActionKind.Stop,pawnId);stage=51;}
   if(stage==51&&Session.LastOutcome!=null){if(!Session.LastOutcome.Accepted)throw new Exception("Stop rejected");Log.Message("[RimCoop CLIENT QA] Stop command accepted");Session.Speed(0);Session.SendOrder(ActionKind.Draft,pawnId,value:0);stage=52;}
   if(stage==52&&view!.Speed==0&&!pawn!.Drafted){Session.SendOrder(ActionKind.Draft,pawnId,value:1);stage=53;}
   if(stage==53&&pawn!.Drafted){GameSmoke.Publish(casePath+".finish","ready");stage=54;}
   if(stage==54&&File.Exists(casePath+".finishtarget")){
    finishTarget=int.Parse(File.ReadAllText(casePath+".finishtarget"));if(view!.Pawns.Any(p=>p.Id==finishTarget&&p.Downed)){Session.SendOrder(ActionKind.Attack,pawnId,value:3,target:finishTarget);stage=55;}
   }
   if(stage==55&&Session.LastOutcome!=null){if(!Session.LastOutcome.Accepted)throw new Exception(Session.LastOutcome.Reason);Session.Speed(3);stage=56;}
   if(stage==56&&Session.Map!.Entities.Any(e=>e.RelatedPawn==finishTarget)){Log.Message("[RimCoop CLIENT QA] Finish-off regression passed with replicated corpse");Session.SendOrder(ActionKind.Stop,pawnId);Session.Speed(0);Session.SendOrder(ActionKind.Draft,pawnId,value:0);stage=57;}
   if(stage==57&&view!.Speed==0&&!pawn!.Drafted){GameSmoke.Publish(casePath+".work","ready");stage=60;}
   if(stage==60&&File.Exists(casePath+".worktargets")){
    workTargets=File.ReadAllLines(casePath+".worktargets").Select(int.Parse).ToArray();
    if(workTargets.All(id=>Session.Map!.Entities.Any(e=>e.Id==id))){Session.SendOrder(ActionKind.Designate,0,value:(int)ColonyTask.Mine,target:workTargets[0]);stage=61;}
   }
   if(stage==61&&Marked(0,TaskMarks.Mine)){Session.RetryLast();stage=62;}
   if(stage==62&&Session.LastOutcome?.Replayed==true){Log.Message("[RimCoop CLIENT QA] Mining designation and deduplication replicated");Session.SendOrder(ActionKind.Designate,0,value:(int)ColonyTask.Cancel,target:workTargets[0]);stage=63;}
   if(stage==63&&!Marked(0,TaskMarks.Mine)){
    Log.Message("[RimCoop CLIENT QA] Mining designation cancellation replicated");Session.SendOrder(ActionKind.Designate,0,value:(int)ColonyTask.Mine,target:workTargets[0]);
    Session.SendOrder(ActionKind.Designate,0,value:(int)ColonyTask.Chop,target:workTargets[1]);Session.SendOrder(ActionKind.Designate,0,value:(int)ColonyTask.Harvest,target:workTargets[2]);Session.SendOrder(ActionKind.Designate,0,value:(int)ColonyTask.Cut,target:workTargets[3]);Session.SendOrder(ActionKind.Designate,0,value:(int)ColonyTask.Haul,target:workTargets[4]);Session.SendOrder(ActionKind.Designate,0,value:(int)ColonyTask.Deconstruct,target:workTargets[5]);Session.SendOrder(ActionKind.Designate,0,value:(int)ColonyTask.Forbid,target:workTargets[6]);stage=64;
   }
   if(stage==64&&Marked(0,TaskMarks.Mine)&&Marked(1,TaskMarks.Harvest)&&Marked(2,TaskMarks.Harvest)&&Marked(3,TaskMarks.Cut)&&Marked(4,TaskMarks.Haul)&&Marked(5,TaskMarks.Deconstruct)&&Marked(6,TaskMarks.Forbidden)){
    Log.Message("[RimCoop CLIENT QA] All colony task markers replicated");Session.SendOrder(ActionKind.Designate,0,value:(int)ColonyTask.Unforbid,target:workTargets[6]);stage=65;
   }
   if(stage==65&&!Marked(6,TaskMarks.Forbidden)){Log.Message("[RimCoop CLIENT QA] Forbid and allow state replicated");Session.Speed(3);stage=66;}
   if(stage==66){
    var entities=Session.Map!.Entities;
    bool removed=new[]{0,1,3,5}.All(i=>!entities.Any(e=>e.Id==workTargets[i]));
    bool harvested=!entities.Any(e=>e.Id==workTargets[2]&&(e.Tasks&(ushort)TaskMarks.Harvest)!=0);
    if(removed&&harvested){Log.Message("[RimCoop CLIENT QA] Worker completion and removals received through deltas");Session.Speed(0);stage=67;}
   }
   if(stage==67&&ZoneClientSmoke.Update(casePath)&&AssignmentClientSmoke.Update(casePath)&&ResearchClientSmoke.Update(casePath)){window=new CoopWindow();window.SelectPawn(pawnId);Find.WindowStack.Add(window);stage=5;finish=now+4;}
   if(stage==5&&now>=finish){if(window!.SelectedPawn!=pawnId)throw new Exception("Pawn selection lost during initial map rendering");if(GenCommandLine.TryGetCommandLineArg("rimcoopqashot",out string shot))ScreenCapture.CaptureScreenshot(shot);stage=6;finish=now+3;}
   if(stage==6&&now>=finish&&SaveClientSmoke.Update(casePath,pawnId)){GameSmoke.Publish(casePath+".done","PASS");Log.Message("[RimCoop CLIENT QA] PASS separate game client: map, draft, move, pause, undraft");stage=99;Session.Stop();Application.Quit();}
  }catch(Exception e){if(casePath!="")GameSmoke.Publish(casePath+".done","FAIL "+e.Message);stage=99;Log.Error("[RimCoop CLIENT QA] FAIL "+e);Session.Stop();Application.Quit();}
 }
}
}
#endif
