using System;
using System.Linq;
using System.Collections.Generic;
using RimCoop.Core;
using UnityEngine;
using Verse;
namespace RimCoop {
// A target can be chosen directly on the map without searching the entire item catalogue.
public sealed class PawnInteractionWindow:Window {
 readonly string scope=Session.ConnectionScope,map=Session.View?.Map??"";readonly int pawn,target;float expires;Vector2 scroll;bool received;
 public PawnInteractionWindow(int pawn,int target){this.pawn=pawn;this.target=target;doCloseX=true;draggable=true;absorbInputAroundWindow=true;Refresh();}
 public override Vector2 InitialSize=>new Vector2(Math.Min(650,UI.screenWidth-30),Math.Min(550,UI.screenHeight-30));
 bool Current()=>Session.Connected&&!Session.HostBusy&&scope==Session.ConnectionScope&&map==Session.View?.Map&&Session.View.CanOrder;
 void Refresh(){if(!Current())return;received=false;Session.Care=null;Session.SendOrder(ActionKind.PawnCare,pawn,value:(int)PawnCareAction.Options,target:target,mapId:map);expires=Time.realtimeSinceStartup+55;}
 public override void DoWindowContents(Rect r){if(!Current()){Widgets.Label(new Rect(0,0,r.width,50),CoopUi.T("Ui.WorldChangedOrPawnOrders_472"));return;}Widgets.Label(new Rect(0,0,r.width-160,30),CoopUi.T("Ui.NativeItemPatientActions"));if(Widgets.ButtonText(new Rect(r.width-150,0,110,28),CoopUi.T("Ui.Refresh")))Refresh();var s=Session.Care;if(s?.Scope!=scope||s.Map!=map||s.Pawn!=pawn||s.Target!=target){Widgets.Label(new Rect(0,45,r.width,50),CoopUi.T("Ui.WaitingForHost")+" "+Session.CommandStatus);return;}received=true;if(Time.realtimeSinceStartup>=expires){Widgets.Label(new Rect(0,45,r.width,50),CoopUi.T("Ui.MenuExpiredRefreshToUse"));return;}float width=r.width-20;var view=new Rect(0,0,width,Math.Max(r.height-100,s.Options.Count*38));Widgets.BeginScrollView(new Rect(0,40,r.width,r.height-95),ref scroll,view);float y=0;foreach(var o in s.Options){if(o.Enabled){if(Widgets.ButtonText(new Rect(0,y,width,32),o.Label)){Session.SendOrder(ActionKind.PawnCare,pawn,value:(int)PawnCareAction.Invoke,def:o.Key,target:target,mapId:map);Find.WindowStack.Add(new PawnCareWindow(pawn));Close();break;}}else Widgets.Label(new Rect(0,y,width,32),o.Label);y+=38;}if(s.Options.Count==0&&received)Widgets.Label(new Rect(0,0,width,50),CoopUi.T("Ui.NoNativeActionsAvailableFor"));Widgets.EndScrollView();Widgets.Label(new Rect(0,r.height-40,r.width,35),Session.CommandStatus);}
}
}
