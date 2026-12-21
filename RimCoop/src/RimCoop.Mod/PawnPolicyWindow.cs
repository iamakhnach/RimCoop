using System;
using System.Linq;
using System.Collections.Generic;
using RimCoop.Core;
using UnityEngine;
using Verse;
namespace RimCoop {
public sealed class PawnPolicyWindow:Window {
 readonly string scope=Session.ConnectionScope,map=Session.View?.Map??"";Vector2 scroll;string search="";
 static string[] medical=>new[]{CoopUi.T("Ui.NoCare"),CoopUi.T("Ui.NoMedicine"),CoopUi.T("Ui.HerbalOrWorse"),CoopUi.T("Ui.NormalOrWorse"),CoopUi.T("Ui.BestAvailable")};static string[] hostility=>new[]{CoopUi.T("Ui.Ignore"),CoopUi.T("Ui.Attack"),CoopUi.T("Ui.Flee")};
 public PawnPolicyWindow(){doCloseX=true;draggable=true;absorbInputAroundWindow=true;}
 public override Vector2 InitialSize=>new Vector2(Math.Min(1150,UI.screenWidth-30),Math.Min(700,UI.screenHeight-30));
 bool Current()=>scope==Session.ConnectionScope&&map==Session.View?.Map&&!Session.HostBusy&&Session.Connected&&Session.View.CanOrder;
 void Send(PawnPolicyAction op,int pawn,string key="",int value=0){if(Current())Session.SendOrder(ActionKind.PawnPolicy,pawn,x:value,value:(int)op,def:key,mapId:map);}
 void Choice(Rect cell,PawnPolicyState state,PawnPolicyView pawn,PawnPolicyAction op,string key){if(key==""){Widgets.Label(cell,CoopUi.T("Ui.Unavailable"));return;}var current=state.Choices.FirstOrDefault(c=>c.Key==key);if(Widgets.ButtonText(cell,current?.Label??CoopUi.T("Ui.Waiting"))){var menu=new List<FloatMenuOption>();foreach(var c in state.Choices.Where(c=>c.Kind==(int)op-1))menu.Add(new FloatMenuOption(c.Label,()=>Send(op,pawn.Id,c.Key)));Find.WindowStack.Add(new FloatMenu(menu));}}
 public override void DoWindowContents(Rect r){
  Widgets.Label(new Rect(0,0,r.width,28),CoopUi.T("Ui.PawnPoliciesNativeColonySettings"));if(!Current()){Widgets.Label(new Rect(0,40,r.width,50),CoopUi.T("Ui.WorldChangedOrPawnControl"));return;}
  var state=Session.Policies;if(state?.Scope!=scope||state.Map!=map){Widgets.Label(new Rect(0,40,r.width,40),CoopUi.T("Ui.WaitingForPawnPolicies"));return;}
  if(Session.View?.CanBuild==true&&Widgets.ButtonText(new Rect(r.width-160,0,150,28),CoopUi.T("Ui.EditPolicies")))Find.WindowStack.Add(new PolicyEditorWindow());
  search=Widgets.TextField(new Rect(0,35,r.width,28),search);var rows=state.Pawns.Where(p=>search.Length==0||p.Name.IndexOf(search,StringComparison.OrdinalIgnoreCase)>=0).ToList();
  var area=new Rect(0,75,r.width,r.height-150);var content=new Rect(0,0,1370,45+rows.Count*36);Widgets.BeginScrollView(area,ref scroll,content);
  string[] headers={CoopUi.T("Ui.Pawn"),CoopUi.T("Ui.Food_35b"),CoopUi.T("Ui.Apparel_634"),CoopUi.T("Ui.Drugs"),CoopUi.T("Ui.MedicalCare"),CoopUi.T("Ui.SelfTend"),CoopUi.T("Ui.HostileResponse"),CoopUi.T("Ui.ForcedApparel")};float[] xs={0,155,325,495,665,855,1005,1205};float[] widths={150,165,165,165,185,145,185,155};for(int i=0;i<headers.Length;i++)Widgets.Label(new Rect(xs[i],0,widths[i],32),headers[i]);
  for(int row=0;row<rows.Count;row++){var p=rows[row];float y=40+row*36;if(Widgets.ButtonText(new Rect(0,y,150,30),p.Name))Find.WindowStack.Add(new PawnCareWindow(p.Id));Choice(new Rect(155,y,165,30),state,p,PawnPolicyAction.Food,p.Food);Choice(new Rect(325,y,165,30),state,p,PawnPolicyAction.Apparel,p.Apparel);Choice(new Rect(495,y,165,30),state,p,PawnPolicyAction.Drug,p.Drug);
   var med=new Rect(665,y,185,30);if(!p.CanMedical)Widgets.Label(med,CoopUi.T("Ui.Unavailable"));else if(Widgets.ButtonText(med,medical[p.Medical])){var menu=new List<FloatMenuOption>();for(int i=0;i<medical.Length;i++){int v=i;menu.Add(new FloatMenuOption(medical[i],()=>Send(PawnPolicyAction.Medical,p.Id,value:v)));}Find.WindowStack.Add(new FloatMenu(menu));}
   var self=new Rect(855,y,145,30);if(!p.CanSelfTend)Widgets.Label(self,CoopUi.T("Ui.Unavailable"));else if(Widgets.ButtonText(self,p.SelfTend?CoopUi.T("Ui.Allowed"):CoopUi.T("Ui.Off")))Send(PawnPolicyAction.SelfTend,p.Id,value:p.SelfTend?0:1);
   var hostile=new Rect(1005,y,185,30);if(!p.CanHostility)Widgets.Label(hostile,CoopUi.T("Ui.Unavailable"));else if(Widgets.ButtonText(hostile,hostility[p.Hostility])){var menu=new List<FloatMenuOption>();for(int i=0;i<hostility.Length;i++){int v=i;menu.Add(new FloatMenuOption(hostility[i],()=>Send(PawnPolicyAction.Hostility,p.Id,value:v)));}Find.WindowStack.Add(new FloatMenu(menu));}
   if(p.Apparel!=""&&p.ForcedApparel>0&&Widgets.ButtonText(new Rect(1205,y,155,30),CoopUi.T("Ui.Unlock")+p.ForcedApparel+")"))Send(PawnPolicyAction.ReleaseApparel,p.Id);
  }Widgets.EndScrollView();Widgets.Label(new Rect(0,r.height-65,r.width,30),CoopUi.T("Ui.ClickAPawnForInventory"));Widgets.Label(new Rect(0,r.height-30,r.width,28),Session.CommandStatus);
 }
}
}
