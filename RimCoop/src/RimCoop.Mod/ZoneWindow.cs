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
  var map=Session.Map;if(map==null||map.Id!=mapId||scope!=Session.ConnectionScope){Widgets.Label(r,CoopUi.T("Ui.WorldChangedReopenZones"));return;}
  Widgets.Label(new Rect(0,0,r.width,28),CoopUi.T("Ui.ZonesTwoClicksChooseOpposite"));
  if(!Session.Connected||Session.View?.CanBuild!=true){Widgets.Label(new Rect(0,35,r.width,30),CoopUi.T("Ui.HostHasNotAllowedColony"));return;}
  if(Widgets.ButtonText(new Rect(0,35,170,30),CoopUi.T("Ui.NewStockpile")))RectOrder(ZoneAction.Stockpile,0);
  if(Widgets.ButtonText(new Rect(180,35,170,30),CoopUi.T("Ui.NewGrowingZone")))RectOrder(ZoneAction.Growing,0);
  float listHeight=Math.Min(150,Math.Max(30,map.Zones.Count*30));
  var listRect=new Rect(0,75,r.width,listHeight);Widgets.BeginScrollView(listRect,ref scroll,new Rect(0,0,r.width-20,map.Zones.Count*30));
  int row=0;foreach(var zone in map.Zones){if(Widgets.ButtonText(new Rect(0,row++*30,r.width-22,28),(zone.Id==selected?"▶ ":"")+zone.Label+" · "+(zone.Kind==1?(Session.ZoneOptions.FirstOrDefault(o=>o.Def==zone.Plant)?.Label??CoopUi.T("Ui.Crop")):((StoragePriority)zone.Priority).ToString()))){selected=zone.Id;rename=zone.Label;search="";hpMin=((int)Math.Round(zone.HpMin*100)).ToString();hpMax=((int)Math.Round(zone.HpMax*100)).ToString();}}
  Widgets.EndScrollView();var chosen=map.Zones.FirstOrDefault(z=>z.Id==selected);float y=85+listHeight;
  if(chosen==null){Widgets.Label(new Rect(0,y,r.width,35),CoopUi.T("Ui.SelectAZoneToEdit"));return;}
  if(Widgets.ButtonText(new Rect(0,y,115,29),CoopUi.T("Ui.Expand")))RectOrder(ZoneAction.Expand,selected);
  if(Widgets.ButtonText(new Rect(125,y,115,29),CoopUi.T("Ui.Shrink")))RectOrder(ZoneAction.Shrink,selected);
  if(Widgets.ButtonText(new Rect(250,y,115,29),CoopUi.T("Ui.DeleteZone")))Send(ZoneAction.Delete);
  y+=35;rename=Widgets.TextField(new Rect(0,y,r.width-125,28),rename);if(Widgets.ButtonText(new Rect(r.width-115,y,115,28),CoopUi.T("Ui.Rename")))Send(ZoneAction.Rename,def:rename);y+=35;
  if(chosen.Kind==1){
   if(Widgets.ButtonText(new Rect(0,y,210,29),CoopUi.T("Ui.Sowing")+" "+(chosen.Sow?CoopUi.T("Ui.Allowed_c3d"):CoopUi.T("Ui.Off_da7"))))Send(ZoneAction.Sow,chosen.Sow?0:1);
   if(Widgets.ButtonText(new Rect(220,y,210,29),CoopUi.T("Ui.Harvest")+" "+(chosen.Harvest?CoopUi.T("Ui.Allowed_c3d"):CoopUi.T("Ui.Off_da7"))))Send(ZoneAction.Harvest,chosen.Harvest?0:1);
  }else{
   if(Widgets.ButtonText(new Rect(0,y,210,29),CoopUi.T("Ui.Priority")+" "+((StoragePriority)chosen.Priority)+" "+CoopUi.T("Ui.Next")))Send(ZoneAction.Priority,(chosen.Priority+1)%6);
   if(Widgets.ButtonText(new Rect(220,y,130,29),CoopUi.T("Ui.AllowAll")))Send(ZoneAction.AllFilter);
   if(Widgets.ButtonText(new Rect(360,y,130,29),CoopUi.T("Ui.ClearFilter")))Send(ZoneAction.ClearFilter);
  }
  y+=35;
  if(chosen.Kind==0){
   if(Widgets.ButtonText(new Rect(r.width-200,y,190,28),CoopUi.T("Ui.AdvancedStorage")))Find.WindowStack.Add(new BuildingWindow(chosen.Id,true));
   Widgets.Label(new Rect(0,y,85,28),CoopUi.T("Ui.Quality"));
   if(Widgets.ButtonText(new Rect(90,y,170,28),CoopUi.T("Ui.Min")+" "+((QualityCategory)chosen.QualityMin))){var menu=new System.Collections.Generic.List<FloatMenuOption>();for(int q=0;q<=chosen.QualityMax;q++){int min=q;menu.Add(new FloatMenuOption(((QualityCategory)q).ToString(),()=>Range(ZoneAction.Quality,min,chosen.QualityMax)));}Find.WindowStack.Add(new FloatMenu(menu));}
   if(Widgets.ButtonText(new Rect(270,y,170,28),CoopUi.T("Ui.Max")+" "+((QualityCategory)chosen.QualityMax))){var menu=new System.Collections.Generic.List<FloatMenuOption>();for(int q=chosen.QualityMin;q<=6;q++){int max=q;menu.Add(new FloatMenuOption(((QualityCategory)q).ToString(),()=>Range(ZoneAction.Quality,chosen.QualityMin,max)));}Find.WindowStack.Add(new FloatMenu(menu));}
   y+=35;Widgets.Label(new Rect(0,y,90,28),CoopUi.T("Ui.HitPoints"));hpMin=Widgets.TextField(new Rect(95,y,65,28),hpMin);hpMax=Widgets.TextField(new Rect(170,y,65,28),hpMax);
   if(Widgets.ButtonText(new Rect(245,y,110,28),CoopUi.T("Ui.ApplyRange"))&&int.TryParse(hpMin,out int minHp)&&int.TryParse(hpMax,out int maxHp))Range(ZoneAction.Hitpoints,minHp,maxHp);
   Widgets.Label(new Rect(365,y,160,28),CoopUi.T("Ui.Current_198")+" "+(chosen.HpMin*100).ToString("F0")+"–"+(chosen.HpMax*100).ToString("F0")+"%");y+=35;
  }
  Widgets.Label(new Rect(0,y,100,28),chosen.Kind==1?CoopUi.T("Ui.PlantType"):CoopUi.T("Ui.ItemFilter"));search=Widgets.TextField(new Rect(105,y,r.width-105,28),search);y+=35;
  var options=Session.ZoneOptions.Where(o=>o.Plant==(chosen.Kind==1)&&(o.Label.IndexOf(search,StringComparison.OrdinalIgnoreCase)>=0||o.Def.IndexOf(search,StringComparison.OrdinalIgnoreCase)>=0)).Take(300).ToList();
  var filterRect=new Rect(0,y,r.width,Math.Max(30,r.height-y-35));Widgets.BeginScrollView(filterRect,ref filterScroll,new Rect(0,0,r.width-20,options.Count*30));row=0;
  foreach(var option in options){bool on=chosen.Kind==1?chosen.Plant==option.Def:chosen.Allowed.Contains(option.Def);if(Widgets.ButtonText(new Rect(0,row++*30,r.width-22,28),(on?"✓ ":"   ")+option.Label))Send(chosen.Kind==1?ZoneAction.Plant:on?ZoneAction.Disallow:ZoneAction.Allow,def:option.Def);}
  Widgets.EndScrollView();Widgets.Label(new Rect(0,r.height-30,r.width,28),Session.CommandStatus);
 }
 Vector2 filterScroll;
}
}
