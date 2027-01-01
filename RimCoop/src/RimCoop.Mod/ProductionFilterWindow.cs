using System;
using System.Linq;
using RimCoop.Core;
using UnityEngine;
using Verse;
namespace RimCoop {
public sealed class ProductionFilterWindow:Window {
 readonly string scope=Session.ConnectionScope,map,bill;readonly int table;string search="";Vector2 scroll;
 public ProductionFilterWindow(string map,int table,string bill){this.map=map;this.table=table;this.bill=bill;doCloseX=true;draggable=true;absorbInputAroundWindow=true;}
 public override Vector2 InitialSize=>new Vector2(650,650);
 void Send(BillAction op,ProductionBillView b,string ingredient="",int allowed=0){if(scope==Session.ConnectionScope&&map==Session.View?.Map&&!Session.HostBusy)Session.SendOrder(ActionKind.Bill,0,x:allowed,value:(int)op,def:ingredient.Length>0?ingredient:b.Recipe,stuff:bill,target:table,mapId:map);}
 public override void DoWindowContents(Rect r){
  Widgets.Label(new Rect(0,0,r.width,28),CoopUi.T("Ui.BillIngredientsFixedIngredientsRemain"));var state=Session.Production;
  if(!Session.Connected||Session.HostBusy||Session.View?.CanBuild!=true||scope!=Session.ConnectionScope||state?.Scope!=scope||state.Map!=map){Widgets.Label(new Rect(0,40,r.width,50),CoopUi.T("Ui.WorldChangedOrColonyControl"));return;}
  var b=state.Tables.FirstOrDefault(t=>t.Id==table)?.Bills.FirstOrDefault(b=>b.Id==bill);if(b==null){Widgets.Label(new Rect(0,40,r.width,50),CoopUi.T("Ui.BillNoLongerExists"));return;}
  if(Widgets.ButtonText(new Rect(0,35,150,28),CoopUi.T("Ui.ClearOptional")))Send(BillAction.ClearIngredients,b);
  if(Widgets.ButtonText(new Rect(160,35,150,28),CoopUi.T("Ui.RecipeDefaults")))Send(BillAction.ResetIngredients,b);
  search=Widgets.TextField(new Rect(0,75,r.width,28),search);var items=b.Ingredients.Where(d=>search.Length==0||d.Label.IndexOf(search,StringComparison.OrdinalIgnoreCase)>=0||d.Def.IndexOf(search,StringComparison.OrdinalIgnoreCase)>=0).ToList();
  var area=new Rect(0,115,r.width,r.height-155);Widgets.BeginScrollView(area,ref scroll,new Rect(0,0,area.width-20,items.Count*30));for(int i=0;i<items.Count;i++){var d=items[i];bool on=b.Allowed.Contains(d.Def);if(Widgets.ButtonText(new Rect(0,i*30,area.width-22,28),(on?"✓ ":"   ")+d.Label))Send(BillAction.Ingredient,b,d.Def,on?0:1);}Widgets.EndScrollView();Widgets.Label(new Rect(0,r.height-30,r.width,28),Session.CommandStatus);
 }
}
}
