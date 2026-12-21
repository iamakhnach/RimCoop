using System;
using System.Collections.Generic;
using System.Linq;
using RimCoop.Core;
using UnityEngine;
using Verse;
namespace RimCoop {
public sealed class ProductionWindow:Window {
 readonly string scope=Session.ConnectionScope,map;readonly int table;Vector2 scroll;string search="",quantity="1",radius="999",minSkill="0",maxSkill="20",chosen="";
 public ProductionWindow(string map,int table){this.map=map;this.table=table;doCloseX=true;draggable=true;absorbInputAroundWindow=true;}
 public override Vector2 InitialSize=>new Vector2(Math.Min(940,UI.screenWidth-30),Math.Min(750,UI.screenHeight-30));
 bool Current()=>scope==Session.ConnectionScope&&map==Session.View?.Map&&!Session.HostBusy&&Session.View.CanBuild;
 void Send(BillAction op,ProductionBillView? bill=null,int x=0,int z=0,string recipe="",string option=""){if(Current())Session.SendOrder(ActionKind.Bill,0,x:x,z:z,value:(int)op,def:bill?.Recipe??recipe,stuff:bill?.Id??"",target:table,mapId:map,option:option);}
 public override void DoWindowContents(Rect r){
  Widgets.Label(new Rect(0,0,r.width,28),CoopUi.T("Ui.ProductionBillsHostQueue"));if(!Current()||!Session.Connected){Widgets.Label(new Rect(0,40,r.width,40),CoopUi.T("Ui.WorldChangedOrColonyControl_2d0"));return;}
  var state=Session.Production;var t=state?.Scope==scope&&state.Map==map?state.Tables.FirstOrDefault(v=>v.Id==table):null;
  if(t==null){Widgets.Label(new Rect(0,40,r.width,40),CoopUi.T("Ui.WaitingForWorkTableOr"));return;}
  Widgets.Label(new Rect(0,35,r.width,28),t.Label+" · "+(t.Usable?CoopUi.T("Ui.Operational"):CoopUi.T("Ui.NeedsPowerFuelOrRepair"))+" · "+t.Bills.Count+" "+CoopUi.T("Ui.Bills_7e2"));
  search=Widgets.TextField(new Rect(0,70,r.width-135,28),search);
  if(Widgets.ButtonText(new Rect(r.width-125,70,120,28),CoopUi.T("Ui.AddRecipe"))){var menu=new List<FloatMenuOption>();foreach(var d in t.Recipes.Where(d=>search.Length==0||d.Label.IndexOf(search,StringComparison.OrdinalIgnoreCase)>=0))menu.Add(new FloatMenuOption(d.Label,()=>Send(BillAction.Add,recipe:d.Def,option:d.Style)));if(menu.Count>0)Find.WindowStack.Add(new FloatMenu(menu));}
  var area=new Rect(0,110,r.width,Math.Min(265,r.height-330));var content=new Rect(0,0,area.width-20,t.Bills.Count*58);Widgets.BeginScrollView(area,ref scroll,content);
  for(int i=0;i<t.Bills.Count;i++){var b=t.Bills[i];float y=i*58;
   if(Widgets.ButtonText(new Rect(0,y,content.width-320,26),(chosen==b.Id?"▶ ":"")+b.Label)){chosen=b.Id;quantity=(b.Mode==2?b.Target:b.Count).ToString();radius=((int)b.Radius).ToString();minSkill=b.MinSkill.ToString();maxSkill=b.MaxSkill.ToString();}
   Widgets.Label(new Rect(0,y+28,content.width-320,26),(b.Suspended?CoopUi.T("Ui.Suspended_e5e")+" ":"")+(b.Mode==1?CoopUi.T("Ui.Forever"):b.Mode==2?CoopUi.T("Ui.Until")+" "+b.Target:CoopUi.T("Ui.Remaining")+" "+b.Count)+(b.Options.State!=""?" · "+b.Options.State+" "+(b.Options.FormingProgress*100).ToString("F0")+"%":""));
   if(Widgets.ButtonText(new Rect(content.width-315,y,90,26),b.Suspended?CoopUi.T("Ui.Resume"):CoopUi.T("Ui.Suspend")))Send(BillAction.Suspend,b,b.Suspended?0:1);
   if(Widgets.ButtonText(new Rect(content.width-220,y,45,26),"↑"))Send(BillAction.Reorder,b,-1);
   if(Widgets.ButtonText(new Rect(content.width-170,y,45,26),"↓"))Send(BillAction.Reorder,b,1);
   if(Widgets.ButtonText(new Rect(content.width-120,y,115,26),CoopUi.T("Ui.Delete")))Send(BillAction.Delete,b);
  }Widgets.EndScrollView();float top=area.yMax+10;var selected=t.Bills.FirstOrDefault(b=>b.Id==chosen);if(selected==null){Widgets.Label(new Rect(0,top,r.width,28),CoopUi.T("Ui.SelectABillToChange"));return;}
  Widgets.Label(new Rect(0,top,100,28),CoopUi.T("Ui.Quantity"));quantity=Widgets.TextField(new Rect(105,top,95,28),quantity);
  if(Widgets.ButtonText(new Rect(210,top,135,28),CoopUi.T("Ui.DoCount"))&&int.TryParse(quantity,out int count))Send(BillAction.Repeat,selected,count,0);
  if(Widgets.ButtonText(new Rect(355,top,135,28),CoopUi.T("Ui.Forever")))Send(BillAction.Repeat,selected,0,1);
  if(selected.CanCount&&Widgets.ButtonText(new Rect(500,top,135,28),CoopUi.T("Ui.UntilTarget"))&&int.TryParse(quantity,out int target))Send(BillAction.Repeat,selected,target,2);
  top+=38;Widgets.Label(new Rect(0,top,100,28),CoopUi.T("Ui.Ingredients"));radius=Widgets.TextField(new Rect(105,top,95,28),radius);
  if(Widgets.ButtonText(new Rect(210,top,135,28),CoopUi.T("Ui.SetRadius"))&&int.TryParse(radius,out int rad))Send(BillAction.Radius,selected,rad);
  if(Widgets.ButtonText(new Rect(355,top,135,28),CoopUi.T("Ui.BestStockpile")))Send(BillAction.Store,selected,0);
  if(Widgets.ButtonText(new Rect(500,top,135,28),CoopUi.T("Ui.DropOnFloor")))Send(BillAction.Store,selected,1);
  top+=38;if(Widgets.ButtonText(new Rect(0,top,200,28),CoopUi.T("Ui.Worker")+" "+Session.Localize(selected.Options.WorkerLabel))){var menu=new List<FloatMenuOption>{new FloatMenuOption(CoopUi.T("Ui.Anyone"),()=>Send(BillAction.Worker,selected,0))};foreach(var p in Session.View!.Pawns.Where(p=>p.Relation==1&&!p.Dead))menu.Add(new FloatMenuOption(p.Name,()=>Send(BillAction.Worker,selected,p.Id)));Find.WindowStack.Add(new FloatMenu(menu));}
  Widgets.Label(new Rect(210,top,75,28),CoopUi.T("Ui.SkillRange"));minSkill=Widgets.TextField(new Rect(290,top,65,28),minSkill);maxSkill=Widgets.TextField(new Rect(365,top,65,28),maxSkill);
  if(Widgets.ButtonText(new Rect(440,top,100,28),CoopUi.T("Ui.SetSkills"))&&int.TryParse(minSkill,out int min)&&int.TryParse(maxSkill,out int max))Send(BillAction.Skill,selected,min,max);
  if(Widgets.ButtonText(new Rect(550,top,150,28),CoopUi.T("Ui.IngredientFilter")))Find.WindowStack.Add(new ProductionFilterWindow(map,table,selected.Id));
  if(Widgets.ButtonText(new Rect(710,top,180,28),CoopUi.T("Ui.MoreSettings")))Find.WindowStack.Add(new ProductionAdvancedWindow(map,table,selected.Id));
  Widgets.Label(new Rect(0,r.height-30,r.width,28),Session.CommandStatus);
 }
}
}
