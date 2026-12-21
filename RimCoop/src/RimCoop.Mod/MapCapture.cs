using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RimCoop.Core;
using UnityEngine;
using Verse;
using RimWorld;

namespace RimCoop {
public static class MapCapture {
 public static uint Pack(Color color){Color32 c=color;return (uint)(c.r|(c.g<<8)|(c.b<<16)|(c.a<<24));}
 static Color TerrainColor(TerrainDef def){
  Color c=def.DrawColor;if(c.r<0.95f||c.g<0.95f||c.b<0.95f)return c;
  string name=def.defName.ToLowerInvariant();
  if(name.Contains("water"))return new Color(0.2f,0.4f,0.58f);
  if(name.Contains("ice")||name.Contains("snow"))return new Color(0.75f,0.85f,0.9f);
  if(name.Contains("sand"))return new Color(0.7f,0.63f,0.43f);
  if(name.Contains("marsh"))return new Color(0.35f,0.4f,0.24f);
  if(name.Contains("soil"))return new Color(0.43f,0.37f,0.26f);
  if(name.Contains("wood"))return new Color(0.55f,0.4f,0.25f);
  return new Color(0.5f,0.51f,0.48f);
 }
 public static MapView Capture(Map map,long revision){
  if(map.Size.x>512||map.Size.z>512)throw new InvalidDataException("Observer supports maps up to 512×512");
  var result=new MapView{Id=map.uniqueID.ToString(),Revision=revision,Tick=Find.TickManager.TicksGame,Width=map.Size.x,Height=map.Size.z,Terrain=new ushort[map.Size.x*map.Size.z],Flags=new byte[map.Size.x*map.Size.z]};
  var palette=new Dictionary<TerrainDef,ushort>();
  for(int z=0;z<result.Height;z++)for(int x=0;x<result.Width;x++){
   var cell=new IntVec3(x,0,z);var def=map.terrainGrid.TerrainAt(cell);
   if(!palette.TryGetValue(def,out ushort index)){
    if(palette.Count>=4096)throw new InvalidDataException("Terrain palette too large");
    index=(ushort)palette.Count;palette.Add(def,index);result.Palette.Add(new TerrainView{Def=def.defName,Color=Pack(TerrainColor(def))});
   }
   int i=z*result.Width+x;result.Terrain[i]=index;result.Flags[i]=(byte)((map.fogGrid.IsFogged(cell)?1:0)|(map.roofGrid.RoofAt(cell)!=null?2:0)|(map.designationManager.DesignationAt(cell,DesignationDefOf.Mine)!=null?4:0));
  }
  foreach(var t in map.listerThings.AllThings.OrderBy(t=>t.thingIDNumber)){
   if(t is Pawn||!t.Spawned||t.Destroyed||map.fogGrid.IsFogged(t.Position))continue;
   var rect=t.OccupiedRect();if(rect.minX<0||rect.minZ<0||rect.maxX>=result.Width||rect.maxZ>=result.Height)continue;
   if(result.Entities.Count>=MapWire.MaxEntities)throw new InvalidDataException("Observer entity limit reached");
   int hp=t.def.useHitPoints?Math.Max(0,t.HitPoints):0,max=t.def.useHitPoints?Math.Max(hp,t.MaxHitPoints):0;
   result.Entities.Add(new EntityView{Id=t.thingIDNumber,X=rect.minX,Z=rect.minZ,Width=rect.Width,Height=rect.Height,Rotation=t.Rotation.AsInt,Count=t.stackCount,HitPoints=hp,MaxHitPoints=max,Relation=(byte)(t.Faction==Faction.OfPlayer?1:t.HostileTo(Faction.OfPlayer)?2:0),Tasks=DesignationOrders.Marks(t,map),RelatedPawn=t is Corpse corpse?corpse.InnerPawn.thingIDNumber:0,Def=t.def.defName,Label=t.LabelShort,Color=Pack(t.DrawColor),Category=(byte)((t is Blueprint||t is RimWorld.Frame)&&t.Faction==Faction.OfPlayer?4:t.def.category==ThingCategory.Building?0:t.def.category==ThingCategory.Item?1:t.def.category==ThingCategory.Plant?2:3)});
  }
  ZoneOrders.Capture(map,result);MapWire.Validate(result);return result;
 }
}
}
