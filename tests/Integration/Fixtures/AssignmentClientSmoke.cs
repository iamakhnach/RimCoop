#if RIMCOOP_QA
using System;
using System.IO;
using System.Linq;
using RimCoop.Core;
using UnityEngine;
using Verse;
namespace RimCoop {
static class AssignmentClientSmoke {
 static string saved="";
 public static void SaveState(){var state=Session.Works!;saved=state.Manual+"|"+string.Join(";",state.Pawns.Select(p=>p.Id+":"+string.Join(",",p.Priorities)+":"+string.Join(",",p.Hours)));}
 static int stage,worker,column,ore;static double finish;static WorkWindow? window;
 static WorkerView? Pawn=>Session.Works?.Pawns.FirstOrDefault(p=>p.Id==worker);
 static void Work(int value,string def="Mining",int? actor=null)=>Session.SendOrder(ActionKind.Work,actor??worker,value:value,def:def);
 static void Schedule(int hour,string def)=>Session.SendOrder(ActionKind.Schedule,worker,value:hour,def:def);
 static bool Refused=>Session.LastOutcome?.Accepted==false;
 public static bool Update(string path){
  var state=Session.Works;
  if(state==null)return false;
  if(stage==0){column=state.Work.FindIndex(d=>d.Def=="Mining");if(column<0)throw new Exception("Mining missing from catalogue");worker=state.Pawns.First(p=>!p.Disabled[column]).Id;Session.SendOrder(ActionKind.WorkMode,0,value:1);stage=1;}
  if(stage==1&&state.Manual){Work(4);stage=2;}
  if(stage==2&&Pawn?.Priorities[column]==4){Session.RetryLast();stage=3;}
  if(stage==3&&Session.LastOutcome?.Replayed==true){Log.Message("[RimCoop CLIENT QA] Remote manual priorities and cached work order confirmed");Work(5);stage=4;}
  if(stage==4&&Session.LastOutcome!=null){if(!Refused)throw new Exception("Invalid work priority accepted");Work(1,"Wall");stage=5;}
  if(stage==5&&Session.LastOutcome!=null){if(!Refused)throw new Exception("Unknown work type accepted");Work(1,actor:int.MaxValue);stage=6;}
  if(stage==6&&Session.LastOutcome!=null){if(!Refused)throw new Exception("Unknown worker accepted");Session.SendOrder(ActionKind.WorkMode,0,value:0);stage=7;}
  if(stage==7&&!state.Manual){Work(1);stage=8;}
  if(stage==8&&Session.LastOutcome!=null){if(!Refused)throw new Exception("Manual priority accepted in simple mode");Work(0);stage=9;}
  if(stage==9&&Pawn?.Priorities[column]==0){Work(3);stage=10;}
  if(stage==10&&Pawn?.Priorities[column]==3){Session.SendOrder(ActionKind.WorkMode,0,value:1);stage=11;}
  if(stage==11&&state.Manual){foreach(var pawn in state.Pawns.Where(p=>!p.Disabled[column]))Work(pawn.Id==worker?1:0,actor:pawn.Id);Schedule(-1,"Sleep");stage=12;}
  if(stage==12&&Pawn?.Priorities[column]==1&&Pawn.Hours.All(h=>h=="Sleep")){Schedule(0,"Work");Schedule(23,"Joy");stage=13;}
  if(stage==13&&Pawn?.Hours[0]=="Work"&&Pawn.Hours[23]=="Joy"){Schedule(24,"Work");stage=14;}
  if(stage==14&&Session.LastOutcome!=null){if(!Refused)throw new Exception("Invalid hour accepted");Schedule(0,"Wall");stage=15;}
  if(stage==15&&Session.LastOutcome!=null){if(!Refused)throw new Exception("Invalid timetable definition accepted");
   var disabled=state.Pawns.SelectMany(p=>p.Disabled.Select((d,i)=>new{Pawn=p.Id,Disabled=d,Col=i})).FirstOrDefault(p=>p.Disabled);
   if(disabled!=null){Work(1,state.Work[disabled.Col].Def,disabled.Pawn);stage=16;}else{Log.Message("[RimCoop CLIENT QA] Incapable-work case unavailable in this generated colony");stage=17;}
  }
  if(stage==16&&Session.LastOutcome!=null){if(!Refused)throw new Exception("Incapable work accepted");Log.Message("[RimCoop CLIENT QA] Incapable work rejected");stage=17;}
  if(stage==17){Log.Message("[RimCoop CLIENT QA] Simple/manual modes, schedule hours and invalid assignment checks passed");Schedule(-1,"Work");stage=18;}
  if(stage==18&&Pawn?.Hours.All(h=>h=="Work")==true){GameSmoke.Publish(path+".assign",worker.ToString());stage=19;}
  if(stage==19&&File.Exists(path+".assigntarget")){ore=int.Parse(File.ReadAllText(path+".assigntarget"));if(Session.Map?.Entities.Any(e=>e.Id==ore)==true){Session.SendOrder(ActionKind.Designate,0,value:(int)ColonyTask.Mine,target:ore);Session.Speed(3);stage=20;}}
  if(stage==20&&Session.Map!=null&&!Session.Map.Entities.Any(e=>e.Id==ore)){Session.Speed(0);Schedule(0,"Sleep");Schedule(23,"Joy");stage=21;}
  if(stage==21&&Session.View?.Speed==0&&Pawn?.Hours[0]=="Sleep"&&Pawn.Hours[23]=="Joy"){Log.Message("[RimCoop CLIENT QA] Mining result received after remote worker assignments");window=new WorkWindow();Find.WindowStack.Add(window);finish=Time.realtimeSinceStartup+3;stage=22;}
  if(stage==22&&Time.realtimeSinceStartup>=finish){Shot("work");finish=Time.realtimeSinceStartup+2;stage=23;}
  if(stage==23&&Time.realtimeSinceStartup>=finish){window!.ShowSchedule();finish=Time.realtimeSinceStartup+3;stage=24;}
  if(stage==24&&Time.realtimeSinceStartup>=finish){Shot("schedule");finish=Time.realtimeSinceStartup+2;stage=25;}
  if(stage==25&&Time.realtimeSinceStartup>=finish){window!.Close();Log.Message("[RimCoop CLIENT QA] Work and timetable windows rendered");stage=26;}
  return stage==26;
 }
 static void Shot(string name){if(GenCommandLine.TryGetCommandLineArg("rimcoopqashot",out string shot))ScreenCapture.CaptureScreenshot(shot.Replace("-map.png","-"+name+".png"));}
 public static bool Restored(){var state=Session.Works;return state!=null&&saved==state.Manual+"|"+string.Join(";",state.Pawns.Select(p=>p.Id+":"+string.Join(",",p.Priorities)+":"+string.Join(",",p.Hours)));}
}
}
#endif
