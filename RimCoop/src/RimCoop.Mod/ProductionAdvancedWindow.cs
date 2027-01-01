using System;
using System.Linq;
using System.Collections.Generic;
using RimCoop.Core;
using UnityEngine;
using Verse;
namespace RimCoop {
public sealed class ProductionAdvancedWindow:Window {
 readonly string scope=Session.ConnectionScope,map,bill;readonly int table;Vector2 scroll;readonly Dictionary<string,string> inputs=new Dictionary<string,string>();
 public ProductionAdvancedWindow(string map,int table,string bill){this.map=map;this.table=table;this.bill=bill;doCloseX=true;draggable=true;absorbInputAroundWindow=true;}
 public override Vector2 InitialSize=>new Vector2(Math.Min(850,UI.screenWidth-30),Math.Min(750,UI.screenHeight-30));
 bool Current()=>scope==Session.ConnectionScope&&map==Session.View?.Map&&!Session.HostBusy&&Session.Connected&&Session.View.CanBuild;
 void Send(BillAction action,ProductionBillView b,int x=0,int z=0,string option="",string def=""){if(Current())Session.SendOrder(ActionKind.Bill,0,x:x,z:z,value:(int)action,def:def.Length>0?def:b.Recipe,stuff:bill,target:table,mapId:map,option:option);}
 string Input(string key,Rect r,string initial){if(!inputs.ContainsKey(key))inputs[key]=initial;return inputs[key]=Widgets.TextField(r,inputs[key]);}
 void Range(ref float y,float width,ProductionBillView b,string title,BillAction op,int min,int max){Widgets.Label(new Rect(0,y,260,28),title+" · "+CoopUi.T("Ui.Current")+" "+min+"–"+max);string a=Input(op+"min",new Rect(270,y,70,28),min.ToString()),c=Input(op+"max",new Rect(350,y,70,28),max.ToString());if(Widgets.ButtonText(new Rect(430,y,110,28),CoopUi.T("Ui.Apply"))&&int.TryParse(a,out int lo)&&int.TryParse(c,out int hi))Send(op,b,lo,hi);y+=36;}
 void Storage(ref float y,ProductionState state,ProductionBillView b,bool counting){var key=counting?b.Options.IncludeKey:b.Options.StoreKey;string current=state.Storage.FirstOrDefault(g=>g.Key==key)?.Label??(counting?CoopUi.T("Ui.AllStorage"):b.Store==1?CoopUi.T("Ui.DropOnFloor"):CoopUi.T("Ui.BestStockpile"));if(Widgets.ButtonText(new Rect(0,y,600,28),(counting?CoopUi.T("Ui.CountProductsIn")+" ":CoopUi.T("Ui.DeliverProductsTo")+" ")+current)){var options=new List<FloatMenuOption>();if(counting)options.Add(new FloatMenuOption(CoopUi.T("Ui.AllStorage"),()=>Send(BillAction.IncludeStorage,b)));else{options.Add(new FloatMenuOption(CoopUi.T("Ui.BestStockpile"),()=>Send(BillAction.Store,b,0)));options.Add(new FloatMenuOption(CoopUi.T("Ui.DropOnFloor"),()=>Send(BillAction.Store,b,1)));}foreach(var g in state.Storage)options.Add(new FloatMenuOption(g.Label,()=>Send(counting?BillAction.IncludeStorage:BillAction.Store,b,counting?0:2,option:g.Key)));Find.WindowStack.Add(new FloatMenu(options));}y+=36;}
 public override void DoWindowContents(Rect r){
  Widgets.Label(new Rect(0,0,r.width,28),CoopUi.T("Ui.ProductionSettingsHostConfirmed"));var state=Session.Production;if(!Current()||state?.Scope!=scope||state.Map!=map){Widgets.Label(new Rect(0,40,r.width,50),CoopUi.T("Ui.WorldChangedOrColonyControl"));return;}var b=state.Tables.FirstOrDefault(t=>t.Id==table)?.Bills.FirstOrDefault(b=>b.Id==bill);if(b==null){Widgets.Label(new Rect(0,40,r.width,50),CoopUi.T("Ui.BillNoLongerExists"));return;}var o=b.Options;
  var area=new Rect(0,40,r.width,r.height-80);Widgets.BeginScrollView(area,ref scroll,new Rect(0,0,r.width-20,1100+o.Special.Count*32));float y=0;
  string label=Input("name",new Rect(0,y,420,28),b.Label);if(Widgets.ButtonText(new Rect(430,y,110,28),CoopUi.T("Ui.Rename")))Send(BillAction.Rename,b,option:label);if(Widgets.ButtonText(new Rect(550,y,110,28),CoopUi.T("Ui.CopyBill")))Send(BillAction.Copy,b);y+=38;
  Widgets.Label(new Rect(0,y,r.width-25,30),CoopUi.T("Ui.Worker")+" "+Session.Localize(o.WorkerLabel)+" · "+CoopUi.T("Ui.State")+" "+(o.State==""?CoopUi.T("Ui.WorkerProduction"):o.State)+" "+(o.FormingProgress*100).ToString("F0")+"%"+(o.BoundWorker.Length>0?" · "+o.BoundWorker:""));y+=36;
  if(Widgets.ButtonText(new Rect(0,y,420,28),CoopUi.T("Ui.WorkerGroup")+" "+Session.Localize(o.WorkerLabel))){var menu=new List<FloatMenuOption>();string[] groups={o.MechanitorOnly?CoopUi.T("Ui.AnyMechanitor"):CoopUi.T("Ui.Anyone"),CoopUi.T("Ui.SlavesOnly"),CoopUi.T("Ui.MechsOnly"),CoopUi.T("Ui.NonMechsOnly")};for(int i=0;i<groups.Length;i++){if(o.MechanitorOnly&&i!=0||i==1&&!ModsConfig.IdeologyActive||(i==2||i==3)&&!o.CanMechs)continue;int mode=i;menu.Add(new FloatMenuOption(groups[i],()=>Send(BillAction.WorkerGroup,b,mode)));}Find.WindowStack.Add(new FloatMenu(menu));}y+=36;
  Storage(ref y,state,b,false);
  if(b.CanCount){Widgets.Label(new Rect(0,y,600,28),CoopUi.T("Ui.CountedProducts")+" "+o.ProductCount+" / "+b.Target+(o.Paused?" · "+CoopUi.T("Ui.ThresholdPause"):""));y+=36;
   string resume=Input("resume",new Rect(430,y,110,28),Math.Max(0,o.ResumeAt).ToString());if(Widgets.ButtonText(new Rect(0,y,420,28),CoopUi.T("Ui.PauseAtTarget")+" "+(o.PauseWhenSatisfied?CoopUi.T("Ui.On_db3"):CoopUi.T("Ui.Off_da7")))&&int.TryParse(resume,out int at))Send(BillAction.Hysteresis,b,o.PauseWhenSatisfied?0:1,at);y+=36;
   Widgets.Label(new Rect(0,y,420,28),CoopUi.T("Ui.ResumeBelowTargetWhenInventory"));resume=Input("resume",new Rect(430,y,110,28),Math.Max(0,o.ResumeAt).ToString());if(Widgets.ButtonText(new Rect(550,y,110,28),CoopUi.T("Ui.Apply"))&&int.TryParse(resume,out int threshold))Send(BillAction.Hysteresis,b,o.PauseWhenSatisfied?1:0,threshold);y+=36;
   if(Widgets.ButtonText(new Rect(0,y,310,28),CoopUi.T("Ui.IncludeEquipped")+" "+o.IncludeEquipped))Send(BillAction.Inclusion,b,1,o.IncludeEquipped?0:1);if(Widgets.ButtonText(new Rect(320,y,310,28),CoopUi.T("Ui.IncludeTainted")+" "+o.IncludeTainted))Send(BillAction.Inclusion,b,2,o.IncludeTainted?0:1);y+=36;
   if(Widgets.ButtonText(new Rect(0,y,600,28),CoopUi.T("Ui.CountOnlyAllowedMaterials")+" "+o.LimitToAllowedStuff))Send(BillAction.Inclusion,b,4,o.LimitToAllowedStuff?0:1);y+=36;Storage(ref y,state,b,true);
   Range(ref y,r.width,b,CoopUi.T("Ui.CountProductHp"),BillAction.ProductHp,(int)Math.Round(o.ProductHpMin*100),(int)Math.Round(o.ProductHpMax*100));Range(ref y,r.width,b,CoopUi.T("Ui.CountProductQuality"),BillAction.ProductQuality,o.ProductQualityMin,o.ProductQualityMax);
  }
  Range(ref y,r.width,b,CoopUi.T("Ui.IngredientHp"),BillAction.IngredientHp,(int)Math.Round(o.IngredientHpMin*100),(int)Math.Round(o.IngredientHpMax*100));Range(ref y,r.width,b,CoopUi.T("Ui.IngredientQuality"),BillAction.IngredientQuality,o.IngredientQualityMin,o.IngredientQualityMax);
  Widgets.Label(new Rect(0,y,650,30),CoopUi.T("Ui.Quality0Awful1Poor"));y+=40;
  Widgets.Label(new Rect(0,y,650,28),CoopUi.T("Ui.SpecialIngredientFilters"));y+=32;foreach(var f in o.Special){if(Widgets.ButtonText(new Rect(0,y,650,28),(f.Allowed?"✓ ":"   ")+f.Label))Send(BillAction.SpecialIngredient,b,f.Allowed?0:1,def:f.Def);y+=32;}
  Widgets.EndScrollView();Widgets.Label(new Rect(0,r.height-30,r.width,28),Session.CommandStatus);
 }
}
}
