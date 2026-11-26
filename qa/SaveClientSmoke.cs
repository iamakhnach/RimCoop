#if RIMCOOP_QA
using System;
using System.IO;
using System.Linq;
using RimCoop.Core;
using UnityEngine;
using Verse;
namespace RimCoop {
static class SaveClientSmoke {
 static int stage,marker,savedTick,markerX,markerZ;static string oldScope="",saveScope="",loadScope="";static double finish;
 static bool Denied(string scope,long id,string reason)=>Session.QaResults.Any(o=>o.Scope==scope&&o.Id==id&&!o.Accepted&&o.Reason.StartsWith(reason,StringComparison.Ordinal));
 static bool HasMarker()=>Session.Map!.Entities.Any(e=>e.Id==marker&&e.Def=="Steel"&&e.Count==29&&e.X==markerX&&e.Z==markerZ);
 public static bool Update(string path,int pawnId){
  var view=Session.View;var pawn=view?.Pawns.FirstOrDefault(p=>p.Id==pawnId);
  if(stage==0){AssignmentClientSmoke.SaveState();oldScope=Session.ConnectionScope;GameSmoke.Publish(path+".save","READY");stage=1;}
  if(stage==1&&Session.HostBusy&&Session.ConnectionScope!=oldScope){
   saveScope=Session.ConnectionScope;
   Session.QaSend(new Intent{Scope=oldScope,Id=100000,Map="0",Action=ActionKind.Draft,Pawn=pawnId,Value=1});
   Session.QaSend(new Intent{Scope=saveScope,Id=100001,Map="0",Action=ActionKind.Speed,Value=3});stage=2;
  }
  if(stage==2&&Denied(oldScope,100000,"Expired connection")&&Denied(saveScope,100001,"Host is saving or loading")){Log.Message("[RimCoop CLIENT QA] Busy-world and retired-scope commands rejected");stage=3;}
  if(stage==3&&File.Exists(path+".rollback")&&view?.Scope==saveScope&&Session.Map!=null){
   var data=File.ReadAllLines(path+".rollback").Select(int.Parse).ToArray();marker=data[0];savedTick=data[2];markerX=data[3];markerZ=data[4];
   if(pawn?.Drafted==true&&HasMarker()){Log.Message("[RimCoop CLIENT QA] Connection survived 32-second save; post-save mutation observed");GameSmoke.Publish(path+".load","READY");stage=4;}
  }
  if(stage==4&&AssignmentClientSmoke.Restored()&&ResearchClientSmoke.Restored()&&File.Exists(path+".loaded")&&view!=null&&view.Scope!=saveScope&&!Session.HostBusy&&Session.Map!=null&&pawn?.Drafted==false&&!HasMarker()){
   if(view.Tick>savedTick+120)throw new Exception("Loaded tick was not restored");loadScope=view.Scope;Log.Message("[RimCoop CLIENT QA] Loaded world received with fresh command scope and rolled-back state");
   Session.QaSend(new Intent{Scope=saveScope,Id=100002,Map=view.Map,Action=ActionKind.Draft,Pawn=pawnId,Value=1});stage=5;
  }
  if(stage==5&&Denied(saveScope,100002,"Expired connection")&&pawn?.Drafted==false){Log.Message("[RimCoop CLIENT QA] Old-world action did not mutate loaded pawn");Session.QaDropConnection();stage=6;}
  if(stage==6&&AssignmentClientSmoke.Restored()&&ResearchClientSmoke.Restored()&&Session.Connected&&view!=null&&view.Scope!=loadScope&&Session.Map!=null){Log.Message("[RimCoop CLIENT QA] Automatic reconnect received fresh world and command scope");Session.SendOrder(ActionKind.Draft,pawnId,value:1);stage=7;}
  if(stage==7&&pawn?.Drafted==true){Session.RetryLast();stage=8;}
  if(stage==8&&Session.LastOutcome?.Replayed==true){Session.SendOrder(ActionKind.Draft,pawnId,value:0);Session.Speed(0);stage=9;}
  if(stage==9&&pawn?.Drafted==false&&view?.Speed==0){Log.Message("[RimCoop CLIENT QA] New orders and deduplication work after load/reconnect");if(GenCommandLine.TryGetCommandLineArg("rimcoopqashot",out string shot))ScreenCapture.CaptureScreenshot(shot.Replace("-map.png","-restored.png"));finish=Time.realtimeSinceStartup+3;stage=10;}
  return stage==10&&Time.realtimeSinceStartup>=finish;
 }
}
}
#endif
