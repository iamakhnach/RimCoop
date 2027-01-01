using UnityEngine;
using Verse;
namespace RimCoop {
public sealed class MapFiltersWindow:Window {
 public MapFiltersWindow(){doCloseX=true;draggable=true;absorbInputAroundWindow=true;}
 public override Vector2 InitialSize=>new Vector2(360,315);
 public override void DoWindowContents(Rect r){
  Widgets.Label(new Rect(0,0,r.width,30),CoopUi.T("Ui.MapObjectFilters"));
  bool v=NativeMapGraphics.ShowPawns;Widgets.CheckboxLabeled(new Rect(0,38,r.width,27),CoopUi.T("Ui.ColonistsAndNeutralPawns"),ref v);NativeMapGraphics.ShowPawns=v;
  v=NativeMapGraphics.ShowHostiles;Widgets.CheckboxLabeled(new Rect(0,66,r.width,27),CoopUi.T("Ui.HostilePawnsAndObjects"),ref v);NativeMapGraphics.ShowHostiles=v;
  v=NativeMapGraphics.ShowBuildings;Widgets.CheckboxLabeled(new Rect(0,94,r.width,27),CoopUi.T("Ui.BuildingsAndFurniture"),ref v);NativeMapGraphics.ShowBuildings=v;
  v=NativeMapGraphics.ShowItems;Widgets.CheckboxLabeled(new Rect(0,122,r.width,27),CoopUi.T("Ui.ItemsAndStacks"),ref v);NativeMapGraphics.ShowItems=v;
  v=NativeMapGraphics.ShowPlants;Widgets.CheckboxLabeled(new Rect(0,150,r.width,27),CoopUi.T("Ui.PlantsAndTrees"),ref v);NativeMapGraphics.ShowPlants=v;
  v=NativeMapGraphics.ShowBlueprints;Widgets.CheckboxLabeled(new Rect(0,178,r.width,27),CoopUi.T("Ui.BlueprintsAndFrames"),ref v);NativeMapGraphics.ShowBlueprints=v;
  v=NativeMapGraphics.ShowOther;Widgets.CheckboxLabeled(new Rect(0,206,r.width,27),CoopUi.T("Ui.OtherObjects"),ref v);NativeMapGraphics.ShowOther=v;
  if(Widgets.ButtonText(new Rect(0,250,r.width/2-5,30),CoopUi.T("Ui.ShowAll"))){NativeMapGraphics.ShowPawns=NativeMapGraphics.ShowHostiles=NativeMapGraphics.ShowBuildings=NativeMapGraphics.ShowItems=NativeMapGraphics.ShowPlants=NativeMapGraphics.ShowBlueprints=NativeMapGraphics.ShowOther=true;}
  if(Widgets.ButtonText(new Rect(r.width/2+5,250,r.width/2-5,30),CoopUi.T("Ui.HideProps"))){NativeMapGraphics.ShowBuildings=NativeMapGraphics.ShowItems=NativeMapGraphics.ShowPlants=NativeMapGraphics.ShowOther=false;NativeMapGraphics.ShowPawns=NativeMapGraphics.ShowHostiles=NativeMapGraphics.ShowBlueprints=true;}
 }
}
}
