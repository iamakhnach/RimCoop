using System;
using System.Linq;
using System.Collections.Generic;
using RimCoop.Core;
using UnityEngine;
using Verse;
namespace RimCoop {
public sealed class PawnCareWindow:Window {
 readonly string scope=Session.ConnectionScope,map=Session.View?.Map??"";readonly int pawn;Vector2 scroll;int tab;string search="";float nextRefresh;PawnCareState? observed;readonly List<CareOptionView> options=new List<CareOptionView>();
 public PawnCareWindow(int pawn){this.pawn=pawn;doCloseX=true;draggable=true;absorbInputAroundWindow=true;Send(PawnCareAction.Inspect);}
 public override Vector2 InitialSize=>new Vector2(Math.Min(1050,UI.screenWidth-30),Math.Min(780,UI.screenHeight-30));
 bool Current()=>Session.Connected&&!Session.HostBusy&&scope==Session.ConnectionScope&&map==Session.View?.Map&&Session.View.CanOrder;
 void Send(PawnCareAction op,int target=0,string key="",int x=0,int z=0){if(Current()){Session.SendOrder(ActionKind.PawnCare,pawn,x:x,z:z,value:(int)op,def:key,target:target,mapId:map);nextRefresh=Time.realtimeSinceStartup+2;}}
 public override void DoWindowContents(Rect r){
  if(!Current()){Widgets.Label(new Rect(0,0,r.width,70),CoopUi.T("Ui.WorldChangedOrPawnOrders"));return;}
  var s=Session.Care;if(s?.Scope!=scope||s.Map!=map||s.Pawn!=pawn)s=null;
  if(s!=null&&!ReferenceEquals(s,observed)){observed=s;if(s.Options.Count>0){options.Clear();options.AddRange(s.Options);}}
  if(Time.realtimeSinceStartup>=nextRefresh)Send(PawnCareAction.Inspect);
  Widgets.Label(new Rect(0,0,r.width-40,28),(s?.Name??CoopUi.T("Ui.Pawn"))+" — "+CoopUi.T("Ui.InventoryAndCare"));
  string[] tabs={CoopUi.T("Ui.GearInventory"),CoopUi.T("Ui.FoodHealth"),CoopUi.T("Ui.Interactions"),CoopUi.T("Ui.Operations")};for(int i=0;i<tabs.Length;i++){int n=i;if(Widgets.ButtonText(new Rect(i*175,35,170,30),tabs[i])){tab=n;scroll=Vector2.zero;}}
  if(s==null){Widgets.Label(new Rect(0,80,r.width,50),CoopUi.T("Ui.WaitingForHost"));return;}
  float y=0;var viewport=new Rect(0,80,r.width,r.height-130);float width=viewport.width-20;float height=tab==0?s.Items.Count*42+35:tab==1?Math.Max(300,120+s.Health.Split('\n').Length*25):tab==2?90+Math.Max(options.Count*36,250*36):80+s.Operations.Count*40+s.Dialogs.Count*170;
  Widgets.BeginScrollView(viewport,ref scroll,new Rect(0,0,width,height));
  if(tab==0){Widgets.Label(new Rect(0,y,width,30),CoopUi.T("Ui.CarriedMass")+" "+s.Load);y+=35;foreach(var item in s.Items){Widgets.Label(new Rect(0,y,Math.Max(100,width-380),35),(item.Container==0?CoopUi.T("Ui.Equipment")+" ":item.Container==1?CoopUi.T("Ui.Apparel")+" ":CoopUi.T("Ui.Inventory_ce6")+" ")+item.Label+" · "+item.Hp+"/"+item.MaxHp+(item.Locked?" · "+CoopUi.T("Ui.Locked"):item.Forced?" · "+CoopUi.T("Ui.Forced"):""));if(item.Forced&&Widgets.ButtonText(new Rect(width-365,y,110,32),CoopUi.T("Ui.Unforce")))Send(PawnCareAction.ReleaseForcedApparel,item.Id);if(item.CanEat&&Widgets.ButtonText(new Rect(width-250,y,115,32),CoopUi.T("Ui.Consume")))Send(PawnCareAction.EatHeld,item.Id);if(item.CanDrop&&Widgets.ButtonText(new Rect(width-125,y,120,32),item.Container==1?CoopUi.T("Ui.Remove"):CoopUi.T("Ui.Drop")))Send(PawnCareAction.Drop,item.Id);y+=42;}}
  else if(tab==1){Widgets.Label(new Rect(0,y,width,30),CoopUi.T("Ui.Food")+" "+s.Food+" · "+CoopUi.T("Ui.Rest")+" "+s.Rest+" · "+CoopUi.T("Ui.Job")+" "+Session.Localize(s.Job));y+=35;Widgets.Label(new Rect(0,y,width,Math.Max(200,height-40)),string.IsNullOrEmpty(s.Health)?CoopUi.T("Ui.NoVisibleHealthConditions"):s.Health);}
  else if(tab==2){search=Widgets.TextField(new Rect(0,y,width-150,28),search);if(Widgets.ButtonText(new Rect(width-145,y,140,28),CoopUi.T("Ui.ClearMenu")))options.Clear();y+=36;if(options.Count>0){foreach(var o in options){if(o.Enabled){if(Widgets.ButtonText(new Rect(0,y,width,32),Session.Localize(o.Label))){Send(PawnCareAction.Invoke,key:o.Key);options.Clear();break;}}else Widgets.Label(new Rect(0,y,width,32),Session.Localize(o.Label));y+=36;}}else{
   Widgets.Label(new Rect(0,y,width,30),CoopUi.T("Ui.ChooseAnItemOrPatient"));y+=35;
   var targets=new Dictionary<int,string>();if(Session.Map?.Id==map)foreach(var e in Session.Map.Entities)targets[e.Id]=e.Label;if(Session.View?.Map==map)foreach(var p in Session.View.Pawns)targets[p.Id]=p.Name;
   foreach(var target in targets.Where(t=>search.Length==0||t.Value.IndexOf(search,StringComparison.OrdinalIgnoreCase)>=0).OrderBy(t=>t.Value).Take(200)){if(Widgets.ButtonText(new Rect(0,y,width,32),target.Value+" (#"+target.Key+")"))Send(PawnCareAction.Options,target.Key);y+=36;}
  }}else{
   if(Widgets.ButtonText(new Rect(0,y,250,30),CoopUi.T("Ui.AddNativeMedicalOperation"))){tab=2;options.Clear();Send(PawnCareAction.Options,x:1);}y+=40;
   foreach(var b in s.Operations){Widgets.Label(new Rect(0,y,width-310,32),b.Label+(b.Suspended?" · "+CoopUi.T("Ui.Suspended"):""));if(Widgets.ButtonText(new Rect(width-305,y,110,30),b.Suspended?CoopUi.T("Ui.Resume"):CoopUi.T("Ui.Suspend")))Send(PawnCareAction.SuspendOperation,key:b.Key,x:b.Suspended?0:1);if(Widgets.ButtonText(new Rect(width-190,y,35,30),"↑"))Send(PawnCareAction.ReorderOperation,key:b.Key,x:-1);if(Widgets.ButtonText(new Rect(width-150,y,35,30),"↓"))Send(PawnCareAction.ReorderOperation,key:b.Key,x:1);if(Widgets.ButtonText(new Rect(width-110,y,105,30),CoopUi.T("Ui.Cancel")))Send(PawnCareAction.CancelOperation,key:b.Key);y+=40;}
  }
  Widgets.EndScrollView();
  Widgets.Label(new Rect(0,r.height-40,r.width,35),Session.CommandStatus);
  // Dialogs have their own window so a native forced pause remains actionable on every tab.
  foreach(var d in s.Dialogs){if(Widgets.ButtonText(new Rect(r.width-210,0,170,28),CoopUi.T("Ui.HostConfirmation"))){Find.WindowStack.Add(new PawnCareConfirmation(scope,map,pawn,d));}break;}
 }
}
public sealed class PawnCareConfirmation:Window {
 readonly string scope,map;readonly int pawn;readonly CareDialogView dialog;Vector2 scroll;string amount;
 public PawnCareConfirmation(string scope,string map,int pawn,CareDialogView dialog){this.scope=scope;this.map=map;this.pawn=pawn;this.dialog=dialog;amount=dialog.Min.ToString();doCloseX=true;draggable=true;absorbInputAroundWindow=true;}
 public override Vector2 InitialSize=>new Vector2(Math.Min(650,UI.screenWidth-30),Math.Min(500,UI.screenHeight-30));
 public override void DoWindowContents(Rect r){if(scope!=Session.ConnectionScope||map!=Session.View?.Map||Session.Care?.Dialogs.Any(d=>d.Key==dialog.Key)!=true){Widgets.Label(new Rect(0,0,r.width,50),CoopUi.T("Ui.ConfirmationClosedOrWorldChanged"));return;}var view=new Rect(0,0,r.width-20,Math.Max(r.height-120,Text.CalcHeight(dialog.Text,r.width-20)));Widgets.BeginScrollView(new Rect(0,0,r.width,r.height-120),ref scroll,view);Widgets.Label(view,dialog.Text);Widgets.EndScrollView();if(dialog.Slider){Widgets.Label(new Rect(0,r.height-110,r.width,25),CoopUi.T("Ui.Amount")+dialog.Min+"–"+dialog.Max+")");amount=Widgets.TextField(new Rect(0,r.height-80,150,28),amount);}var buttons=new[]{Session.Localize(dialog.A),Session.Localize(dialog.B),Session.Localize(dialog.C)};for(int i=0;i<buttons.Length;i++){int button=i;if(buttons[i].Length==0)continue;if(Widgets.ButtonText(new Rect(i*r.width/3,r.height-40,r.width/3-5,30),buttons[i])){int value=0;if(dialog.Slider&&button==0&&(!int.TryParse(amount,out value)||value<dialog.Min||value>dialog.Max))continue;if(!Session.Connected||Session.HostBusy||Session.View?.CanOrder!=true)continue;Session.SendOrder(ActionKind.PawnCare,pawn,x:button,z:value,value:(int)PawnCareAction.Dialog,def:dialog.Key,mapId:map);Close();}}}
}
}
