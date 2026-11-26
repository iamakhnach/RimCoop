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
  Widgets.Label(new Rect(0,0,r.width,28),"Production bills — host queue");if(!Current()||!Session.Connected){Widgets.Label(new Rect(0,40,r.width,40),"World changed or colony control unavailable; reopen bills");return;}
  var state=Session.Production;var t=state?.Scope==scope&&state.Map==map?state.Tables.FirstOrDefault(v=>v.Id==table):null;
  if(t==null){Widgets.Label(new Rect(0,40,r.width,40),"Waiting for work table, or table removed");return;}
  Widgets.Label(new Rect(0,35,r.width,28),t.Label+" · "+(t.Usable?"Operational":"Needs power, fuel or repair")+" · "+t.Bills.Count+" bills");
  search=Widgets.TextField(new Rect(0,70,r.width-135,28),search);
  if(Widgets.ButtonText(new Rect(r.width-125,70,120,28),"Add recipe")){var menu=new List<FloatMenuOption>();foreach(var d in t.Recipes.Where(d=>search.Length==0||d.Label.IndexOf(search,StringComparison.OrdinalIgnoreCase)>=0))menu.Add(new FloatMenuOption(d.Label,()=>Send(BillAction.Add,recipe:d.Def,option:d.Style)));if(menu.Count>0)Find.WindowStack.Add(new FloatMenu(menu));}
  var area=new Rect(0,110,r.width,Math.Min(265,r.height-330));var content=new Rect(0,0,area.width-20,t.Bills.Count*58);Widgets.BeginScrollView(area,ref scroll,content);
  for(int i=0;i<t.Bills.Count;i++){var b=t.Bills[i];float y=i*58;
   if(Widgets.ButtonText(new Rect(0,y,content.width-320,26),(chosen==b.Id?"▶ ":"")+b.Label)){chosen=b.Id;quantity=(b.Mode==2?b.Target:b.Count).ToString();radius=((int)b.Radius).ToString();minSkill=b.MinSkill.ToString();maxSkill=b.MaxSkill.ToString();}
   Widgets.Label(new Rect(0,y+28,content.width-320,26),(b.Suspended?"Suspended · ":"")+(b.Mode==1?"Forever":b.Mode==2?"Until "+b.Target:"Remaining "+b.Count)+(b.Options.State!=""?" · "+b.Options.State+" "+(b.Options.FormingProgress*100).ToString("F0")+"%":""));
   if(Widgets.ButtonText(new Rect(content.width-315,y,90,26),b.Suspended?"Resume":"Suspend"))Send(BillAction.Suspend,b,b.Suspended?0:1);
   if(Widgets.ButtonText(new Rect(content.width-220,y,45,26),"↑"))Send(BillAction.Reorder,b,-1);
   if(Widgets.ButtonText(new Rect(content.width-170,y,45,26),"↓"))Send(BillAction.Reorder,b,1);
   if(Widgets.ButtonText(new Rect(content.width-120,y,115,26),"Delete"))Send(BillAction.Delete,b);
  }Widgets.EndScrollView();float top=area.yMax+10;var selected=t.Bills.FirstOrDefault(b=>b.Id==chosen);if(selected==null){Widgets.Label(new Rect(0,top,r.width,28),"Select a bill to change settings");return;}
  Widgets.Label(new Rect(0,top,100,28),"Quantity");quantity=Widgets.TextField(new Rect(105,top,95,28),quantity);
  if(Widgets.ButtonText(new Rect(210,top,135,28),"Do count")&&int.TryParse(quantity,out int count))Send(BillAction.Repeat,selected,count,0);
  if(Widgets.ButtonText(new Rect(355,top,135,28),"Forever"))Send(BillAction.Repeat,selected,0,1);
  if(selected.CanCount&&Widgets.ButtonText(new Rect(500,top,135,28),"Until target")&&int.TryParse(quantity,out int target))Send(BillAction.Repeat,selected,target,2);
  top+=38;Widgets.Label(new Rect(0,top,100,28),"Ingredients");radius=Widgets.TextField(new Rect(105,top,95,28),radius);
  if(Widgets.ButtonText(new Rect(210,top,135,28),"Set radius")&&int.TryParse(radius,out int rad))Send(BillAction.Radius,selected,rad);
  if(Widgets.ButtonText(new Rect(355,top,135,28),"Best stockpile"))Send(BillAction.Store,selected,0);
  if(Widgets.ButtonText(new Rect(500,top,135,28),"Drop on floor"))Send(BillAction.Store,selected,1);
  top+=38;if(Widgets.ButtonText(new Rect(0,top,200,28),"Worker: "+selected.Options.WorkerLabel)){var menu=new List<FloatMenuOption>{new FloatMenuOption("Anyone",()=>Send(BillAction.Worker,selected,0))};foreach(var p in Session.View!.Pawns.Where(p=>p.Relation==1&&!p.Dead))menu.Add(new FloatMenuOption(p.Name,()=>Send(BillAction.Worker,selected,p.Id)));Find.WindowStack.Add(new FloatMenu(menu));}
  Widgets.Label(new Rect(210,top,75,28),"Skill range");minSkill=Widgets.TextField(new Rect(290,top,65,28),minSkill);maxSkill=Widgets.TextField(new Rect(365,top,65,28),maxSkill);
  if(Widgets.ButtonText(new Rect(440,top,100,28),"Set skills")&&int.TryParse(minSkill,out int min)&&int.TryParse(maxSkill,out int max))Send(BillAction.Skill,selected,min,max);
  if(Widgets.ButtonText(new Rect(550,top,150,28),"Ingredient filter"))Find.WindowStack.Add(new ProductionFilterWindow(map,table,selected.Id));
  if(Widgets.ButtonText(new Rect(710,top,180,28),"More settings"))Find.WindowStack.Add(new ProductionAdvancedWindow(map,table,selected.Id));
  Widgets.Label(new Rect(0,r.height-30,r.width,28),Session.CommandStatus);
 }
}
}
