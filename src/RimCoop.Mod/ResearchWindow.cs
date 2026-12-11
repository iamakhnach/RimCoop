using System;
using System.Linq;
using RimCoop.Core;
using UnityEngine;
using Verse;
namespace RimCoop {
public sealed class ResearchWindow:Window {
 readonly string scope=Session.ConnectionScope;Vector2 scroll;string search="",category="*";bool finished;
 public ResearchWindow(){doCloseX=true;draggable=true;absorbInputAroundWindow=true;}
 public override Vector2 InitialSize=>new Vector2(Math.Min(850,UI.screenWidth-30),Math.Min(700,UI.screenHeight-30));
 public override void DoWindowContents(Rect r){
  Widgets.Label(new Rect(0,0,r.width,28),CoopUi.T("Ui.ResearchHostSimulation"));
  if(scope!=Session.ConnectionScope){Widgets.Label(new Rect(0,40,r.width,40),CoopUi.T("Ui.WorldChangedReopenResearch"));return;}
  var state=Session.Research;if(state==null||state.Scope!=scope){Widgets.Label(new Rect(0,40,r.width,40),CoopUi.T("Ui.WaitingForResearch"));return;}
  if(!Session.Connected||Session.HostBusy||Session.View?.CanBuild!=true){Widgets.Label(new Rect(0,40,r.width,40),CoopUi.T("Ui.HostHasNotAllowedColony"));return;}
  if(state.Completions.Count>0&&Widgets.ButtonText(new Rect(r.width-275,35,160,28),CoopUi.T("Ui.Completed")+state.Completions.Count+")")){var menu=new System.Collections.Generic.List<FloatMenuOption>();foreach(var c in state.Completions)menu.Add(new FloatMenuOption(CoopUi.T("Ui.Continue")+" "+c.Label,()=>{if(scope==Session.ConnectionScope&&!Session.HostBusy)Session.SendOrder(ActionKind.Research,0,value:2,def:c.Project,option:c.Key);}));Find.WindowStack.Add(new FloatMenu(menu));}
  var active=state.Projects.FirstOrDefault(p=>p.Def==state.Current);Widgets.Label(new Rect(0,35,r.width-285,28),CoopUi.T("Ui.Active")+" "+(active?.Label??CoopUi.T("Ui.None")));
  if(active!=null&&Widgets.ButtonText(new Rect(r.width-105,35,100,28),CoopUi.T("Ui.Stop")))Session.SendOrder(ActionKind.Research,0,value:0,def:active.Def);
  search=Widgets.TextField(new Rect(0,70,r.width-390,28),search);if(Widgets.ButtonText(new Rect(r.width-380,70,180,28),category=="*"?CoopUi.T("Ui.AllCategories"):state.Projects.FirstOrDefault(p=>p.Category==category)?.CategoryLabel??CoopUi.T("Ui.Research"))){var menu=new System.Collections.Generic.List<FloatMenuOption>{new FloatMenuOption(CoopUi.T("Ui.AllCategories"),()=>category="*")};foreach(var g in state.Projects.GroupBy(p=>p.Category)){string key=g.Key;menu.Add(new FloatMenuOption(g.First().CategoryLabel,()=>category=key));}Find.WindowStack.Add(new FloatMenu(menu));}Widgets.CheckboxLabeled(new Rect(r.width-190,70,180,28),CoopUi.T("Ui.ShowCompleted"),ref finished);
  var list=state.Projects.Where(p=>(category=="*"||p.Category==category)&&(finished||!p.Finished)&&(search.Length==0||p.Label.IndexOf(search,StringComparison.OrdinalIgnoreCase)>=0||p.Def.IndexOf(search,StringComparison.OrdinalIgnoreCase)>=0)).ToList();
  var area=new Rect(0,110,r.width,r.height-150);var content=new Rect(0,0,area.width-20,list.Count*65);Widgets.BeginScrollView(area,ref scroll,content);
  for(int i=0;i<list.Count;i++){var p=list[i];float y=i*65;Widgets.Label(new Rect(0,y,content.width-115,28),p.Label+" · "+p.CategoryLabel+" — "+p.Progress.ToString(p.Category==""?"F0":"F2")+" / "+p.Cost.ToString(p.Category==""?"F0":"F2"));Widgets.FillableBar(new Rect(0,y+29,content.width-120,9),Math.Min(1,p.Progress/p.Cost));Widgets.Label(new Rect(0,y+40,content.width-115,24),p.Reason);if(p.Active&&Widgets.ButtonText(new Rect(content.width-105,y,100,28),CoopUi.T("Ui.Stop")))Session.SendOrder(ActionKind.Research,0,value:0,def:p.Def);else if(p.Available&&!p.Active&&Widgets.ButtonText(new Rect(content.width-105,y,100,28),CoopUi.T("Ui.Research")))Session.SendOrder(ActionKind.Research,0,value:1,def:p.Def);}
  Widgets.EndScrollView();Widgets.Label(new Rect(0,r.height-30,r.width,28),Session.CommandStatus);
 }
}
}
