using System;
using System.Linq;
using System.Collections.Generic;
using RimCoop.Core;
using UnityEngine;
using Verse;
namespace RimCoop {
public sealed class AreaWindow:Window {
 readonly string scope=Session.ConnectionScope,map;readonly Action<AreaAction,int> paint;readonly Action<int> show;int selected;string name="Area",color="33EE99";Vector2 areaScroll,pawnScroll;
 public AreaWindow(string map,Action<AreaAction,int> paint,Action<int> show){this.map=map;this.paint=paint;this.show=show;doCloseX=true;draggable=true;absorbInputAroundWindow=true;}
 public override Vector2 InitialSize=>new Vector2(Math.Min(850,UI.screenWidth-30),Math.Min(720,UI.screenHeight-30));
 bool Current()=>scope==Session.ConnectionScope&&map==Session.View?.Map&&!Session.HostBusy&&Session.Connected;
 void Send(AreaAction op,int target=0,int pawn=0,string label="",int x=0){if(Current())Session.SendOrder(ActionKind.Area,pawn,value:(int)op,target:target,def:label,mapId:map,x:x);}
 public override void DoWindowContents(Rect r){
  Widgets.Label(new Rect(0,0,r.width,28),CoopUi.T("Ui.AllowedAreasNativeMovementRestrictions"));
  if(!Current()){Widgets.Label(new Rect(0,40,r.width,40),CoopUi.T("Ui.WorldChangedOrConnectionUnavailable"));return;}
  var state=Session.Areas;if(state?.Scope!=scope||state.Map!=map){Widgets.Label(new Rect(0,40,r.width,40),CoopUi.T("Ui.WaitingForAllowedAreas"));return;}
  name=Widgets.TextField(new Rect(0,35,r.width-240,28),name);
  if(Session.View!.CanBuild&&Widgets.ButtonText(new Rect(r.width-230,35,110,28),CoopUi.T("Ui.CreateArea")))Send(AreaAction.Create,label:name);
  if(Widgets.ButtonText(new Rect(r.width-110,35,105,28),CoopUi.T("Ui.HideOverlay")))show(0);
  var list=new Rect(0,75,r.width,145);Widgets.BeginScrollView(list,ref areaScroll,new Rect(0,0,r.width-20,state.Areas.Count*30));
  for(int i=0;i<state.Areas.Count;i++){var a=state.Areas[i];if(Widgets.ButtonText(new Rect(0,i*30,r.width-22,28),(selected==a.Id?"▶ ":"")+a.Label+(a.Editable?"":" "+CoopUi.T("Ui.BuiltIn")))){selected=a.Id;name=a.Label;color=(((a.Color&255)<<16)|(a.Color&0xFF00)|((a.Color>>16)&255)).ToString("X6");show(a.Id);}}
  Widgets.EndScrollView();var chosen=state.Areas.FirstOrDefault(a=>a.Id==selected);float y=230;
  if(chosen!=null&&chosen.Editable&&Session.View!.CanBuild){
   if(Widgets.ButtonText(new Rect(0,y,110,28),CoopUi.T("Ui.Rename")))Send(AreaAction.Rename,selected,label:name);
   if(Widgets.ButtonText(new Rect(120,y,110,28),CoopUi.T("Ui.AddCells"))){paint(AreaAction.Add,selected);Close();}
   if(Widgets.ButtonText(new Rect(240,y,110,28),CoopUi.T("Ui.RemoveCells"))){paint(AreaAction.Remove,selected);Close();}
   if(Widgets.ButtonText(new Rect(360,y,95,28),CoopUi.T("Ui.Invert")))Send(AreaAction.Invert,selected);
   if(Widgets.ButtonText(new Rect(465,y,95,28),CoopUi.T("Ui.Clear")))Send(AreaAction.Clear,selected);
   if(Widgets.ButtonText(new Rect(570,y,95,28),CoopUi.T("Ui.Delete")))Send(AreaAction.Delete,selected);
  }
  y+=38;
  if(chosen?.Editable==true&&Session.View!.CanBuild){color=Widgets.TextField(new Rect(0,y,110,28),color);if(Widgets.ButtonText(new Rect(120,y,130,28),CoopUi.T("Ui.SetRGBColor"))&&int.TryParse(color,System.Globalization.NumberStyles.HexNumber,System.Globalization.CultureInfo.InvariantCulture,out int rgb))Send(AreaAction.Color,selected,x:rgb);if(Widgets.ButtonText(new Rect(260,y,160,28),CoopUi.T("Ui.CopyCellsFrom"))){var menu=new List<FloatMenuOption>();foreach(var source in state.Areas.Where(a=>a.Id!=selected))menu.Add(new FloatMenuOption(source.Label,()=>Send(AreaAction.Copy,selected,source.Id)));Find.WindowStack.Add(new FloatMenu(menu));}y+=38;}
  Widgets.Label(new Rect(0,y,r.width,45),CoopUi.T("Ui.AssignmentsFollowTheGameS"));y+=48;
  var area=new Rect(0,y,r.width,r.height-y-40);Widgets.BeginScrollView(area,ref pawnScroll,new Rect(0,0,r.width-20,state.Pawns.Count*32));
  for(int i=0;i<state.Pawns.Count;i++){var p=state.Pawns[i];var assigned=state.Areas.FirstOrDefault(a=>a.Id==p.Area);Widgets.Label(new Rect(0,i*32,250,28),p.Name+(p.Respects?"":" · "+CoopUi.T("Ui.TemporarilyIgnored")));
   if(Widgets.ButtonText(new Rect(260,i*32,r.width-285,28),assigned?.Label??CoopUi.T("Ui.Unrestricted"))&&Session.View!.CanOrder){var menu=new List<FloatMenuOption>{new FloatMenuOption(CoopUi.T("Ui.Unrestricted"),()=>Send(AreaAction.Assign,0,p.Id))};foreach(var a in state.Areas)menu.Add(new FloatMenuOption(a.Label,()=>Send(AreaAction.Assign,a.Id,p.Id)));Find.WindowStack.Add(new FloatMenu(menu));}
  }Widgets.EndScrollView();Widgets.Label(new Rect(0,r.height-30,r.width,28),Session.CommandStatus);
 }
}
}
