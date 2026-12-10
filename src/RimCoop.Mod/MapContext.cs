using System;
using HarmonyLib;
using Verse;
namespace RimCoop {
// Synchronous main-thread context only. Does not move the host camera or invoke UI map switching.
internal static class MapContext {
 static readonly System.Reflection.FieldInfo index=AccessTools.Field(typeof(Game),"currentMapIndex");
 public static T Run<T>(Map map,Func<T> action){var game=Current.Game;int next=Find.Maps.IndexOf(map);if(next<0)throw new InvalidOperationException("Map was removed");var previous=Find.CurrentMap;try{index.SetValue(game,checked((sbyte)next));return action();}finally{if(ReferenceEquals(Current.Game,game))Restore(game,previous);}}

 /// <summary>
 /// Shows this player the map they had before. By map, not by number: a command may have removed or regenerated
 /// maps, and a number past the end of the list crashes the game. A player whose map is gone sees the one the
 /// command switched to, any other map, or the world.
 /// </summary>
 internal static void Restore(Game game,Map? previous){
  int at=previous==null?-1:Find.Maps.IndexOf(previous);
  if(previous!=null&&at<0){
   int now=Convert.ToInt32(index.GetValue(game));
   at=now>=0&&now<Find.Maps.Count?now:Find.Maps.Count>0?0:-1;
   if(at<0&&Find.World!=null)Find.World.renderer.wantedMode=RimWorld.Planet.WorldRenderMode.Planet;
  }
  index.SetValue(game,checked((sbyte)at));
 }
}
}
