using System;
using HarmonyLib;
using Verse;
namespace RimCoop {
// Synchronous main-thread context only. Does not move the host camera or invoke UI map switching.
internal static class MapContext {
 static readonly System.Reflection.FieldInfo index=AccessTools.Field(typeof(Game),"currentMapIndex");
 public static T Run<T>(Map map,Func<T> action){var game=Current.Game;int next=Find.Maps.IndexOf(map);if(next<0)throw new InvalidOperationException("Map was removed");var previous=index.GetValue(game);try{index.SetValue(game,checked((sbyte)next));return action();}finally{if(ReferenceEquals(Current.Game,game))index.SetValue(game,previous);}}
}
}
