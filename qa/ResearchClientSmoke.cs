#if RIMCOOP_QA
using System;
using System.IO;
using System.Linq;
using RimCoop.Core;
using UnityEngine;
using Verse;
namespace RimCoop {
static class ResearchClientSmoke {
 static int stage;static string project="";static float before,saved;static ResearchWindow? window;static double finish;
 static ResearchProjectView? Project=>Session.Research?.Projects.FirstOrDefault(p=>p.Def==project);
 static void Order(int value,string? def=null)=>Session.SendOrder(ActionKind.Research,0,value:value,def:def??project);
 public static bool Update(string path){
  var s=Session.Research;if(s==null||Session.Works==null)return false;
  if(stage==0){int col=Session.Works.Work.FindIndex(d=>d.Def=="Research");var worker=Session.Works.Pawns.Last(p=>!p.Disabled[col]);GameSmoke.Publish(path+".research",worker.Id.ToString());stage=1;}
  if(stage==1&&File.Exists(path+".researchready")){project=File.ReadAllText(path+".researchready");if(Project?.Available==true){before=Project.Progress;Order(1,"Wall");stage=2;}}
  if(stage==2&&Session.LastOutcome!=null){if(Session.LastOutcome.Accepted)throw new Exception("Unknown research accepted");var blocked=s.Projects.FirstOrDefault(p=>!p.Available&&!p.Finished);if(blocked==null)throw new Exception("No prerequisite regression target");Order(1,blocked.Def);stage=3;}
  if(stage==3&&Session.LastOutcome!=null){if(Session.LastOutcome.Accepted)throw new Exception("Locked research accepted");Order(1);stage=4;}
  if(stage==4&&s.Current==project){Session.RetryLast();stage=5;}
  if(stage==5&&Session.LastOutcome?.Replayed==true){Session.Speed(3);stage=6;}
  if(stage==6&&Project?.Progress>before){Session.Speed(0);Order(0,"Wall");stage=7;}
  if(stage==7&&Session.LastOutcome!=null){if(Session.LastOutcome.Accepted)throw new Exception("Stale stop target accepted");Order(0);stage=8;}
  if(stage==8&&s.Current==""&&Session.View?.Speed==0){saved=Project!.Progress;Order(1);stage=9;}
  if(stage==9&&s.Current==project){if(Project!.Progress!=saved)throw new Exception("Stop erased research progress");Log.Message("[RimCoop CLIENT QA] Research start, native progress, stop, resume, cached retry and invalid orders confirmed");window=new ResearchWindow();Find.WindowStack.Add(window);finish=Time.realtimeSinceStartup+3;stage=10;}
  if(stage==10&&Time.realtimeSinceStartup>=finish){if(GenCommandLine.TryGetCommandLineArg("rimcoopqashot",out string shot))ScreenCapture.CaptureScreenshot(shot.Replace("-map.png","-research.png"));finish=Time.realtimeSinceStartup+2;stage=11;}
  if(stage==11&&Time.realtimeSinceStartup>=finish){window!.Close();Log.Message("[RimCoop CLIENT QA] Research window rendered");stage=12;}
  return stage==12;
 }
 public static bool Restored()=>Session.Research?.Current==project&&Project?.Progress==saved;
}
}
#endif
