using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace MinimapPreview {
/// <summary>Marks the player puts on the map (right click on the minimap or Alt + left click): seen for a few seconds.</summary>
internal static class Pings {
 const float Seconds = 8f;
 static readonly List<(Map Map, IntVec3 Cell, float At)> pings = new List<(Map, IntVec3, float)>();

 internal static void Add(Map map, IntVec3 cell) {
  if (map != null && cell.InBounds(map)) pings.Add((map, cell, Time.realtimeSinceStartup));
 }

 internal static IEnumerable<(IntVec3 cell, float age)> On(Map map) {
  float now = Time.realtimeSinceStartup;
  pings.RemoveAll(p => now - p.At > Seconds);
  foreach (var p in pings) if (p.Map == map) yield return (p.Cell, now - p.At);
 }

 internal static void Clear() => pings.Clear();

 internal static void DrawWorld() {
  var map = Find.CurrentMap;
  if (map == null) return;
  foreach (var (cell, age) in On(map)) {
   var center = cell.ToVector3Shifted();
   GenDraw.DrawCircleOutline(center, 1.2f + 1.8f * ((age * 1.5f) % 1f), SimpleColor.Yellow);
   GenDraw.DrawCircleOutline(center, 0.7f, SimpleColor.Yellow);
  }
 }
}

[HarmonyPatch(typeof(MapInterface), nameof(MapInterface.MapInterfaceUpdate))]
static class PingDrawPatch {
 static void Postfix() { if (!Entry.CoopRunning) Pings.DrawWorld(); }
}

[HarmonyPatch(typeof(MapInterface), nameof(MapInterface.HandleMapClicks))]
static class PingClickPatch {
 static void Prefix() {
  var ev = Event.current;
  if (ev == null || ev.type != EventType.MouseDown || ev.button != 0 || !ev.alt || Entry.CoopRunning || !MiniMap.Wanted) return;
  var cell = UI.MouseCell();
  var map = Find.CurrentMap;
  if (WorldRendererUtility.WorldSelected || !cell.InBounds(map)) return;
  Pings.Add(map, cell);
  ev.Use();
 }
}

/// <summary>Leaving a game: the maps and the minimap's picture are let go.</summary>
[HarmonyPatch(typeof(Verse.Profile.MemoryUtility), nameof(Verse.Profile.MemoryUtility.ClearAllMapsAndWorld))]
static class ReleasePatch {
 static void Postfix() { MiniMap.Release(); Pings.Clear(); }
}
}
