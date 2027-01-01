using System;
using RimCoop.Core;
using UnityEngine;
using Verse;
namespace RimCoop {
// Own texture and DTOs only: never constructs or ticks a Verse.Map on the observer.
public sealed class ObserverMap : IDisposable {
 AreaAction? areaTool;int areaTarget,overlayArea;Texture2D? areaTexture;AreaState? renderedAreas;MapView? areaMap;
 public void OpenAreas(string map)=>Find.WindowStack.Add(new AreaWindow(map,AreaRectangle,id=>{overlayArea=id;renderedAreas=null;}));
 void AreaRectangle(AreaAction action,int target){areaTool=action;areaTarget=overlayArea=target;renderedAreas=null;zoneTool=null;firstCorner=false;workTool=ColonyTask.None;attackMode=false;Session.BuildChoice=null;}
 ZoneAction? zoneTool;int zoneTarget,cornerX,cornerZ;bool firstCorner;
 string inputScope="";
 ColonyTask workTool;
 void ZoneRectangle(ZoneAction action,int target){areaTool=null;zoneTool=action;zoneTarget=target;firstCorner=false;workTool=ColonyTask.None;attackMode=false;Session.BuildChoice=null;}
 bool attackMode,interactMode,miniDrag;int attackStyle;
 int focusX=-1,focusZ=-1;
 public void Focus(int target,int x,int z){if(Session.Map==null||x<0||z<0||x>=Session.Map.Width||z>=Session.Map.Height)return;focusX=x;focusZ=z;zoom=8;selectedPawn=Session.View?.Pawns.Exists(p=>p.Id==target)==true?target:0;selected=selectedPawn==0?target:0;}
 float zoom=8;Vector2 pan;
 Texture2D? terrain;MapView? rendered;int selected,selectedPawn;ulong terrainSignature;bool terrainSignatureReady;
 public int SelectedPawn{get=>selectedPawn;set=>selectedPawn=value;}
 public PawnView? SelectedPawnView(ColonyView? view)=>view!=null&&view.Map==Session.View?.Map?view.Pawns.Find(p=>p.Id==selectedPawn):null;
 public EntityView? SelectedEntity(MapView? map)=>map?.Entities.Find(e=>e.Id==selected);
 static Color EntityColor(EntityView e)=>e.Relation==2?new Color(0.85f,0.2f,0.2f):e.RelatedPawn>0?new Color(0.5f,0.2f,0.2f):e.Category==4?new Color(0.25f,0.65f,1f):e.Category==0?new Color(0.68f,0.68f,0.73f):e.Category==1?new Color(1f,0.79f,0.25f):e.Category==2?new Color(0.2f,0.58f,0.25f):ColorOf(e.Color);
 static Color ColorOf(uint value)=>new Color32((byte)value,(byte)(value>>8),(byte)(value>>16),255);
 static ulong TerrainSignature(MapView map){unchecked{ulong h=1469598103934665603UL;h=Hash(h,(uint)map.Width);h=Hash(h,(uint)map.Height);foreach(var t in map.Palette)h=Hash(h,t.Color);for(int i=0;i<map.Terrain.Length;i++){h=Hash(h,map.Terrain[i]);h=Hash(h,map.Flags[i]);}return h;}}
 static ulong Hash(ulong hash,uint value){unchecked{for(int i=0;i<4;i++){hash^=(byte)(value>>(i*8));hash*=1099511628211UL;}return hash;}}
 public void Dispose(){focusX=focusZ=-1;interactMode=false;miniDrag=false;if(areaTexture!=null)UnityEngine.Object.Destroy(areaTexture);areaTexture=null;renderedAreas=null;overlayArea=0;if(terrain!=null)UnityEngine.Object.Destroy(terrain);terrain=null;rendered=null;terrainSignatureReady=false;selected=selectedPawn=0;zoneTool=null;areaTool=null;firstCorner=false;}
 public void Draw(Rect available,MapView? map,ColonyView? pawns){
  if(inputScope!=Session.ConnectionScope){focusX=focusZ=-1;interactMode=false;miniDrag=false;overlayArea=0;renderedAreas=null;if(inputScope.Length>0){selected=selectedPawn=0;Session.BuildChoice=null;}inputScope=Session.ConnectionScope;workTool=ColonyTask.None;zoneTool=null;areaTool=null;firstCorner=false;attackMode=false;}
  if(map==null){Widgets.Label(available,CoopUi.T("Ui.WaitingForCompleteMapSnapshot"));return;}
  if(rendered!=null&&rendered.Id!=map.Id){focusX=focusZ=-1;interactMode=false;overlayArea=0;renderedAreas=null;selected=selectedPawn=0;zoneTool=null;areaTool=null;firstCorner=false;}
  if(pawns?.Map==map.Id&&selectedPawn!=0&&!pawns.Pawns.Exists(p=>p.Id==selectedPawn&&NativeMapGraphics.VisiblePawn(p)))selectedPawn=0;
  if(selected!=0&&!map.Entities.Exists(e=>e.Id==selected&&NativeMapGraphics.VisibleEntity(e)))selected=0;
  if(!ReferenceEquals(rendered,map)){
   if(terrain==null||terrain.width!=map.Width||terrain.height!=map.Height){if(terrain!=null)UnityEngine.Object.Destroy(terrain);terrain=new Texture2D(map.Width,map.Height,TextureFormat.RGBA32,false);terrain.filterMode=FilterMode.Point;}
   ulong signature=TerrainSignature(map);if(!terrainSignatureReady||signature!=terrainSignature){var pixels=new Color32[map.Terrain.Length];for(int i=0;i<pixels.Length;i++){Color c=ColorOf(map.Palette[map.Terrain[i]].Color);if((map.Flags[i]&1)!=0)c=Color.black;if((map.Flags[i]&4)!=0)c=new Color(0.6f,0.45f,0.15f);else if((map.Flags[i]&2)!=0)c*=0.68f;pixels[i]=c;}terrain.SetPixels32(pixels);terrain.Apply(false,false);terrainSignature=signature;terrainSignatureReady=true;}rendered=map;
  }
  PawnView? chosen=null;
  if(pawns!=null&&pawns.Map==map.Id)foreach(var p in pawns.Pawns)if(p.Id==selectedPawn){chosen=p;break;}
  if(chosen==null||!chosen.Drafted)attackMode=false;
  if(chosen?.Controllable!=true)interactMode=false;
  if(chosen!=null){
   Widgets.Label(new Rect(available.x,available.y,Math.Max(80,available.width-440),30),chosen.Name+" | "+(chosen.Drafted?CoopUi.T("Ui.Drafted"):CoopUi.T("Ui.Undrafted"))+" | "+chosen.Job);
   if(Session.Connected&&pawns!.CanOrder&&chosen.Controllable){
    if(Widgets.ButtonText(new Rect(available.xMax-420,available.y,110,28),chosen.Drafted?CoopUi.T("Ui.Undraft"):CoopUi.T("Ui.Draft")))Session.SendOrder(ActionKind.Draft,chosen.Id,value:chosen.Drafted?0:1,mapId:map.Id);
    if(Widgets.ButtonText(new Rect(available.xMax-305,available.y,110,28),CoopUi.T("Ui.RetryLast")))Session.RetryLast();
    if(chosen.Drafted&&Widgets.ButtonText(new Rect(available.xMax-190,available.y,90,28),attackMode?CoopUi.T("Ui.Target"):CoopUi.T("Ui.Attack"))){attackMode=!attackMode;workTool=ColonyTask.None;Session.BuildChoice=null;}
    if(chosen.Drafted&&Widgets.ButtonText(new Rect(available.xMax-95,available.y,90,28),CoopUi.T("Ui.Stop"))){attackMode=false;Session.SendOrder(ActionKind.Stop,chosen.Id,mapId:map.Id);}
   }
  }else Widgets.Label(new Rect(available.x,available.y,available.width,30),CoopUi.T("Ui.SelectAColonistDraftRight"));
  if(Session.Connected&&(selected>0||chosen!=null)&&Widgets.ButtonText(new Rect(available.xMax-85,available.yMax-40,80,28),CoopUi.T("Ui.Details")))Find.WindowStack.Add(new ObjectInfoWindow(chosen?.Id??selected));
  float ty=available.y+33;
  if(Session.Connected&&pawns?.CanOrder==true&&chosen!=null&&Widgets.ButtonText(new Rect(available.x+595,ty,125,27),CoopUi.T("Ui.InventoryCare")))Find.WindowStack.Add(new PawnCareWindow(chosen.Id));
  if(Session.Connected&&pawns?.CanOrder==true&&chosen?.Controllable==true&&Widgets.ButtonText(new Rect(available.xMax-225,available.y+available.height-40,135,28),interactMode?CoopUi.T("Ui.ChooseTarget"):CoopUi.T("Ui.Interact"))){interactMode=!interactMode;attackMode=false;workTool=ColonyTask.None;zoneTool=null;areaTool=null;firstCorner=false;Session.BuildChoice=null;}
  if(Session.Connected&&pawns?.CanBuild==true&&Widgets.ButtonText(new Rect(available.x+725,ty,100,27),CoopUi.T("Ui.Policies")))Find.WindowStack.Add(new PolicyEditorWindow());
  if(Session.Connected&&pawns!=null&&pawns.CanBuild){
   if(Widgets.ButtonText(new Rect(available.x,ty,85,27),CoopUi.T("Ui.Build"))){attackMode=false;workTool=ColonyTask.None;zoneTool=null;areaTool=null;Find.WindowStack.Add(new BuildWindow());}
   if(Widgets.ButtonText(new Rect(available.x+90,ty,85,27),CoopUi.T("Ui.Select"))){Session.BuildChoice=null;attackMode=false;workTool=ColonyTask.None;zoneTool=null;areaTool=null;}
   if(!attackMode&&Widgets.ButtonText(new Rect(available.x+180,ty,90,27),CoopUi.T("Ui.Orders"))){
    var options=new System.Collections.Generic.List<FloatMenuOption>();
    foreach(ColonyTask task in Enum.GetValues(typeof(ColonyTask)))if(task!=ColonyTask.None)options.Add(new FloatMenuOption(TaskNames.Label(task),()=>{workTool=task;zoneTool=null;areaTool=null;Session.BuildChoice=null;attackMode=false;}));Find.WindowStack.Add(new FloatMenu(options));
   }
   if(Widgets.ButtonText(new Rect(available.x+275,ty,85,27),CoopUi.T("Ui.Zones")))Find.WindowStack.Add(new ZoneWindow(map.Id,ZoneRectangle));
   if(Session.BuildChoice==null&&workTool==ColonyTask.None&&zoneTool==null&&!attackMode&&Session.Production?.Tables.Exists(t=>t.Id==selected)==true&&Widgets.ButtonText(new Rect(available.x+500,ty,90,27),CoopUi.T("Ui.Bills")))Find.WindowStack.Add(new ProductionWindow(map.Id,selected));
   if(Session.BuildChoice==null&&map.Entities.Exists(e=>e.Id==selected&&e.Category==0&&e.Relation==1)&&Widgets.ButtonText(new Rect(available.xMax-225,available.yMax-40,135,28),CoopUi.T("Ui.Settings")))Find.WindowStack.Add(new BuildingWindow(selected));
   if(Session.BuildChoice!=null){
    if(Session.BuildChoice.Rotatable&&Widgets.ButtonText(new Rect(available.x+370,ty,85,27),CoopUi.T("Ui.Rotate")))Session.BuildRotation=(Session.BuildRotation+1)%4;
    Widgets.Label(new Rect(available.x+460,ty,Math.Max(40,available.width-560),27),Session.BuildChoice.Label+" · "+Session.BuildRotation*90+"°");
   }else if(map.Entities.Exists(e=>e.Id==selected&&e.Category==4)&&Widgets.ButtonText(new Rect(available.x+370,ty,125,27),CoopUi.T("Ui.CancelBuild")))Session.SendOrder(ActionKind.Cancel,selected,mapId:map.Id);
  }
  if(workTool!=ColonyTask.None)Widgets.Label(new Rect(available.x+370,ty,Math.Max(40,available.width-470),27),TaskNames.Label(workTool)+" — "+CoopUi.T("Ui.ClickACell"));
  if(zoneTool!=null)Widgets.Label(new Rect(available.x+370,ty,Math.Max(40,available.width-470),27),zoneTool+" — "+(firstCorner?CoopUi.T("Ui.ChooseSecondCorner"):CoopUi.T("Ui.ChooseFirstCorner")));
  if(areaTool!=null)Widgets.Label(new Rect(available.x+370,ty,Math.Max(40,available.width-470),27),areaTool+" "+CoopUi.T("Ui.Area")+" "+(firstCorner?CoopUi.T("Ui.ChooseSecondCorner"):CoopUi.T("Ui.ChooseFirstCorner")));
  if(attackMode&&Widgets.ButtonText(new Rect(available.x+180,ty,140,27),CoopUi.T("Ui.Mode")+" "+(attackStyle==0?CoopUi.T("Ui.Auto"):attackStyle==1?CoopUi.T("Ui.Melee"):CoopUi.T("Ui.Ranged"))))attackStyle=(attackStyle+1)%3;
  if(Widgets.ButtonText(new Rect(available.xMax-170,ty,80,27),CoopUi.T("Ui.FitMap"))){zoom=1;pan=Vector2.zero;focusX=focusZ=-1;}
  if(Widgets.ButtonText(new Rect(available.xMax-85,ty,40,27),"−"))zoom=Math.Max(1,zoom/1.5f);
  if(Widgets.ButtonText(new Rect(available.xMax-40,ty,40,27),"+"))zoom=Math.Min(16,zoom*1.5f);
  var viewport=new Rect(available.x,available.y+65,available.width,Math.Max(30,available.height-110));
  Vector2 mouse=Event.current.mousePosition;
  if(viewport.Contains(mouse)){
   if(Event.current.type==EventType.ScrollWheel){float fit=Math.Max(0.1f,Math.Min(viewport.width/map.Width,viewport.height/map.Height));float oldScale=fit*zoom;float cellX=(mouse.x-(viewport.x+(viewport.width-map.Width*oldScale)/2+pan.x))/oldScale;float cellY=(mouse.y-(viewport.y+(viewport.height-map.Height*oldScale)/2+pan.y))/oldScale;zoom=Math.Max(1,Math.Min(16,zoom*(Event.current.delta.y>0?0.8f:1.25f)));float nextScale=fit*zoom;pan.x=mouse.x-viewport.x-(viewport.width-map.Width*nextScale)/2-cellX*nextScale;pan.y=mouse.y-viewport.y-(viewport.height-map.Height*nextScale)/2-cellY*nextScale;Event.current.Use();}
   if(Event.current.type==EventType.MouseDrag&&Event.current.button==2){pan+=Event.current.delta;Event.current.Use();}
   if(Event.current.type==EventType.KeyDown&&GUIUtility.keyboardControl==0){float step=Math.Max(24,Math.Min(viewport.width/map.Width,viewport.height/map.Height)*zoom*3);if(Event.current.keyCode==KeyCode.LeftArrow||Event.current.keyCode==KeyCode.A)pan.x+=step;else if(Event.current.keyCode==KeyCode.RightArrow||Event.current.keyCode==KeyCode.D)pan.x-=step;else if(Event.current.keyCode==KeyCode.UpArrow||Event.current.keyCode==KeyCode.W)pan.y+=step;else if(Event.current.keyCode==KeyCode.DownArrow||Event.current.keyCode==KeyCode.S)pan.y-=step;else step=0;if(step>0)Event.current.Use();}
  }
  float scale=Math.Max(0.1f,Math.Min(viewport.width/map.Width,viewport.height/map.Height))*zoom;
  if(zoom==1)pan=Vector2.zero;
  if(focusX>=0){pan.x=(map.Width/2f-focusX-0.5f)*scale;pan.y=(focusZ+0.5f-map.Height/2f)*scale;focusX=focusZ=-1;}
  pan.x=Math.Max(-map.Width*scale/2,Math.Min(map.Width*scale/2,pan.x));pan.y=Math.Max(-map.Height*scale/2,Math.Min(map.Height*scale/2,pan.y));
  var area=new Rect(viewport.x+(viewport.width-map.Width*scale)/2+pan.x,viewport.y+(viewport.height-map.Height*scale)/2+pan.y,map.Width*scale,map.Height*scale);
  int hoverX=-1,hoverZ=-1;if(viewport.Contains(mouse)&&area.Contains(mouse)){hoverX=Math.Max(0,Math.Min(map.Width-1,(int)((mouse.x-area.x)/scale)));hoverZ=Math.Max(0,Math.Min(map.Height-1,map.Height-1-(int)((mouse.y-area.y)/scale)));}
  bool showMinimap=viewport.width>=260&&viewport.height>=170;float miniScale=showMinimap?Math.Min(160f/map.Width,90f/map.Height):0,miniWidth=showMinimap?Math.Max(8,map.Width*miniScale):0,miniHeight=showMinimap?Math.Max(8,map.Height*miniScale):0;var miniPanel=new Rect(viewport.width-miniWidth-22,8,miniWidth+14,miniHeight+29);var miniImage=new Rect(miniPanel.x+7,miniPanel.y+20,miniWidth,miniHeight);var miniScreen=new Rect(viewport.x+miniImage.x,viewport.y+miniImage.y,miniImage.width,miniImage.height);
  var areaState=Session.Areas;
  if(overlayArea!=0&&areaState?.Scope==Session.ConnectionScope&&areaState.Map==map.Id&&areaState.Width==map.Width&&areaState.Height==map.Height){
   if(!ReferenceEquals(renderedAreas,areaState)||!ReferenceEquals(areaMap,map)){
    if(areaTexture==null||areaTexture.width!=map.Width||areaTexture.height!=map.Height){if(areaTexture!=null)UnityEngine.Object.Destroy(areaTexture);areaTexture=new Texture2D(map.Width,map.Height,TextureFormat.RGBA32,false);areaTexture.filterMode=FilterMode.Point;}
    var pixels=new Color32[map.Width*map.Height];var allowed=areaState.Areas.Find(a=>a.Id==overlayArea);if(allowed==null)overlayArea=0;else for(int i=0;i<pixels.Length;i++)if((map.Flags[i]&1)==0&&allowed.At(i))pixels[i]=new Color32((byte)allowed.Color,(byte)(allowed.Color>>8),(byte)(allowed.Color>>16),100);areaTexture.SetPixels32(pixels);areaTexture.Apply(false,false);renderedAreas=areaState;areaMap=map;
   }
  }
  GUI.BeginGroup(viewport);var localArea=new Rect(area.x-viewport.x,area.y-viewport.y,area.width,area.height);GUI.DrawTexture(localArea,terrain!);if(overlayArea!=0&&areaTexture!=null&&areaState?.Scope==Session.ConnectionScope&&areaState.Map==map.Id)GUI.DrawTexture(new Rect(area.x-viewport.x,area.y-viewport.y,area.width,area.height),areaTexture);NativeMapGraphics.Draw(localArea,map,pawns,scale,viewport.width,viewport.height);
  foreach(var e in map.Entities)if(e.Id==selected){
   var r=new Rect(area.x-viewport.x+e.X*scale,area.y-viewport.y+(map.Height-e.Z-e.Height)*scale,Math.Max(2,e.Width*scale),Math.Max(2,e.Height*scale));Widgets.DrawBox(r,2);break;
  }
  if(pawns!=null&&pawns.Map==map.Id)foreach(var p in pawns.Pawns){
   if(p.X>=map.Width||p.Z>=map.Height||(map.Flags[p.Z*map.Width+p.X]&1)!=0)continue;
   if(p.Id==selectedPawn){var color=GUI.color;GUI.color=Color.white;Widgets.DrawBox(new Rect(area.x-viewport.x+p.X*scale,area.y-viewport.y+(map.Height-p.Z-1)*scale,Math.Max(3,scale),Math.Max(3,scale)),2);GUI.color=color;}
  }
  if(hoverX>=0){var color=GUI.color;GUI.color=new Color(1f,.9f,.3f,.95f);Widgets.DrawBox(new Rect(area.x-viewport.x+hoverX*scale,area.y-viewport.y+(map.Height-hoverZ-1)*scale,Math.Max(3,scale),Math.Max(3,scale)),2);GUI.color=color;}
  if(showMinimap)DrawMinimap(map,pawns,terrain!,miniPanel,miniImage,area,viewport);
  if((zoneTool!=null||areaTool!=null)&&firstCorner){
   int mx=Math.Max(0,Math.Min(map.Width-1,(int)((mouse.x-area.x)/scale))),mz=Math.Max(0,Math.Min(map.Height-1,map.Height-1-(int)((mouse.y-area.y)/scale)));
   var preview=new Rect(area.x-viewport.x+Math.Min(mx,cornerX)*scale,area.y-viewport.y+(map.Height-Math.Max(mz,cornerZ)-1)*scale,(Math.Abs(mx-cornerX)+1)*scale,(Math.Abs(mz-cornerZ)+1)*scale);
   Widgets.DrawBoxSolid(preview,new Color(0.3f,0.7f,1f,0.25f));Widgets.DrawBox(preview,2);
  }
  GUI.EndGroup();
  if(hoverX>=0){int i=hoverZ*map.Width+hoverX;string tip=CoopUi.T("Ui.Cell")+" "+hoverX+", "+hoverZ;if((map.Flags[i]&1)!=0)tip+=" · "+CoopUi.T("Ui.Fogged");else{tip+=" · "+map.Palette[map.Terrain[i]].Def;if((map.Flags[i]&2)!=0)tip+=" · "+CoopUi.T("Ui.Roof");if((map.Flags[i]&4)!=0)tip+=" · "+CoopUi.T("Ui.Mine");int zone=map.ZoneCells.Length==0?0:map.ZoneCells[i];var zoneView=zone==0?null:map.Zones.Find(z=>z.Id==zone);if(zoneView!=null)tip+=" · "+(zoneView.Kind==1?CoopUi.T("Ui.Growing"):CoopUi.T("Ui.Stockpile"))+(zoneView.Label.Length>0?": "+zoneView.Label:"");}TooltipHandler.TipRegion(new Rect(mouse.x-8,mouse.y-8,16,16),tip);}
  if(Event.current.type==EventType.MouseUp&&Event.current.button==0)miniDrag=false;
  if(showMinimap&&miniScreen.Contains(mouse)&&Event.current.button==0&&(Event.current.type==EventType.MouseDown||miniDrag&&Event.current.type==EventType.MouseDrag)){
   if(Event.current.type==EventType.MouseDown)miniDrag=true;focusX=Math.Max(0,Math.Min(map.Width-1,(int)((mouse.x-miniScreen.x)/miniScreen.width*map.Width)));focusZ=Math.Max(0,Math.Min(map.Height-1,map.Height-1-(int)((mouse.y-miniScreen.y)/miniScreen.height*map.Height)));zoom=Math.Max(4,zoom);Event.current.Use();
  }else if(Event.current.type==EventType.MouseDown&&viewport.Contains(mouse)&&area.Contains(mouse)){
   int x=(int)((mouse.x-area.x)/scale),z=map.Height-1-(int)((mouse.y-area.y)/scale);
   if(Event.current.button==0&&interactMode&&chosen?.Controllable==true&&pawns?.CanOrder==true){int target=0;float distance=2;foreach(var patient in pawns.Pawns){float d=(patient.X-x)*(patient.X-x)+(patient.Z-z)*(patient.Z-z);if(d<distance){target=patient.Id;distance=d;}}if(target==0)foreach(var entity in map.Entities)if(x>=entity.X&&x<entity.X+entity.Width&&z>=entity.Z&&z<entity.Z+entity.Height)target=entity.Id;if(target>0){Find.WindowStack.Add(new PawnInteractionWindow(chosen.Id,target));interactMode=false;}else Session.CommandStatus="Choose an item or patient";Event.current.Use();}
   else if(Event.current.button==0&&areaTool!=null&&Session.Connected&&pawns?.CanBuild==true){if(!firstCorner){cornerX=x;cornerZ=z;firstCorner=true;}else{Session.SendOrder(ActionKind.Area,0,cornerX,cornerZ,value:(int)areaTool.Value,target:areaTarget,mapId:map.Id,x2:x,z2:z);firstCorner=false;areaTool=null;}Event.current.Use();}
   else if(Event.current.button==0&&zoneTool!=null&&Session.Connected&&pawns?.CanBuild==true){if(!firstCorner){cornerX=x;cornerZ=z;firstCorner=true;}else{Session.SendOrder(ActionKind.Zone,0,cornerX,cornerZ,value:(int)zoneTool.Value,target:zoneTarget,mapId:map.Id,x2:x,z2:z);firstCorner=false;zoneTool=null;areaTool=null;}Event.current.Use();}
   else if(Event.current.button==0&&workTool!=ColonyTask.None&&Session.Connected&&pawns!=null&&pawns.CanBuild){Session.SendOrder(ActionKind.Designate,0,x,z,value:(int)workTool,mapId:map.Id);Event.current.Use();}
   else if(Event.current.button==0&&attackMode&&chosen!=null){
    int target=0;float nearest=5;
    if(pawns!=null)foreach(var p in pawns.Pawns){float d=(p.X-x)*(p.X-x)+(p.Z-z)*(p.Z-z);if(p.Id!=chosen.Id&&d<nearest){nearest=d;target=p.Id;}}
    if(target==0)foreach(var e in map.Entities)if(x>=e.X&&x<e.X+e.Width&&z>=e.Z&&z<e.Z+e.Height)target=e.Id;
    bool finish=pawns!=null&&pawns.Pawns.Exists(p=>p.Id==target&&p.Downed)&&attackStyle!=2;
    if(target!=0)Session.SendOrder(ActionKind.Attack,chosen.Id,value:finish?3:attackStyle,target:target,mapId:map.Id);else Session.CommandStatus="Choose a target";Event.current.Use();
   }
   else if(Event.current.button==0&&Session.BuildChoice!=null&&Session.Connected&&pawns!=null&&pawns.CanBuild){Session.SendOrder(ActionKind.Build,0,x,z,Session.BuildRotation,Session.BuildChoice.Def,Session.BuildStuff,mapId:map.Id);Event.current.Use();}
   else if(Event.current.button==0){
    selected=selectedPawn=0;PawnView? hitPawn=null;float nearestPawn=float.MaxValue;float pointerX=(mouse.x-area.x)/scale,pointerY=(mouse.y-area.y)/scale;
    if(pawns!=null&&pawns.Map==map.Id)foreach(var p in pawns.Pawns){if(!NativeMapGraphics.VisiblePawn(p)||p.X<0||p.Z<0||p.X>=map.Width||p.Z>=map.Height||(map.Flags[p.Z*map.Width+p.X]&1)!=0)continue;float left=p.DrawX-1,top=map.Height-p.DrawZ-1;if(pointerX<left||pointerX>=left+2||pointerY<top||pointerY>=top+2)continue;float dx=pointerX-p.DrawX,dy=pointerY-(map.Height-p.DrawZ);float distance=dx*dx+dy*dy;if(distance<nearestPawn){nearestPawn=distance;hitPawn=p;}}
    if(hitPawn!=null)selectedPawn=hitPawn.Id;else{EntityView? hitEntity=null;foreach(var e in map.Entities)if(NativeMapGraphics.VisibleEntity(e)&&x>=e.X&&x<e.X+e.Width&&z>=e.Z&&z<e.Z+e.Height&&(hitEntity==null||e.Z< hitEntity.Z||e.Z==hitEntity.Z&&e.Id>hitEntity.Id))hitEntity=e;if(hitEntity!=null)selected=hitEntity.Id;}
    Event.current.Use();
   }else if(Event.current.button==1&&interactMode){interactMode=false;Event.current.Use();}
   else if(Event.current.button==1&&chosen!=null){
    if(!Session.Connected||pawns==null||!pawns.CanOrder)Session.CommandStatus="Host has not allowed pawn orders";
    else if(!chosen.Controllable||!chosen.Drafted)Session.CommandStatus="Select and draft a controllable colonist first";
    else Session.SendOrder(ActionKind.Move,chosen.Id,x,z,mapId:map.Id);
    Event.current.Use();
   }
  }
  string text="Map r"+map.Revision+" · terrain textures · fog · roofs "+(NativeMapGraphics.Roofs?"on":"off");
  foreach(var e in map.Entities)if(e.Id==selected){text=e.Label+" ["+e.Id+"] | "+e.Def+" | count "+e.Count+" | HP "+e.HitPoints+"/"+e.MaxHitPoints+(e.Tasks!=0?" | "+((TaskMarks)e.Tasks).ToString():"");break;}
  Widgets.Label(new Rect(available.x,available.yMax-45,Math.Max(100,available.width),22),text);
  DrawLegend(new Rect(available.x,available.yMax-22,available.width,20));
 }
 void DrawMinimap(MapView map,ColonyView? pawns,Texture2D terrain,Rect panel,Rect image,Rect area,Rect viewport){
  Widgets.DrawBoxSolid(panel,new Color(.015f,.02f,.025f,.92f));Widgets.DrawBox(panel,1);Widgets.Label(new Rect(panel.x+7,panel.y+2,panel.width-14,18),CoopUi.T("Ui.OverviewClickToFocus"));GUI.DrawTexture(image,terrain,ScaleMode.StretchToFill,false);
  float cellW=image.width/map.Width,cellH=image.height/map.Height;foreach(var e in NativeMapGraphics.OverviewEntities(map)){if(e.Relation==2&&!NativeMapGraphics.MiniHostiles||e.Category==4&&!NativeMapGraphics.MiniBlueprints)continue;float x=image.x+(e.X+e.Width*.5f)*cellW,y=image.y+(map.Height-e.Z-e.Height*.5f)*cellH;Color c=e.Relation==2?new Color(1f,.15f,.12f):e.Category==4?new Color(.15f,.7f,1f):new Color(.9f,.25f,.25f);Widgets.DrawBoxSolid(new Rect(x-1.4f,y-1.4f,2.8f,2.8f),c);}
  if(pawns!=null&&pawns.Map==map.Id)foreach(var p in pawns.Pawns){if(p.Relation==2&&!NativeMapGraphics.MiniHostiles||p.Relation!=2&&!NativeMapGraphics.MiniColonists)continue;if(p.X<0||p.Z<0||p.X>=map.Width||p.Z>=map.Height||(map.Flags[p.Z*map.Width+p.X]&1)!=0)continue;float x=image.x+(p.X+.5f)*cellW,y=image.y+(map.Height-p.Z-.5f)*cellH;Color c=p.Relation==2?new Color(1f,.15f,.12f):p.Relation==1?new Color(.1f,.9f,1f):new Color(1f,.75f,.2f);Widgets.DrawBoxSolid(new Rect(x-2,y-2,4,4),c);}
  float left=Math.Max(0,(viewport.x-area.x)/Math.Max(.001f,area.width)*map.Width),right=Math.Min(map.Width,(viewport.xMax-area.x)/Math.Max(.001f,area.width)*map.Width);float top=Math.Max(0,(viewport.y-area.y)/Math.Max(.001f,area.height)*map.Height),bottom=Math.Min(map.Height,(viewport.yMax-area.y)/Math.Max(.001f,area.height)*map.Height);if(NativeMapGraphics.MiniView&&right>left&&bottom>top){var view=new Rect(image.x+left*cellW,image.y+top*cellH,(right-left)*cellW,(bottom-top)*cellH);var prior=GUI.color;GUI.color=Color.white;Widgets.DrawBox(view,2);GUI.color=prior;}
  int markerX=-1,markerZ=-1;if(selectedPawn!=0&&pawns?.Map==map.Id){var pawn=pawns.Pawns.Find(p=>p.Id==selectedPawn);if(pawn!=null){markerX=pawn.X;markerZ=pawn.Z;}}else if(selected!=0){var entity=map.Entities.Find(e=>e.Id==selected);if(entity!=null){markerX=entity.X+entity.Width/2;markerZ=entity.Z+entity.Height/2;}}if(markerX>=0&&markerZ>=0){float x=image.x+(markerX+.5f)*cellW,y=image.y+(map.Height-markerZ-.5f)*cellH;var prior=GUI.color;GUI.color=Color.white;Widgets.DrawBox(new Rect(x-3,y-3,6,6),2);GUI.color=prior;}
 }
 static void DrawLegend(Rect row){float x=row.x+2,y=row.y+3;Key("colonist",new Color(.1f,.85f,1f),ref x,y);Key("hostile",new Color(.95f,.2f,.16f),ref x,y);Key("neutral",new Color(1f,.78f,.25f),ref x,y);Key("stockpile",new Color(.25f,.55f,1f),ref x,y);Key("growing",new Color(.25f,.85f,.25f),ref x,y);Key("M/C/H: work",new Color(1f,.62f,.08f),ref x,y);}
 static void Key(string label,Color color,ref float x,float y){Widgets.DrawBoxSolid(new Rect(x,y,9,9),color);x+=12;Widgets.Label(new Rect(x,y-4,label.Length>10?80:62,18),label);x+=label.Length>10?84:66;}
}
}
