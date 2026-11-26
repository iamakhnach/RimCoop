using System;
using System.Linq;
using RimCoop.Core;
using UnityEngine;
using Verse;
using RimWorld;
namespace RimCoop {
public sealed class ZoneWindow:Window {
 readonly Action<ZoneAction,int> rectangle;readonly string mapId;readonly string scope=Session.ConnectionScope;int selected;Vector2 scroll;string search="",rename="",hpMin="0",hpMax="100";
 public ZoneWindow(string mapId,Action<ZoneAction,int> rectangle){this.mapId=mapId;this.rectangle=rectangle;doCloseX=true;closeOnClickedOutside=false;absorbInputAroundWindow=true;}
 public void SelectZone(int id){selected=id;rename=Session.Map?.Zones.FirstOrDefault(z=>z.Id==id)?.Label??"";}
 public override Vector2 InitialSize=>new Vector2(760,660);
 void Send(ZoneAction action,int parameter=0,string def=""){if(scope!=Session.ConnectionScope||mapId!=Session.View?.Map||Session.HostBusy||!Session.Connected||Session.View?.CanBuild!=true)return;Session.SendOrder(ActionKind.Zone,parameter,value:(int)action,def:def,target:selected,mapId:mapId);}
 void Range(ZoneAction action,int min,int max){if(scope==Session.ConnectionScope&&mapId==Session.View?.Map&&!Session.HostBusy)Session.SendOrder(ActionKind.Zone,0,x:min,z:max,value:(int)action,target:selected,mapId:mapId);}
 void RectOrder(ZoneAction action,int zone){if(scope!=Session.ConnectionScope||mapId!=Session.View?.Map||Session.HostBusy||!Session.Connected||Session.View?.CanBuild!=true)return;rectangle(action,zone);Close();}
 public override void DoWindowContents(Rect r){
  var map=Session.Map;if(map==null||map.Id!=mapId||scope!=Session.ConnectionScope){Widgets.Label(r,"World changed; reopen zones");return;}
  Widgets.Label(new Rect(0,0,r.width,28),"Zones — two clicks choose opposite corners (max 4096 cells)");
  if(!Session.Connected||Session.View?.CanBuild!=true){Widgets.Label(new Rect(0,35,r.width,30),"Host has not allowed colony orders");return;}
  if(Widgets.ButtonText(new Rect(0,35,170,30),"New stockpile"))RectOrder(ZoneAction.Stockpile,0);
  if(Widgets.ButtonText(new Rect(180,35,170,30),"New growing zone"))RectOrder(ZoneAction.Growing,0);
  float listHeight=Math.Min(150,Math.Max(30,map.Zones.Count*30));
  var listRect=new Rect(0,75,r.width,listHeight);Widgets.BeginScrollView(listRect,ref scroll,new Rect(0,0,r.width-20,map.Zones.Count*30));
  int row=0;foreach(var zone in map.Zones){if(Widgets.ButtonText(new Rect(0,row++*30,r.width-22,28),(zone.Id==selected?"▶ ":"")+zone.Label+" · "+(zone.Kind==1?(Session.ZoneOptions.FirstOrDefault(o=>o.Def==zone.Plant)?.Label??"Crop"):((StoragePriority)zone.Priority).ToString()))){selected=zone.Id;rename=zone.Label;search="";hpMin=((int)Math.Round(zone.HpMin*100)).ToString();hpMax=((int)Math.Round(zone.HpMax*100)).ToString();}}
  Widgets.EndScrollView();var chosen=map.Zones.FirstOrDefault(z=>z.Id==selected);float y=85+listHeight;
  if(chosen==null){Widgets.Label(new Rect(0,y,r.width,35),"Select a zone to edit its confirmed settings");return;}
  if(Widgets.ButtonText(new Rect(0,y,115,29),"Expand"))RectOrder(ZoneAction.Expand,selected);
  if(Widgets.ButtonText(new Rect(125,y,115,29),"Shrink"))RectOrder(ZoneAction.Shrink,selected);
  if(Widgets.ButtonText(new Rect(250,y,115,29),"Delete zone"))Send(ZoneAction.Delete);
  y+=35;rename=Widgets.TextField(new Rect(0,y,r.width-125,28),rename);if(Widgets.ButtonText(new Rect(r.width-115,y,115,28),"Rename"))Send(ZoneAction.Rename,def:rename);y+=35;
  if(chosen.Kind==1){
   if(Widgets.ButtonText(new Rect(0,y,210,29),"Sowing: "+(chosen.Sow?"allowed":"off")))Send(ZoneAction.Sow,chosen.Sow?0:1);
   if(Widgets.ButtonText(new Rect(220,y,210,29),"Harvest: "+(chosen.Harvest?"allowed":"off")))Send(ZoneAction.Harvest,chosen.Harvest?0:1);
  }else{
   if(Widgets.ButtonText(new Rect(0,y,210,29),"Priority: "+((StoragePriority)chosen.Priority)+" (next)"))Send(ZoneAction.Priority,(chosen.Priority+1)%6);
   if(Widgets.ButtonText(new Rect(220,y,130,29),"Allow all"))Send(ZoneAction.AllFilter);
   if(Widgets.ButtonText(new Rect(360,y,130,29),"Clear filter"))Send(ZoneAction.ClearFilter);
  }
  y+=35;
  if(chosen.Kind==0){
   if(Widgets.ButtonText(new Rect(r.width-200,y,190,28),"Advanced storage…"))Find.WindowStack.Add(new BuildingWindow(chosen.Id,true));
   Widgets.Label(new Rect(0,y,85,28),"Quality");
   if(Widgets.ButtonText(new Rect(90,y,170,28),"Min: "+((QualityCategory)chosen.QualityMin))){var menu=new System.Collections.Generic.List<FloatMenuOption>();for(int q=0;q<=chosen.QualityMax;q++){int min=q;menu.Add(new FloatMenuOption(((QualityCategory)q).ToString(),()=>Range(ZoneAction.Quality,min,chosen.QualityMax)));}Find.WindowStack.Add(new FloatMenu(menu));}
   if(Widgets.ButtonText(new Rect(270,y,170,28),"Max: "+((QualityCategory)chosen.QualityMax))){var menu=new System.Collections.Generic.List<FloatMenuOption>();for(int q=chosen.QualityMin;q<=6;q++){int max=q;menu.Add(new FloatMenuOption(((QualityCategory)q).ToString(),()=>Range(ZoneAction.Quality,chosen.QualityMin,max)));}Find.WindowStack.Add(new FloatMenu(menu));}
   y+=35;Widgets.Label(new Rect(0,y,90,28),"Hit points %");hpMin=Widgets.TextField(new Rect(95,y,65,28),hpMin);hpMax=Widgets.TextField(new Rect(170,y,65,28),hpMax);
   if(Widgets.ButtonText(new Rect(245,y,110,28),"Apply range")&&int.TryParse(hpMin,out int minHp)&&int.TryParse(hpMax,out int maxHp))Range(ZoneAction.Hitpoints,minHp,maxHp);
   Widgets.Label(new Rect(365,y,160,28),"Current: "+(chosen.HpMin*100).ToString("F0")+"–"+(chosen.HpMax*100).ToString("F0")+"%");y+=35;
  }
  Widgets.Label(new Rect(0,y,100,28),chosen.Kind==1?"Plant type":"Item filter");search=Widgets.TextField(new Rect(105,y,r.width-105,28),search);y+=35;
  var options=Session.ZoneOptions.Where(o=>o.Plant==(chosen.Kind==1)&&(o.Label.IndexOf(search,StringComparison.OrdinalIgnoreCase)>=0||o.Def.IndexOf(search,StringComparison.OrdinalIgnoreCase)>=0)).Take(300).ToList();
  var filterRect=new Rect(0,y,r.width,Math.Max(30,r.height-y-35));Widgets.BeginScrollView(filterRect,ref filterScroll,new Rect(0,0,r.width-20,options.Count*30));row=0;
  foreach(var option in options){bool on=chosen.Kind==1?chosen.Plant==option.Def:chosen.Allowed.Contains(option.Def);if(Widgets.ButtonText(new Rect(0,row++*30,r.width-22,28),(on?"✓ ":"   ")+option.Label))Send(chosen.Kind==1?ZoneAction.Plant:on?ZoneAction.Disallow:ZoneAction.Allow,def:option.Def);}
  Widgets.EndScrollView();Widgets.Label(new Rect(0,r.height-30,r.width,28),Session.CommandStatus);
 }
 Vector2 filterScroll;
}
}
