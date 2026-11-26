using System;
using System.Linq;
using RimCoop.Core;
using UnityEngine;
using Verse;
namespace RimCoop {
public sealed partial class CoopWindow {
 bool connectionPanel;string pawnSearch="";Vector2 pawnScroll,resourceScroll;
 void DrawGame(Rect r){var view=Session.View!;var map=MapSource!=null?MapSource():Session.Map;Widgets.Label(new Rect(0,0,r.width-350,28),"RimCoop · "+(Session.Planet?.Maps.FirstOrDefault(m=>m.Map==view.Map)?.Label??"Colony")+" · "+(view.ForcedPause?view.PauseReason:view.Speed==0?"Paused":"Speed "+view.Speed));if(Widgets.ButtonText(new Rect(r.width-330,0,105,28),"World"))Find.WindowStack.Add(new PlanetWindow());if(Widgets.ButtonText(new Rect(r.width-220,0,105,28),"Information"))Find.WindowStack.Add(new ColonyInfoWindow((id,x,z)=>observer.Focus(id,x,z)));if(Widgets.ButtonText(new Rect(r.width-110,0,105,28),"Connection"))connectionPanel=true;
  float x=0;if(view.CanControl){for(int speed=0;speed<=3;speed++){int v=speed;if(Widgets.ButtonText(new Rect(x,35,62,28),speed==0?"Pause":"×"+speed))Session.Speed(v);x+=66;}}
  if(view.CanOrder&&Widgets.ButtonText(new Rect(x,35,115,28),"Work & schedule"))Find.WindowStack.Add(new WorkWindow());
  if(Widgets.ButtonText(new Rect(r.width-90,35,82,28),mapTab?"Pawns":"Map"))mapTab=!mapTab;
  x=0;if(view.CanBuild){if(Widgets.ButtonText(new Rect(x,67,68,28),"Build"))Find.WindowStack.Add(new BuildWindow());x+=72;if(Widgets.ButtonText(new Rect(x,67,75,28),"Research"))Find.WindowStack.Add(new ResearchWindow());x+=79;if(Widgets.ButtonText(new Rect(x,67,82,28),"Policies"))Find.WindowStack.Add(new PolicyEditorWindow());x+=86;}
  if(view.CanOrder&&Widgets.ButtonText(new Rect(x,67,105,28),"Pawn policies")){Session.Policies=null;Find.WindowStack.Add(new PawnPolicyWindow());}x+=109;
  if((view.CanBuild||view.CanOrder)&&Widgets.ButtonText(new Rect(x,67,70,28),"Areas"))observer.OpenAreas(view.Map);x+=74;
  if(view.CanBuild&&Widgets.ButtonText(new Rect(x,67,82,28),"Production")){var tables=Session.Production?.Tables;if(tables==null||tables.Count==0)Session.CommandStatus="No production table is available on the host";else{var menu=tables.Select(t=>new FloatMenuOption(t.Label,()=>Find.WindowStack.Add(new ProductionWindow(view.Map,t.Id)))).ToList();Find.WindowStack.Add(new FloatMenu(menu));}}
  if(Widgets.ButtonText(new Rect(r.width-225,67,105,28),"Filters"))Find.WindowStack.Add(new MapFiltersWindow());if(Widgets.ButtonText(new Rect(r.width-115,67,105,28),"Layers"))Find.WindowStack.Add(new MapLayersWindow());
  float sidebar=r.width>=1100?230:0;var main=new Rect(0,107,r.width-sidebar-10,r.height-142);
  if(mapTab)observer.Draw(main,map,view);else{pawnSearch=Widgets.TextField(new Rect(main.x,main.y,main.width,28),pawnSearch);var pawns=view.Pawns.Where(p=>pawnSearch.Length==0||p.Name.IndexOf(pawnSearch,StringComparison.OrdinalIgnoreCase)>=0).ToList();Widgets.BeginScrollView(new Rect(main.x,main.y+40,main.width,main.height-40),ref pawnScroll,new Rect(0,0,main.width-20,pawns.Count*42));int row=0;foreach(var p in pawns){float y=row++*42;if(Widgets.ButtonText(new Rect(0,y,190,34),p.Name)){observer.SelectedPawn=p.Id;observer.Focus(p.Id,p.X,p.Z);mapTab=true;}Widgets.Label(new Rect(200,y,main.width-340,34),p.Job+" · "+(p.Health*100).ToString("F0")+"%");if(view.CanOrder&&Widgets.ButtonText(new Rect(main.width-130,y,100,34),"Inventory"))Find.WindowStack.Add(new PawnCareWindow(p.Id));}Widgets.EndScrollView();}
  if(sidebar>0){var panel=new Rect(r.width-sidebar,107,sidebar,r.height-142);Widgets.DrawMenuSection(panel);Widgets.BeginGroup(panel);DrawSidebar(panel,sidebar,map,view);Widgets.EndGroup();}
  Widgets.Label(new Rect(0,r.height-30,r.width,28),Session.CommandStatus);
 }
 void DrawSidebar(Rect panel,float sidebar,MapView? map,ColonyView view){
  var info=Session.Information?.Map==view.Map?Session.Information:null;var pawn=observer.SelectedPawnView(view);var entity=observer.SelectedEntity(map);bool hasSelection=pawn!=null||entity!=null;float y=10;
  if(hasSelection){Widgets.Label(new Rect(10,y,sidebar-20,22),"Selected object");y+=25;Widgets.Label(new Rect(10,y,sidebar-20,25),pawn?.Name??entity!.Label);y+=24;string sub=pawn!=null?pawn.Job+" · "+(pawn.Health*100).ToString("F0")+"%":entity!.Def+" · ×"+entity.Count+(entity.MaxHitPoints>0?" · "+entity.HitPoints+"/"+entity.MaxHitPoints+" HP":"");Widgets.Label(new Rect(10,y,sidebar-20,24),sub);y+=26;
   int target=pawn?.Id??entity!.Id,tx=pawn?.X??entity!.X+entity.Width/2,tz=pawn?.Z??entity!.Z+entity.Height/2;
   if(Widgets.ButtonText(new Rect(10,y,95,25),"Focus")){mapTab=true;observer.Focus(target,tx,tz);}if(Widgets.ButtonText(new Rect(112,y,95,25),"Details"))Find.WindowStack.Add(new ObjectInfoWindow(target));y+=29;
   if(pawn!=null){if(view.CanOrder&&Widgets.ButtonText(new Rect(10,y,95,25),pawn.Drafted?"Undraft":"Draft"))Session.SendOrder(ActionKind.Draft,pawn.Id,value:pawn.Drafted?0:1,mapId:view.Map);if(view.CanOrder&&Widgets.ButtonText(new Rect(112,y,95,25),"Inventory"))Find.WindowStack.Add(new PawnCareWindow(pawn.Id));}
   else if(entity!=null&&view.CanBuild){if(entity.Category==0&&entity.Relation==1&&Widgets.ButtonText(new Rect(10,y,95,25),"Settings"))Find.WindowStack.Add(new BuildingWindow(entity.Id));if(entity.Category==4&&Widgets.ButtonText(new Rect(10,y,95,25),"Cancel"))Session.SendOrder(ActionKind.Cancel,entity.Id,mapId:view.Map);if(Session.Production?.Tables.Exists(t=>t.Id==entity.Id)==true&&Widgets.ButtonText(new Rect(112,y,95,25),"Bills"))Find.WindowStack.Add(new ProductionWindow(view.Map,entity.Id));}y+=36;
  }
  Widgets.Label(new Rect(10,y,sidebar-20,24),"Resources in storage");y+=28;var resources=info?.Resources.Take(24).ToList();float resourcesHeight=Math.Max(90,Math.Min(210,panel.height*.32f));if(resources!=null){Widgets.BeginScrollView(new Rect(10,y,sidebar-20,resourcesHeight),ref resourceScroll,new Rect(0,0,sidebar-40,resources.Count*27));int row=0;foreach(var item in resources){Widgets.Label(new Rect(0,row*27,sidebar-100,26),item.Label);Widgets.Label(new Rect(sidebar-95,row++*27,65,26),item.Value.ToString("N0"));}Widgets.EndScrollView();}y+=resourcesHeight+12;
  Widgets.Label(new Rect(10,y,sidebar-20,26),"Alerts "+(info?.Alerts.Count??0)+" · threats "+(info?.Threats.Count??0));y+=28;if(info!=null)foreach(var alert in info.Alerts.Take(4)){if(y>panel.height-35)break;float labelWidth=sidebar-88;float h=Math.Max(30,Text.CalcHeight(alert.Label,labelWidth));Widgets.Label(new Rect(10,y,labelWidth,h),alert.Label);if(alert.X>=0&&alert.Z>=0&&Widgets.ButtonText(new Rect(sidebar-70,y,60,25),"Show")){mapTab=true;observer.Focus(alert.Target,alert.X,alert.Z);}y+=Math.Max(h,30)+6;}
 }
}
}
