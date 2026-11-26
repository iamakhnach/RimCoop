using UnityEngine;
using Verse;
namespace RimCoop {
public sealed class MapLayersWindow:Window {
 public MapLayersWindow(){doCloseX=true;draggable=true;absorbInputAroundWindow=true;}
 public override Vector2 InitialSize=>new Vector2(430,530);
 public override void DoWindowContents(Rect r){
  Widgets.Label(new Rect(0,0,r.width,30),"Map layers");
  bool value=NativeMapGraphics.TerrainTextures;Widgets.CheckboxLabeled(new Rect(0,38,r.width,28),"Terrain textures",ref value);NativeMapGraphics.TerrainTextures=value;
  value=NativeMapGraphics.Roofs;Widgets.CheckboxLabeled(new Rect(0,70,r.width,28),"Roof overlays",ref value);NativeMapGraphics.Roofs=value;
  value=NativeMapGraphics.Zones;Widgets.CheckboxLabeled(new Rect(0,102,r.width,28),"Stockpile and growing zones",ref value);NativeMapGraphics.Zones=value;
  value=NativeMapGraphics.WorkMarks;Widgets.CheckboxLabeled(new Rect(0,134,r.width,28),"Work designations and forbidden marks",ref value);NativeMapGraphics.WorkMarks=value;
  value=NativeMapGraphics.Grid;Widgets.CheckboxLabeled(new Rect(0,166,r.width,28),"Cell grid",ref value);NativeMapGraphics.Grid=value;
  value=NativeMapGraphics.Labels;Widgets.CheckboxLabeled(new Rect(0,198,r.width,28),"Pawn names",ref value);NativeMapGraphics.Labels=value;
  Widgets.DrawLineHorizontal(0,230,r.width);
  Widgets.Label(new Rect(0,236,r.width,24),"Work mark key");
  Mark("M", "Mine", 0, 263, r.width/2-8);Mark("C", "Cut plants", r.width/2, 263, r.width/2-8);
  Mark("H", "Harvest", 0, 285, r.width/2-8);Mark("D", "Deconstruct", r.width/2, 285, r.width/2-8);
  Mark("L", "Haul", 0, 307, r.width/2-8);Mark("F", "Forbidden", r.width/2, 307, r.width/2-8);
  Mark("!", "Hunt", 0, 329, r.width/2-8);Mark("S", "Strip", r.width/2, 329, r.width/2-8);
  Widgets.Label(new Rect(0,351,r.width,20),"U = Uninstall · blue = stockpile · green = growing zone");
  Widgets.DrawLineHorizontal(0,378,r.width);Widgets.Label(new Rect(0,383,r.width,24),"Overview map markers");
  value=NativeMapGraphics.MiniColonists;Widgets.CheckboxLabeled(new Rect(0,408,r.width,27),"Colonists and neutral pawns",ref value);NativeMapGraphics.MiniColonists=value;
  value=NativeMapGraphics.MiniHostiles;Widgets.CheckboxLabeled(new Rect(0,436,r.width,27),"Hostile pawns and threats",ref value);NativeMapGraphics.MiniHostiles=value;
  value=NativeMapGraphics.MiniBlueprints;Widgets.CheckboxLabeled(new Rect(0,464,r.width,27),"Blueprints",ref value);NativeMapGraphics.MiniBlueprints=value;
  value=NativeMapGraphics.MiniView;Widgets.CheckboxLabeled(new Rect(0,492,r.width,27),"Current view rectangle",ref value);NativeMapGraphics.MiniView=value;
 }
 static void Mark(string code,string label,float x,float y,float width){Widgets.DrawBoxSolid(new Rect(x,y+4,15,15),new Color(1f,.62f,.08f));Widgets.Label(new Rect(x+20,y,width-20,22),code+" · "+label);}
}
}
