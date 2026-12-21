using System;
using System.Linq;
using RimCoop.Core;
using RimWorld;
using Verse;
namespace RimCoop {
public static class AreaOrders {
 static bool Eligible(Pawn p)=>p.Spawned&&!p.Dead&&p.Faction==Faction.OfPlayer&&p.playerSettings?.SupportsAllowedAreas==true;
 public static AreaState Capture(Map map){var s=new AreaState{Map=map.uniqueID.ToString(),Tick=Find.TickManager.TicksGame,Width=map.Size.x,Height=map.Size.z};foreach(var a in map.areaManager.AllAreas.Where(a=>a.AssignableAsAllowed()).OrderBy(a=>a.ID)){var v=new AllowedAreaView{Id=checked(a.ID+1),Color=Pack(a.Color),Label=a.Label,Editable=a is Area_Allowed,Cells=new byte[(s.Width*s.Height+7)/8]};foreach(var c in a.ActiveCells){int i=c.z*s.Width+c.x;v.Cells[i/8]|=(byte)(1<<(i%8));}s.Areas.Add(v);}foreach(var p in map.mapPawns.AllPawnsSpawned.Where(Eligible).OrderBy(p=>p.thingIDNumber)){var a=p.playerSettings.AreaRestrictionInPawnCurrentMap;s.Pawns.Add(new AreaPawnView{Id=p.thingIDNumber,Name=p.LabelShort,Area=a?.AssignableAsAllowed()==true?a.ID+1:0,Respects=p.playerSettings.RespectsAllowedArea&&!p.Drafted});}return s;}
 static uint Pack(UnityEngine.Color value){UnityEngine.Color32 c=value;return (uint)(c.r|(c.g<<8)|(c.b<<16)|(c.a<<24));}
 static bool Name(string text)=>!string.IsNullOrWhiteSpace(text)&&text.Length<=80&&!text.Any(char.IsControl);
 public static string? Apply(Intent c,Map map){
  if(!Enum.IsDefined(typeof(AreaAction),c.Value))return "Unknown allowed area action";var action=(AreaAction)c.Value;var area=map.areaManager.AllAreas.Where(a=>a.AssignableAsAllowed()).FirstOrDefault(a=>a.ID+1==c.Target);
  if(action==AreaAction.Assign){if(c.Target!=0&&area==null)return "Allowed area no longer exists";var p=map.mapPawns.AllPawnsSpawned.FirstOrDefault(p=>p.thingIDNumber==c.Pawn);if(p==null||!Eligible(p))return "Pawn does not support allowed areas";p.playerSettings.AreaRestrictionInPawnCurrentMap=area;return null;}
  // An empty name (from the vanilla area dialog) keeps the game's default label.
  if(action==AreaAction.Create){if(c.Def.Length>0&&!Name(c.Def))return "Invalid area name";if(!map.areaManager.TryMakeNewAllowed(out var added))return "Maximum 10 allowed areas";if(c.Def.Length>0)added.SetLabel(c.Def);return null;}
  if(area==null)return "Allowed area no longer exists";if(!(area is Area_Allowed allowed))return "Built-in area is read-only";
  if(action==AreaAction.Rename){if(!Name(c.Def))return "Invalid area name";allowed.SetLabel(c.Def);return null;}
  if(action==AreaAction.Color){if(c.X<0||c.X>0xFFFFFF)return "Invalid RGB color";allowed.SetColor(new UnityEngine.Color((c.X>>16&255)/255f,(c.X>>8&255)/255f,(c.X&255)/255f));return null;}
  if(action==AreaAction.Copy){var source=map.areaManager.AllAreas.FirstOrDefault(a=>a.ID+1==c.Pawn&&a.AssignableAsAllowed());if(source==null||source==area)return "Select another source area";var cells=source.ActiveCells.ToArray();area.Clear();foreach(var cell in cells)area[cell]=true;return null;}
  if(action==AreaAction.Delete){area.Delete();return null;}
  if(action==AreaAction.Clear){area.Clear();return null;}
  if(action==AreaAction.Invert){area.Invert();return null;}
  if(action==AreaAction.Add||action==AreaAction.Remove){int x=Math.Min(c.X,c.X2),z=Math.Min(c.Z,c.Z2),maxX=Math.Max(c.X,c.X2),maxZ=Math.Max(c.Z,c.Z2);if(x<0||z<0||maxX>=map.Size.x||maxZ>=map.Size.z||(long)(maxX-x+1)*(maxZ-z+1)>4096)return "Invalid area rectangle (maximum 4096 cells)";for(int zz=z;zz<=maxZ;zz++)for(int xx=x;xx<=maxX;xx++)if(new IntVec3(xx,0,zz).Fogged(map))return "Area rectangle contains hidden cells";for(int zz=z;zz<=maxZ;zz++)for(int xx=x;xx<=maxX;xx++)area[new IntVec3(xx,0,zz)]=action==AreaAction.Add;return null;}
  return "Unsupported allowed area action";
 }
}
}
