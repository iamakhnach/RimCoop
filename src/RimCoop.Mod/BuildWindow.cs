using System;
using System.Linq;
using System.Collections.Generic;
using RimCoop.Core;
using UnityEngine;
using Verse;
namespace RimCoop {
public sealed class BuildWindow:Window {
 readonly string scope=Session.ConnectionScope;
 string search="";Vector2 scroll;
 public override Vector2 InitialSize=>new Vector2(Math.Min(700,UI.screenWidth-30),Math.Min(650,UI.screenHeight-30));
 public BuildWindow(){doCloseX=true;draggable=true;}
 void Select(BuildOption option,string stuff){if(scope!=Session.ConnectionScope||Session.HostBusy||Session.View==null){Session.CommandStatus="World changed; reopen Build";Close();return;}Session.BuildChoice=option;Session.BuildStuff=stuff;Session.BuildRotation=0;Session.CommandStatus="Click a map cell to place "+option.Label;Close();}
 public override void DoWindowContents(Rect rect){
  if(scope!=Session.ConnectionScope){Widgets.Label(rect,CoopUi.T("Ui.WorldChangedReopenBuild"));return;}
  Widgets.Label(new Rect(0,0,rect.width,30),CoopUi.T("Ui.BuildAvailableOnTheHost"));search=Widgets.TextField(new Rect(0,35,rect.width,30),search);
  var choices=Session.BuildOptions.Where(o=>search==""||o.Label.IndexOf(search,StringComparison.OrdinalIgnoreCase)>=0||o.Category.IndexOf(search,StringComparison.OrdinalIgnoreCase)>=0).ToList();
  var area=new Rect(0,75,rect.width,rect.height-75);var content=new Rect(0,0,area.width-20,Math.Max(area.height,choices.Count*65));Widgets.BeginScrollView(area,ref scroll,content);
  for(int i=0;i<choices.Count;i++){
   var option=choices[i];float y=i*65;
   Widgets.Label(new Rect(0,y,content.width-115,30),option.Category+" · "+option.Label);
   Widgets.Label(new Rect(0,y+29,content.width-115,30),option.Materials.Count>0?CoopUi.T("Ui.ChooseAMaterial")+" "+option.Width+"×"+option.Height:option.Cost);
   if(Widgets.ButtonText(new Rect(content.width-110,y,110,50),CoopUi.T("Ui.Choose"))){
    if(option.Materials.Count==0)Select(option,"");
    else {var menu=new List<FloatMenuOption>();foreach(var material in option.Materials)menu.Add(new FloatMenuOption(material.Label+" — "+material.Cost,()=>Select(option,material.Def)));Find.WindowStack.Add(new FloatMenu(menu));}
   }
  }Widgets.EndScrollView();
 }
}
}
