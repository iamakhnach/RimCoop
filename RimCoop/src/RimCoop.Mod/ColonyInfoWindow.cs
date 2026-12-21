using System;
using System.Linq;
using System.Collections.Generic;
using RimCoop.Core;
using UnityEngine;
using Verse;
namespace RimCoop {
public sealed class ColonyInfoWindow:Window {
 readonly string scope=Session.ConnectionScope,map=Session.View?.Map??"";readonly Action<int,int,int> focus;Vector2 scroll;string search="";int tab;
 public ColonyInfoWindow(Action<int,int,int> focus){this.focus=focus;doCloseX=true;draggable=true;absorbInputAroundWindow=true;}
 public override Vector2 InitialSize=>new Vector2(Math.Min(1000,UI.screenWidth-30),Math.Min(740,UI.screenHeight-30));
 bool Current()=>Session.Connected&&!Session.HostBusy&&scope==Session.ConnectionScope&&map==Session.View?.Map;
 public override void DoWindowContents(Rect r){if(!Current()){Widgets.Label(new Rect(0,0,r.width,60),CoopUi.T("Ui.WorldChangedReopenColonyInformation"));return;}var s=Session.Information;if(s?.Scope!=scope||s.Map!=map){Widgets.Label(new Rect(0,0,r.width,60),CoopUi.T("Ui.WaitingForColonyInformation"));return;}
  Widgets.Label(new Rect(0,0,r.width-40,30),CoopUi.T("Ui.ColonyInformationHostTick")+" "+s.Tick+(s.Truncated?" · "+CoopUi.T("Ui.SomeEntriesOmittedByTransfer"):""));string[] tabs={CoopUi.T("Ui.Resources"),CoopUi.T("Ui.Messages"),CoopUi.T("Ui.Letters"),CoopUi.T("Ui.Alerts"),CoopUi.T("Ui.Threats")};for(int i=0;i<tabs.Length;i++)if(Widgets.ButtonText(new Rect(i*r.width/5,35,r.width/5-5,30),tabs[i])){tab=i;scroll=Vector2.zero;}
  search=Widgets.TextField(new Rect(0,75,r.width,28),search);var list=tab==0?s.Resources:tab==1?s.Messages:tab==2?s.Letters:tab==3?s.Alerts:s.Threats;var rows=list.Where(e=>search.Length==0||e.Label.IndexOf(search,StringComparison.OrdinalIgnoreCase)>=0||e.Text.IndexOf(search,StringComparison.OrdinalIgnoreCase)>=0).ToList();float width=r.width-20;float height=rows.Sum(e=>Math.Max(36,Text.CalcHeight(e.Label+(e.Text.Length>0?"\n"+e.Text:""),Math.Max(100,width-220)))+10);
  Widgets.BeginScrollView(new Rect(0,115,r.width,r.height-165),ref scroll,new Rect(0,0,width,Math.Max(height,r.height-165)));float y=0;foreach(var e in rows){float row=Math.Max(36,Text.CalcHeight(e.Label+(e.Text.Length>0?"\n"+e.Text:""),Math.Max(100,width-220)));Widgets.Label(new Rect(0,y,Math.Max(100,width-220),row),e.Label+(e.Text.Length>0?"\n"+e.Text:""));if(tab==0)Widgets.Label(new Rect(width-200,y,190,30),e.Value.ToString("N0"));else{
   if(tab==2&&Widgets.ButtonText(new Rect(width-210,y,100,30),CoopUi.T("Ui.Read")))Find.WindowStack.Add(new ObjectInfoWindow(0,e.Key));else if(e.Target>0&&Widgets.ButtonText(new Rect(width-210,y,100,30),CoopUi.T("Ui.Details")))Find.WindowStack.Add(new ObjectInfoWindow(e.Target));
   if(e.X>=0&&e.Z>=0&&Widgets.ButtonText(new Rect(width-105,y,100,30),CoopUi.T("Ui.Show"))){focus(e.Target,e.X,e.Z);Close();}
  }y+=row+10;}Widgets.EndScrollView();Widgets.Label(new Rect(0,r.height-40,r.width,35),tab==0?CoopUi.T("Ui.NativeStoredResourceCountsLoose"):Session.CommandStatus);
 }
}
public sealed class ObjectInfoWindow:Window {
 readonly string scope=Session.ConnectionScope,map=Session.View?.Map??"",letter;readonly int target;Vector2 scroll;float next;
 public ObjectInfoWindow(int target,string letter=""){this.target=target;this.letter=letter;doCloseX=true;draggable=true;absorbInputAroundWindow=true;Refresh();}
 public override Vector2 InitialSize=>new Vector2(Math.Min(800,UI.screenWidth-30),Math.Min(740,UI.screenHeight-30));
 bool Current()=>Session.Connected&&!Session.HostBusy&&scope==Session.ConnectionScope&&map==Session.View?.Map;
 void Refresh(){if(!Current())return;Session.SendOrder(ActionKind.Info,0,value:(int)(letter.Length>0?InfoAction.Letter:InfoAction.Object),def:letter,target:target,mapId:map);next=Time.realtimeSinceStartup+3;}
 public override void DoWindowContents(Rect r){if(!Current()){Widgets.Label(new Rect(0,0,r.width,60),CoopUi.T("Ui.WorldChangedReopenDetails"));return;}if(Time.realtimeSinceStartup>=next)Refresh();var s=Session.Details;if(s?.Scope!=scope||s.Map!=map||s.Letter!=(letter.Length>0)||(s.Letter?s.Key!=letter:s.Target!=target)){Widgets.Label(new Rect(0,0,r.width,70),CoopUi.T("Ui.WaitingForObjectInformation")+" "+Session.CommandStatus);return;}
  Widgets.Label(new Rect(0,0,r.width-180,45),s.Label+(s.Truncated?" · "+CoopUi.T("Ui.TextTruncated"):""));if(s.Letter&&s.CanDismiss&&Session.View?.CanBuild==true&&Widgets.ButtonText(new Rect(r.width-175,0,135,30),CoopUi.T("Ui.DismissLetter"))){Session.SendOrder(ActionKind.Info,0,value:(int)InfoAction.DismissLetter,def:letter,mapId:map);Close();}
  float width=r.width-20,height=s.Sections.Sum(e=>(e.Label.Length>0?30:0)+Text.CalcHeight(e.Text,width)+15);Widgets.BeginScrollView(new Rect(0,55,r.width,r.height-100),ref scroll,new Rect(0,0,width,Math.Max(height,r.height-100)));float y=0;foreach(var e in s.Sections){if(e.Label.Length>0){Widgets.Label(new Rect(0,y,width,28),Session.Localize(e.Label));y+=30;}float h=Text.CalcHeight(e.Text,width);Widgets.Label(new Rect(0,y,width,h),e.Text);y+=h+15;}Widgets.EndScrollView();Widgets.Label(new Rect(0,r.height-35,r.width,30),Session.CommandStatus);
 }
}
}
