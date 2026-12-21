using System;
using System.Linq;
using System.Collections.Generic;
using RimCoop.Core;
using UnityEngine;
using Verse;
namespace RimCoop {
internal static class NativeMapGraphics {
 public static bool Roofs=true,Grid,Labels=true,Zones=true,WorkMarks=true,TerrainTextures=true;
 public static bool MiniColonists=true,MiniHostiles=true,MiniBlueprints=true,MiniView=true;
 public static bool ShowPawns=true,ShowBuildings=true,ShowItems=true,ShowPlants=true,ShowOther=true,ShowBlueprints=true,ShowHostiles=true;
 static MapView? orderedMap;static EntityView[] orderedEntities=Array.Empty<EntityView>();
 static MapView? overviewMap;static EntityView[] overviewEntities=Array.Empty<EntityView>();
 static ColonyView? orderedPawnView;static PawnView[] orderedPawns=Array.Empty<PawnView>();
 static VisualState? indexedVisualState;static Dictionary<int,VisualRecord> indexedVisuals=new Dictionary<int,VisualRecord>();
 static MapView? indexedZoneMap;static Dictionary<int,byte> indexedZoneKinds=new Dictionary<int,byte>();
 public static EntityView[] OverviewEntities(MapView map){if(!ReferenceEquals(overviewMap,map)){overviewMap=map;overviewEntities=map.Entities.Where(e=>e.Relation==2||e.RelatedPawn>0||e.Category==4).ToArray();}return overviewEntities;}
 public static bool VisibleEntity(EntityView e){if(e.Relation==2&&!ShowHostiles)return false;return e.Category==0?ShowBuildings:e.Category==1?ShowItems:e.Category==2?ShowPlants:e.Category==3?ShowOther:e.Category==4&&ShowBlueprints;}
 public static bool VisiblePawn(PawnView p)=>p.Relation==2?ShowHostiles:ShowPawns;
 public static void Draw(Rect area,MapView map,ColonyView? pawns,float scale,float viewportWidth,float viewportHeight){
  var state=Session.Visuals;if(state?.Scope!=Session.ConnectionScope||state.Map!=map.Id)state=null;
  if(!ReferenceEquals(indexedVisualState,state)){indexedVisualState=state;indexedVisuals=state==null?new Dictionary<int,VisualRecord>():state.Records.ToDictionary(v=>v.Target);}
  if(!ReferenceEquals(orderedMap,map)){orderedMap=map;orderedEntities=map.Entities.OrderByDescending(e=>e.Z).ToArray();}
  if(!ReferenceEquals(indexedZoneMap,map)){indexedZoneMap=map;indexedZoneKinds=new Dictionary<int,byte>();foreach(var zone in map.Zones)indexedZoneKinds[zone.Id]=zone.Kind;}
  if(pawns?.Map!=map.Id)pawns=null;
  if(!ReferenceEquals(orderedPawnView,pawns)){orderedPawnView=pawns;orderedPawns=pawns==null?Array.Empty<PawnView>():pawns.Pawns.OrderByDescending(p=>p.DrawZ).ToArray();}
  int x0=Math.Max(0,(int)Math.Floor(-area.x/scale)),x1=Math.Min(map.Width-1,(int)Math.Ceiling((viewportWidth-area.x)/scale));
  int row0=Math.Max(0,(int)Math.Floor(-area.y/scale)),row1=Math.Min(map.Height-1,(int)Math.Ceiling((viewportHeight-area.y)/scale));
  int z0=Math.Max(0,map.Height-1-row1),z1=Math.Min(map.Height-1,map.Height-1-row0);
  for(int z=z0;z<=z1;z++)for(int x=x0;x<=x1;x++){int i=z*map.Width+x;if((map.Flags[i]&1)!=0)continue;var cell=new Rect(area.x+x*scale,area.y+(map.Height-z-1)*scale,scale+0.25f,scale+0.25f);if(TerrainTextures&&scale>=6&&indexedVisuals.TryGetValue(-map.Terrain[i]-1,out var terrain)){var tex=Session.VisualImages.Get(terrain.Key);if(tex!=null)GUI.DrawTexture(cell,tex);}if(Roofs&&(map.Flags[i]&2)!=0)Widgets.DrawBoxSolid(cell,new Color(0.2f,0.45f,0.8f,0.25f));if(WorkMarks&&(map.Flags[i]&4)!=0)DrawMark(cell,"M",new Color(1f,0.55f,0.12f));int id=map.ZoneCells.Length==0?0:map.ZoneCells[i];if(Zones&&id!=0&&indexedZoneKinds.TryGetValue(id,out var kind)){var zoneColor=kind==1?new Color(0.25f,0.85f,0.25f):new Color(0.25f,0.55f,1f);Widgets.DrawBoxSolid(cell,new Color(zoneColor.r,zoneColor.g,zoneColor.b,0.16f));var prior=GUI.color;GUI.color=zoneColor;if(z==0||map.ZoneCells[i-map.Width]!=id)Widgets.DrawLineHorizontal(cell.x,cell.y,cell.width);if(z==map.Height-1||map.ZoneCells[i+map.Width]!=id)Widgets.DrawLineHorizontal(cell.x,cell.yMax,cell.width);if(x==0||map.ZoneCells[i-1]!=id)Widgets.DrawLineVertical(cell.x,cell.y,cell.height);if(x==map.Width-1||map.ZoneCells[i+1]!=id)Widgets.DrawLineVertical(cell.xMax,cell.y,cell.height);GUI.color=prior;}}
  int pawnIndex=0;
  foreach(var e in orderedEntities){if(!VisibleEntity(e)||e.Z>z1||e.Z+e.Height<z0)continue;
   while(pawnIndex<orderedPawns.Length&&orderedPawns[pawnIndex].DrawZ>=e.Z)DrawPawn(orderedPawns[pawnIndex++],area,map,scale,viewportWidth,viewportHeight);
   var rect=new Rect(area.x+e.X*scale,area.y+(map.Height-e.Z-e.Height)*scale,e.Width*scale,e.Height*scale);if(rect.xMax<0||rect.x>viewportWidth||rect.yMax<0||rect.y>viewportHeight)continue;
   if(!Draw(indexedVisuals,e.Id,area,map.Height,e.X+e.Width/2f,e.Z+e.Height/2f,scale))DrawFallback(e,rect,scale);
   if(WorkMarks&&e.Tasks!=0)DrawTasks(rect,(TaskMarks)e.Tasks,scale);
  }
  while(pawnIndex<orderedPawns.Length)DrawPawn(orderedPawns[pawnIndex++],area,map,scale,viewportWidth,viewportHeight);
  if(Grid&&scale>=16){var color=GUI.color;GUI.color=new Color(1,1,1,0.13f);for(int x=x0;x<=x1;x++)Widgets.DrawLineVertical(area.x+x*scale,Math.Max(0,area.y),map.Height*scale);for(int z=z0;z<=z1;z++)Widgets.DrawLineHorizontal(Math.Max(0,area.x),area.y+(map.Height-z)*scale,map.Width*scale);GUI.color=color;}
 }
 static void DrawFallback(EntityView e,Rect rect,float scale){Color c=e.Relation==2?new Color(0.9f,0.18f,0.16f):e.RelatedPawn>0?new Color(0.5f,0.2f,0.2f):e.Category==4?new Color(0.2f,0.65f,1f,0.78f):e.Category==0?new Color(0.7f,0.72f,0.76f):e.Category==1?new Color(1f,0.78f,0.22f):e.Category==2?new Color(0.24f,0.62f,0.28f):ColorOf(e.Color);if(e.Category==2){var stem=new Rect(rect.center.x-Math.Max(1,scale*0.07f),rect.center.y,Math.Max(2,scale*0.14f),Math.Max(2,scale*0.38f));var leaf=new Rect(rect.center.x-scale*0.32f,rect.center.y-scale*0.34f,Math.Max(3,scale*0.64f),Math.Max(3,scale*0.45f));Widgets.DrawBoxSolid(stem,new Color(0.34f,0.25f,0.14f));Widgets.DrawBoxSolid(leaf,c);}else if(e.Category==1){var item=new Rect(rect.center.x-scale*0.28f,rect.center.y-scale*0.28f,Math.Max(3,scale*0.56f),Math.Max(3,scale*0.56f));Widgets.DrawBoxSolid(item,c);Widgets.DrawBox(item,1);}else{Widgets.DrawBoxSolid(rect,c);Widgets.DrawBox(rect,Math.Max(1,scale>=8?2:1));}}
 static void DrawMark(Rect cell,string label,Color color){float size=Math.Max(7,Math.Min(14,cell.width*0.48f));var badge=new Rect(cell.xMax-size,cell.y,size,size);Widgets.DrawBoxSolid(badge,color);if(cell.width>=13)Widgets.Label(badge,label);}
 static void DrawTasks(Rect rect,TaskMarks marks,float scale){if(scale<7){Widgets.DrawBoxSolid(new Rect(rect.x,rect.y,Math.Max(3,scale/3),Math.Max(3,scale/3)),new Color(1f,0.65f,0.1f));return;}TaskMarks[] kinds={TaskMarks.Mine,TaskMarks.Cut,TaskMarks.Harvest,TaskMarks.Deconstruct,TaskMarks.Haul,TaskMarks.Forbidden,TaskMarks.Hunt,TaskMarks.Strip,TaskMarks.Uninstall};string[] labels={"M","C","H","D","L","F","!","S","U"};int shown=0;for(int i=0;i<kinds.Length&&shown<3;i++)if((marks&kinds[i])!=0){var badge=new Rect(rect.x+shown*Math.Max(8,scale*.48f),rect.y,Math.Max(8,Math.Min(14,scale*.45f)),Math.Max(8,Math.Min(14,scale*.45f)));var c=kinds[i]==TaskMarks.Forbidden?new Color(.9f,.2f,.2f):new Color(1f,.62f,.08f);Widgets.DrawBoxSolid(badge,c);if(scale>=13)Widgets.Label(badge,labels[i]);shown++;}}
 static void DrawPawn(PawnView p,Rect area,MapView map,float scale,float viewportWidth,float viewportHeight){if(!VisiblePawn(p)||p.X<0||p.Z<0||p.X>=map.Width||p.Z>=map.Height||(map.Flags[p.Z*map.Width+p.X]&1)!=0)return;var rect=new Rect(area.x+(p.DrawX-1)*scale,area.y+(map.Height-p.DrawZ-1)*scale,2*scale,2*scale);if(rect.xMax<0||rect.x>viewportWidth||rect.yMax<0||rect.y>viewportHeight)return;if(!Draw(indexedVisuals,p.Id,area,map.Height,p.DrawX,p.DrawZ,scale)){var color=p.Relation==1?Color.cyan:p.Relation==2?new Color(0.95f,0.18f,0.16f):new Color(1f,0.78f,0.25f);Widgets.DrawBoxSolid(new Rect(area.x+p.X*scale,area.y+(map.Height-p.Z-1)*scale,scale,scale),color);Widgets.DrawBox(new Rect(area.x+p.X*scale,area.y+(map.Height-p.Z-1)*scale,scale,scale),1);}if(Labels&&scale>=12)Widgets.Label(new Rect(area.x+p.DrawX*scale-60,area.y+(map.Height-p.DrawZ)*scale+scale/2,120,24),p.Name);}
 static Color ColorOf(uint c)=>new Color32((byte)c,(byte)(c>>8),(byte)(c>>16),(byte)(c>>24));
 static bool Draw(Dictionary<int,VisualRecord> records,int id,Rect area,int height,float x,float z,float scale){if(!records.TryGetValue(id,out var v))return false;var texture=Session.VisualImages.Get(v.Key);if(texture==null)return false;var rect=new Rect(area.x+(x+v.OffsetX-v.Width/2)*scale,area.y+(height-z-v.OffsetZ-v.Height/2)*scale,v.Width*scale,v.Height*scale);var matrix=GUI.matrix;try{if(v.Angle!=0)GUIUtility.RotateAroundPivot(v.Angle,rect.center);if(v.Flip)GUIUtility.ScaleAroundPivot(new Vector2(-1,1),rect.center);GUI.DrawTexture(rect,texture,ScaleMode.StretchToFill,true);}finally{GUI.matrix=matrix;}return true;}
}
}
