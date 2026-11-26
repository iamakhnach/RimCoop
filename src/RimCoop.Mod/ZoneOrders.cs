using System;
using System.Collections.Generic;
using System.Linq;
using RimCoop.Core;
using RimWorld;
using Verse;
namespace RimCoop {
public static class ZoneOrders {
 public static List<ZoneOption> Catalogue()=>DefDatabase<ThingDef>.AllDefs.Where(d=>d.EverStorable(true)||d.category==ThingCategory.Plant&&d.plant.sowTags.Contains("Ground")&&Command_SetPlantToGrow.IsPlantAvailable(d,Find.CurrentMap)).OrderBy(d=>d.label).Select(d=>new ZoneOption{Def=d.defName,Label=d.LabelCap,Plant=d.category==ThingCategory.Plant}).ToList();
 public static void Capture(Map map,MapView view){
  view.ZoneCells=new int[view.Width*view.Height];
  foreach(var zone in map.zoneManager.AllZones.OrderBy(z=>z.ID)){
   if(!(zone is Zone_Growing)&&!(zone is Zone_Stockpile))continue;
   var z=new ZoneView{Id=checked(zone.ID+1),Kind=(byte)(zone is Zone_Growing?1:0),Label=zone.label};
   if(zone is Zone_Growing grow){z.Plant=grow.PlantDefToGrow.defName;z.Sow=grow.allowSow;z.Harvest=grow.allowCut;}
   if(zone is Zone_Stockpile stock){z.QualityMin=(byte)stock.settings.filter.AllowedQualityLevels.min;z.QualityMax=(byte)stock.settings.filter.AllowedQualityLevels.max;z.HpMin=stock.settings.filter.AllowedHitPointsPercents.min;z.HpMax=stock.settings.filter.AllowedHitPointsPercents.max;z.Priority=(byte)stock.settings.Priority;z.Allowed=stock.settings.filter.AllowedThingDefs.Select(d=>d.defName).OrderBy(d=>d,StringComparer.Ordinal).ToList();}
   view.Zones.Add(z);foreach(var cell in zone.Cells)view.ZoneCells[cell.z*view.Width+cell.x]=z.Id;
  }
 }
 public static string? Apply(Intent c,Map map){
  if(map!=Find.CurrentMap)return "Host changed map; wait for its new view";
  if(DebugSettings.godMode)return "Remote colony orders are disabled in god mode";
  if(!Enum.IsDefined(typeof(ZoneAction),c.Value))return "Unknown zone action";
  var action=(ZoneAction)c.Value;var zone=map.zoneManager.AllZones.FirstOrDefault(z=>z.ID+1==c.Target);
  if(action==ZoneAction.Stockpile||action==ZoneAction.Growing||action==ZoneAction.Expand||action==ZoneAction.Shrink){
   bool create=action==ZoneAction.Stockpile||action==ZoneAction.Growing;
   if(!create&&zone==null)return "Zone no longer exists";
   if(!create&&!(zone is Zone_Growing)&&!(zone is Zone_Stockpile))return "Unsupported zone";
   int minX=Math.Min(c.X,c.X2),maxX=Math.Max(c.X,c.X2),minZ=Math.Min(c.Z,c.Z2),maxZ=Math.Max(c.Z,c.Z2);
   if(minX<0||minZ<0||maxX>=map.Size.x||maxZ>=map.Size.z||(long)(maxX-minX+1)*(maxZ-minZ+1)>4096)return "Invalid zone rectangle (maximum 4096 cells)";
   bool grow=action==ZoneAction.Growing||zone is Zone_Growing;Designator_ZoneAdd checker=grow?(Designator_ZoneAdd)new Designator_ZoneAdd_Growing():new Designator_ZoneAddStockpile_Resources();
   var cells=new List<IntVec3>();
   for(int z=minZ;z<=maxZ;z++)for(int x=minX;x<=maxX;x++){
    var cell=new IntVec3(x,0,z);var existing=map.zoneManager.ZoneAt(cell);
    if(action==ZoneAction.Shrink){if(cell.Fogged(map))return "Zone cell is hidden";if(existing==zone)cells.Add(cell);continue;}
    if(existing!=null&&(create||existing!=zone))return "Rectangle overlaps another zone";
    var can=checker.CanDesignateCell(cell);if(!can.Accepted)return string.IsNullOrEmpty(can.Reason)?"Cell cannot belong to this zone":can.Reason;
    if(existing==null)cells.Add(cell);
   }
   if(cells.Count==0)return "No zone cells would change";
   if(!create&&action==ZoneAction.Expand&&!cells.Any(cell=>GenAdj.CardinalDirections.Any(d=>map.zoneManager.ZoneAt(cell+d)==zone)))return "Expansion must touch the selected zone";
   if(create){zone=grow?(Zone)new Zone_Growing(map.zoneManager):new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile,map.zoneManager);map.zoneManager.RegisterZone(zone);}
   foreach(var cell in cells){if(action==ZoneAction.Shrink)zone!.RemoveCell(cell);else zone!.AddCell(cell);}
   zone!.CheckContiguous();if(zone is Zone_Stockpile storage)storage.slotGroup.RemoveHaulDesignationOnStoredThings();return null;
  }
  if(zone==null)return "Zone no longer exists";
  if(action==ZoneAction.Delete){zone.Delete(false);return null;}
  if(action==ZoneAction.Rename){if(string.IsNullOrWhiteSpace(c.Def)||c.Def.Length>80||c.Def.Any(char.IsControl))return "Invalid zone name";zone.label=c.Def;return null;}
  if(zone is Zone_Growing growing){
   if(action==ZoneAction.Plant){var def=DefDatabase<ThingDef>.GetNamedSilentFail(c.Def);if(def?.category!=ThingCategory.Plant||!PlantUtility.CanSowOnGrower(def,growing)||!Command_SetPlantToGrow.IsPlantAvailable(def,map))return "Plant is unavailable for this zone";growing.SetPlantDefToGrow(def);return null;}
   if(action==ZoneAction.Sow||action==ZoneAction.Harvest){if(c.Pawn!=0&&c.Pawn!=1)return "Invalid zone toggle";if(action==ZoneAction.Sow)growing.allowSow=c.Pawn==1;else growing.allowCut=c.Pawn==1;return null;}
  }
  if(zone is Zone_Stockpile stockpile){
   if(action==ZoneAction.Quality){if(c.X<0||c.Z>6||c.X>c.Z)return "Invalid quality range";stockpile.settings.filter.AllowedQualityLevels=new QualityRange((QualityCategory)c.X,(QualityCategory)c.Z);return null;}
   if(action==ZoneAction.Hitpoints){if(c.X<0||c.Z>100||c.X>c.Z)return "Invalid hit point percentages";stockpile.settings.filter.AllowedHitPointsPercents=new FloatRange(c.X/100f,c.Z/100f);return null;}
   if(action==ZoneAction.Priority){if(c.Pawn<0||c.Pawn>5)return "Invalid storage priority";stockpile.settings.Priority=(StoragePriority)c.Pawn;return null;}
   if(action==ZoneAction.ClearFilter){stockpile.settings.filter.SetDisallowAll();return null;}
   if(action==ZoneAction.AllFilter){stockpile.settings.filter.SetAllowAll(null);return null;}
   if(action==ZoneAction.Allow||action==ZoneAction.Disallow){var def=DefDatabase<ThingDef>.GetNamedSilentFail(c.Def);if(def==null||!def.EverStorable(true))return "Item cannot be stored";stockpile.settings.filter.SetAllow(def,action==ZoneAction.Allow);return null;}
  }
  return "Action is unavailable for this zone";
 }
}
}
