using System;
using System.Linq;
using RimCoop.Core;
using UnityEngine;
using Verse;

namespace RimCoop {
public sealed class PlanetWindow : Window {
 Vector2 mapScroll,objectScroll,questScroll,panelScroll; string caravan="",target="";
 public PlanetWindow(){doCloseX=true;doCloseButton=true;draggable=true;resizeable=true;closeOnClickedOutside=false;}
 public override Vector2 InitialSize=>new Vector2(Math.Min(1320,UI.screenWidth-24),Math.Min(850,UI.screenHeight-24));
 bool Ready=>Session.Connected&&Session.View!=null&&!Session.HostBusy&&Session.View.Scope==Session.ConnectionScope;
 bool Send(WorldAction action,int x=0,int z=0,string def="",string option="",string stuff=""){
  if(!Ready){Session.CommandStatus="World orders unavailable until the host state is ready";return false;}
  Session.SendOrder(ActionKind.World,0,x:x,z:z,value:(int)action,def:def,stuff:stuff,mapId:Session.View!.Map,option:option);return true;
 }
 public override void DoWindowContents(Rect r){
  var state=Session.Planet;
  Widgets.Label(new Rect(0,0,r.width-500,30),CoopUi.T("Ui.WorldMapIndependentColonyView"));
  if(Widgets.ButtonText(new Rect(r.width-490,0,145,28),CoopUi.T("Ui.FormCaravan")))Send(WorldAction.FormCaravan);
  if(Widgets.ButtonText(new Rect(r.width-340,0,145,28),CoopUi.T("Ui.AttachTrade")))Send(WorldAction.ClaimTrade);
  if (state == null || state.Scope != Session.ConnectionScope) {
   Widgets.Label(new Rect(0, 42, r.width, 36), CoopUi.T("Ui.WaitingForWorldDataFrom"));
   LoadingMascot.Draw(new Rect(0, 78, r.width, Mathf.Min(88f, r.height - 108f)), LoadingMascot.Scene.Signal);
   Widgets.Label(new Rect(0, r.height - 30, r.width, 25), Session.CommandStatus);
   return;
  }
  float left=Math.Min(340,r.width*0.28f),right=Math.Min(405,r.width*0.34f),middle=r.width-left-right-20;
  var mapPane=new Rect(0,38,left,r.height-78);Widgets.DrawMenuSection(mapPane);GUI.BeginGroup(mapPane);
  Widgets.Label(new Rect(8,5,left-16,26),CoopUi.T("Ui.ColonyMaps"));
  var maps=state.Maps;Widgets.BeginScrollView(new Rect(8,34,left-16,mapPane.height-42),ref mapScroll,new Rect(0,0,left-38,maps.Count*58));
  for(int i=0;i<maps.Count;i++){var m=maps[i];float y=i*58;if(Widgets.ButtonText(new Rect(0,y,left-42,30),m.Label+(m.Map==Session.View?.Map?" · "+CoopUi.T("Ui.Selected"):"")))Send(WorldAction.SelectMap,option:m.Map);Widgets.Label(new Rect(5,y+31,left-52,22),m.Text);}
  Widgets.EndScrollView();GUI.EndGroup();
  var worldPane=new Rect(left+8,38,middle,r.height-78);Widgets.DrawMenuSection(worldPane);GUI.BeginGroup(worldPane);
  float globeH=Math.Min(245,worldPane.height*0.36f);var globe=new Rect(8,8,worldPane.width-16,globeH);
  var texture = state.Texture.Length > 0 ? Session.VisualImages.Get(state.Texture) : null;
  if (texture != null) GUI.DrawTexture(globe, texture, ScaleMode.ScaleToFit);
  else {
   Widgets.DrawBoxSolid(globe, new Color(0.08f, 0.12f, 0.17f));
   Widgets.Label(new Rect(globe.x + 8, globe.y + 8, globe.width - 16, 40), CoopUi.T("Ui.GeneratingWorldAtlas"));
   LoadingMascot.Draw(new Rect(globe.x + 8, globe.y + 48, globe.width - 16, Mathf.Min(88f, globe.height - 48f)), LoadingMascot.Scene.World);
  }
  Widgets.Label(new Rect(8,globe.yMax+5,worldPane.width-16,25),CoopUi.T("Ui.CaravansAndWorldSites"));
  float listY=globe.yMax+32;Widgets.BeginScrollView(new Rect(8,listY,worldPane.width-16,worldPane.height-listY-8),ref objectScroll,new Rect(0,0,worldPane.width-38,state.Objects.Count*76));
  for(int i=0;i<state.Objects.Count;i++){var o=state.Objects[i];float y=i*76;Widgets.Label(new Rect(0,y,worldPane.width-42,23),Session.Localize(o.Label));Widgets.Label(new Rect(0,y+23,worldPane.width-42,25),o.Text);if(o.Kind==1){if(Widgets.ButtonText(new Rect(0,y+49,78,24),caravan==o.Key?CoopUi.T("Ui.Selected_9a9"):CoopUi.T("Ui.Caravan")))caravan=o.Key;if(Widgets.ButtonText(new Rect(82,y+49,75,24),CoopUi.T("Ui.Stop")))Send(WorldAction.CaravanStop,def:o.Key);if(!string.IsNullOrEmpty(target)&&Widgets.ButtonText(new Rect(161,y+49,85,24),CoopUi.T("Ui.Travel"))){var dest=state.Objects.FirstOrDefault(e=>e.Key==target);if(dest!=null)Send(WorldAction.CaravanMove,dest.Tile,dest.Layer,def:o.Key);}}else if(caravan.Length>0&&Widgets.ButtonText(new Rect(0,y+49,120,24),CoopUi.T("Ui.CaravanActions")))Send(WorldAction.CaravanOptions,def:caravan,option:o.Key);if(o.Kind!=1&&Widgets.ButtonText(new Rect(worldPane.width-144,y+49,132,24),target==o.Key?CoopUi.T("Ui.Destination"):CoopUi.T("Ui.SetDestination")))target=o.Key;}
  Widgets.EndScrollView();GUI.EndGroup();
  var questPane=new Rect(r.width-right,38,right,r.height-78);Widgets.DrawMenuSection(questPane);GUI.BeginGroup(questPane);
  Widgets.Label(new Rect(8,5,right-16,27),CoopUi.T("Ui.Quests"));Widgets.BeginScrollView(new Rect(8,34,right-16,questPane.height*0.42f-34),ref questScroll,new Rect(0,0,right-38,state.Quests.Count*62));
  for(int i=0;i<state.Quests.Count;i++){var q=state.Quests[i];float y=i*62;if(Widgets.ButtonText(new Rect(0,y,right-42,30),Session.Localize(q.Label)))Send(WorldAction.Quest,def:q.Key);Widgets.Label(new Rect(4,y+31,right-50,28),q.Text.Length>100?q.Text.Substring(0,100)+"…":q.Text);}
  Widgets.EndScrollView();
  float py=questPane.height*0.42f;var panel=Session.Native;if(panel!=null&&panel.Scope==Session.ConnectionScope&&panel.Map==Session.View?.Map){Widgets.DrawBoxSolid(new Rect(8,py,right-16,1),Color.gray);Widgets.Label(new Rect(8,py+5,right-16,26),Session.Localize(panel.Label));Widgets.Label(new Rect(8,py+31,right-16,42),panel.Description);
   var body=new Rect(8,py+75,right-16,questPane.height-py-120);Widgets.BeginScrollView(body,ref panelScroll,new Rect(0,0,body.width-20,panel.Rows.Count*54+panel.Options.Count*38));float y=0;
   foreach(var row in panel.Rows){Widgets.Label(new Rect(0,y,body.width-10,23),row.Label+" × "+row.Count);if(row.Text.Length>0)Widgets.Label(new Rect(94,y,body.width-106,23),row.Text);if(Widgets.ButtonText(new Rect(0,y+24,42,25),"−")&&row.Count>row.Min)Send(WorldAction.Amount,row.Count-1,def:panel.Key,option:panel.Revision,stuff:row.Key);if(Widgets.ButtonText(new Rect(46,y+24,42,25),"+")&&row.Count<row.Max)Send(WorldAction.Amount,row.Count+1,def:panel.Key,option:panel.Revision,stuff:row.Key);y+=54;}
   foreach(var option in panel.Options){if(Widgets.ButtonText(new Rect(0,y,body.width-10,32),Session.Localize(option.Label))&&option.Enabled)Send(WorldAction.Invoke,def:option.Key);y+=38;}Widgets.EndScrollView();
   float by=questPane.height-38;if(panel.Kind==1&&target.Length>0&&Widgets.ButtonText(new Rect(8,by-68,right-16,28),CoopUi.T("Ui.SetCaravanRoute"))){var dest=state.Objects.FirstOrDefault(e=>e.Key==target);if(dest!=null)Send(WorldAction.Route,dest.Tile,dest.Layer,def:panel.Key,option:panel.Revision);}
   if(panel.Kind==1&&Widgets.ButtonText(new Rect(8,by,right-16,30),CoopUi.T("Ui.CreateCaravan")))Send(WorldAction.Commit,def:panel.Key,option:panel.Revision);else if(panel.Kind==2&&Widgets.ButtonText(new Rect(8,by,right-16,30),CoopUi.T("Ui.CompleteTrade")))Send(WorldAction.Commit,def:panel.Key,option:panel.Revision);
   if((panel.Kind==1||panel.Kind==2)&&Widgets.ButtonText(new Rect(8,by-34,right-16,28),CoopUi.T("Ui.Cancel")))Send(WorldAction.Cancel,def:panel.Key);
  }else Widgets.Label(new Rect(8,py+12,right-16,60),CoopUi.T("Ui.ChooseAQuestStartCaravan"));
  GUI.EndGroup();
  Widgets.Label(new Rect(0,r.height-30,r.width,26),Session.CommandStatus+(state.Truncated?" · "+CoopUi.T("Ui.WorldListCapped"):""));
 }
}
}
