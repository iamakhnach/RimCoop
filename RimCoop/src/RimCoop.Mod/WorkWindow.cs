using System;
using System.Linq;
using System.Collections.Generic;
using RimCoop.Core;
using UnityEngine;
using Verse;
namespace RimCoop {
public sealed class WorkWindow:Window {
 readonly string scope=Session.ConnectionScope,map=Session.View?.Map??"";bool schedule;string copiedSchedule="";string selectedTime="Anything";Vector2 scroll;
 public WorkWindow(){doCloseX=true;draggable=true;absorbInputAroundWindow=true;}
 public override Vector2 InitialSize=>new Vector2(Math.Min(1050,UI.screenWidth-30),Math.Min(720,UI.screenHeight-30));
 bool Current()=>scope==Session.ConnectionScope&&map==Session.View?.Map&&!Session.HostBusy;
 internal void ShowSchedule()=>schedule=true;
 void Work(int pawn,string def,int value){if(Current())Session.SendOrder(ActionKind.Work,pawn,value:value,def:def,mapId:map);else Session.CommandStatus="World changed; reopen assignments";}
 void Schedule(int pawn,int hour){if(Current())Session.SendOrder(ActionKind.Schedule,pawn,value:hour,def:selectedTime,mapId:map);else Session.CommandStatus="World changed; reopen assignments";}
 public override void DoWindowContents(Rect r){
  Widgets.Label(new Rect(0,0,r.width,28),CoopUi.T("Ui.ColonyAssignmentsConfirmedByThe"));
  if(scope!=Session.ConnectionScope||map!=Session.View?.Map){Widgets.Label(new Rect(0,35,r.width,40),CoopUi.T("Ui.WorldChangedReopenAssignments"));return;}
  var state=Session.Works;if(state==null||state.Scope!=scope||state.Map!=map){Widgets.Label(new Rect(0,35,r.width,40),CoopUi.T("Ui.WaitingForAssignments"));return;}
  if(!Session.Connected||Session.HostBusy||Session.View?.CanOrder!=true){Widgets.Label(new Rect(0,35,r.width,40),CoopUi.T("Ui.HostHasNotAllowedPawn"));return;}
  if(Widgets.ButtonText(new Rect(r.width-290,35,90,30),CoopUi.T("Ui.Policies")))Find.WindowStack.Add(new PawnPolicyWindow());
  if(Widgets.ButtonText(new Rect(r.width-195,35,90,30),CoopUi.T("Ui.Work"))){schedule=false;scroll=Vector2.zero;}
  if(Widgets.ButtonText(new Rect(r.width-95,35,90,30),CoopUi.T("Ui.Schedule"))){schedule=true;scroll=Vector2.zero;}
  if(!schedule){
   if(Widgets.ButtonText(new Rect(0,35,230,30),CoopUi.T("Ui.ManualPriorities")+" "+(state.Manual?CoopUi.T("Ui.On_db3"):CoopUi.T("Ui.Off_da7"))))Session.SendOrder(ActionKind.WorkMode,0,value:state.Manual?0:1,mapId:map);
   Widgets.Label(new Rect(240,35,Math.Max(20,r.width-540),30),state.Manual?CoopUi.T("Ui.1First4LastOff"):CoopUi.T("Ui.ClickToEnableOrDisable"));
  }else{
   if(!state.Times.Any(t=>t.Def==selectedTime))selectedTime=state.Times[0].Def;
   var selected=state.Times.First(t=>t.Def==selectedTime);
   if(Widgets.ButtonText(new Rect(0,35,230,30),CoopUi.T("Ui.Assign")+" "+selected.Label)){var menu=new List<FloatMenuOption>();foreach(var time in state.Times)menu.Add(new FloatMenuOption(time.Label,()=>selectedTime=time.Def));Find.WindowStack.Add(new FloatMenu(menu));}
   Widgets.Label(new Rect(240,35,Math.Max(20,r.width-540),30),CoopUi.T("Ui.SelectAnAssignmentThenAn"));
  }
  float width=schedule?365+24*32:120+state.Work.Count*90;
  var area=new Rect(0,75,r.width,r.height-115);var content=new Rect(0,0,Math.Max(area.width-20,width),60+state.Pawns.Count*32);
  Widgets.BeginScrollView(area,ref scroll,content);
  if(schedule){Widgets.Label(new Rect(0,0,120,52),CoopUi.T("Ui.Colonist"));for(int hour=0;hour<24;hour++)Widgets.Label(new Rect(365+hour*32,20,32,32),hour.ToString());}
  else for(int col=0;col<state.Work.Count;col++)Widgets.Label(new Rect(120+col*90,0,85,58),state.Work[col].Label);
  for(int row=0;row<state.Pawns.Count;row++){
   var pawn=state.Pawns[row];float y=60+row*32;Widgets.Label(new Rect(0,y,115,30),pawn.Name);
   if(schedule){
    if(Widgets.ButtonText(new Rect(120,y,70,29),CoopUi.T("Ui.AllDay")))Schedule(pawn.Id,-1);
    if(Widgets.ButtonText(new Rect(195,y,75,29),CoopUi.T("Ui.Copy")))copiedSchedule=string.Join("\n",pawn.Hours);
    if(copiedSchedule.Length>0&&Widgets.ButtonText(new Rect(275,y,75,29),CoopUi.T("Ui.Paste"))&&Current())Session.SendOrder(ActionKind.ScheduleBatch,pawn.Id,mapId:map,option:copiedSchedule);
    for(int hour=0;hour<24;hour++){var time=state.Times.First(t=>t.Def==pawn.Hours[hour]);var cell=new Rect(365+hour*32,y,30,29);TooltipHandler.TipRegion(cell,time.Label+" · "+hour+":00");if(Widgets.ButtonText(cell,time.Label.Length>0?time.Label.Substring(0,1):"?"))Schedule(pawn.Id,hour);}
   }else for(int col=0;col<state.Work.Count;col++){
    var cell=new Rect(120+col*90,y,85,29);if(pawn.Disabled[col]){Widgets.Label(cell,CoopUi.T("Ui.Unavailable"));continue;}
    int value=pawn.Priorities[col];var work=state.Work[col];if(Widgets.ButtonText(cell,value==0?CoopUi.T("Ui.Off"):state.Manual?value.ToString():CoopUi.T("Ui.On"))){
     if(!state.Manual)Work(pawn.Id,work.Def,value==0?3:0);
     else{var menu=new List<FloatMenuOption>();for(int priority=0;priority<=4;priority++){int p=priority;menu.Add(new FloatMenuOption(p==0?CoopUi.T("Ui.Off"):p+" — "+(p==1?CoopUi.T("Ui.First"):p==4?CoopUi.T("Ui.Last"):CoopUi.T("Ui.Enabled")),()=>Work(pawn.Id,work.Def,p)));}Find.WindowStack.Add(new FloatMenu(menu));}
    }
   }
  }
  Widgets.EndScrollView();Widgets.Label(new Rect(0,r.height-30,r.width,28),Session.CommandStatus);
 }
}
}
