using System;
using System.Collections.Generic;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// What other players are about to do on the map. For zones, areas and orders: a frame in their colour around
/// the cell or the rectangle being dragged. For building and moving: the ghost of the building under their cursor, turned as they
/// turned it, framed in their colour, with their nickname under it. Travels with the cursor. Pictures only: nothing here
/// touches the game, and place workers are not run.
/// </summary>
internal static class PlacementPreview {
 static readonly System.Reflection.PropertyInfo thingToInstall = AccessTools.Property(typeof(Designator_Install), "ThingToInstall");
 static readonly System.Reflection.FieldInfo placingRot = AccessTools.Field(typeof(Designator_Place), "placingRot");
 static readonly List<IntVec3> cells = new List<IntVec3>();

 /// <summary>This player's building tool, written into the cursor that goes to the others.</summary>
 internal static void Capture(CursorInfo c) {
  var tool = Find.DesignatorManager?.SelectedDesignator;
  if (c.World || tool == null || tool is Designator_MoveGravship) return;
  if (!(tool is Designator_Place place)) { c.UsingTool = true; CaptureDrag(c); return; }
  // The move tool takes its building from the selection; with none, asking for its def would throw.
  var moved = place is Designator_Install ? thingToInstall?.GetValue(place) as Thing : null;
  if (place is Designator_Install && moved == null) return;
  var def = place.PlacingDef;
  if (def == null) return;
  ThingDef? stuff = null;
  if (place is Designator_Build build) stuff = def is ThingDef made && made.MadeFromStuff ? build.StuffDef ?? GenStuff.DefaultStuffFor(made) : null;
  else stuff = moved?.Stuff;
  c.PlacingDef = def.defName;
  c.PlacingStuff = stuff?.defName ?? "";
  c.PlacingRot = placingRot?.GetValue(place) is Rot4 rot ? rot.AsByte : (byte)0;
  CaptureDrag(c);
 }

 /// <summary>The cells being dragged; a filled rectangle, or more cells than fit, goes as its two corners.</summary>
 static void CaptureDrag(CursorInfo c) {
  var dragger = Find.DesignatorManager.Dragger;
  if (dragger == null || !dragger.Dragging) return;
  var drag = dragger.DragCells;
  if (drag.Count == 0) return;
  int minX = int.MaxValue, minZ = int.MaxValue, maxX = int.MinValue, maxZ = int.MinValue;
  for (int i = 0; i < drag.Count; i++) { var d = drag[i]; minX = Math.Min(minX, d.x); minZ = Math.Min(minZ, d.z); maxX = Math.Max(maxX, d.x); maxZ = Math.Max(maxZ, d.z); }
  if (drag.Count > 1 && (drag.Count == (long)(maxX - minX + 1) * (maxZ - minZ + 1) || drag.Count > CursorWire.MaxDragCells)) {
   c.DragRect = true;
   c.DragCells.Add((minX, minZ));
   c.DragCells.Add((maxX, maxZ));
  } else for (int i = 0; i < drag.Count; i++) c.DragCells.Add((drag[i].x, drag[i].z));
 }

 static BuildableDef? DefOf(CursorInfo c) =>
  c.PlacingDef.Length == 0 ? null : (BuildableDef?)DefDatabase<ThingDef>.GetNamedSilentFail(c.PlacingDef) ?? DefDatabase<TerrainDef>.GetNamedSilentFail(c.PlacingDef);

 /// <summary>Where the nickname goes while a player is placing: just under the ghost, so it does not cover it.</summary>
 internal static Vector2? NamePosition(CursorInfo c) {
  var def = DefOf(c);
  if (def == null || c.DragCells.Count > 0) return null;
  var rect = GenAdj.OccupiedRect(new IntVec3((int)Math.Floor(c.X), 0, (int)Math.Floor(c.Z)), new Rot4(c.PlacingRot & 3), def.Size);
  return new Vector3((rect.minX + rect.maxX + 1) / 2f, 0f, rect.minZ).MapToUIPosition() + new Vector2(0f, 10f);
 }

 /// <summary>Every frame the map is drawn.</summary>
 internal static void Draw() {
  var map = Find.CurrentMap;
  if (map == null || WorldRendererUtility.WorldSelected) return;
  // While the game waits for the host to place a mod's arrivals, the host's ghost shows even with cursors hidden.
  bool all = RimCoopSettings.Current.showCursors, hostOnly = !all && ModHooks.HoldsClock?.Invoke() == true;
  if (!all && !hostOnly) return;
  foreach (var c in Session.OtherCursors) {
   if (c.World || c.Map != map.uniqueID || hostOnly && c.Color != 0) continue;
   var def = DefOf(c);
   if (def == null && !c.UsingTool) continue;
   try { Draw(map, c, def); }
   catch (Exception e) { Log.ErrorOnce("[RimCoop] Could not draw another player's tool: " + e.Message, 0x504C4143); }
  }
 }

 const int MostFramedCells = 2500;

 static void Draw(Map map, CursorInfo c, BuildableDef? def) {
  var color = Squads.PlayerColor(c.Name, c.Color);
  var rotation = new Rot4(c.PlacingRot & 3);
  var thing = def as ThingDef;
  var stuff = c.PlacingStuff.Length == 0 ? null : DefDatabase<ThingDef>.GetNamedSilentFail(c.PlacingStuff);
  var ghost = new Color(color.r, color.g, color.b, 0.6f);
  cells.Clear();
  void At(IntVec3 cell) {
   if (!cell.InBounds(map)) return;
   if (def == null) { cells.Add(cell); return; }
   if (thing?.graphic != null)
    GhostDrawer.DrawGhostThing(cell, rotation, thing, null, ghost, AltitudeLayer.Blueprint, null, false, stuff);
   foreach (var covered in GenAdj.OccupiedRect(cell, rotation, def.Size)) if (covered.InBounds(map)) cells.Add(covered);
  }
  if (c.DragRect && c.DragCells.Count == 2) {
   var (minX, minZ) = c.DragCells[0];
   var (maxX, maxZ) = c.DragCells[1];
   long area = (long)(maxX - minX + 1) * (maxZ - minZ + 1);
   if (area <= 0) return;
   if (area > (def == null ? MostFramedCells : CursorWire.MaxDragCells)) { Outline(color, minX, minZ, maxX + 1, maxZ + 1); return; }
   for (int x = minX; x <= maxX; x++) for (int z = minZ; z <= maxZ; z++) At(new IntVec3(x, 0, z));
  } else if (c.DragCells.Count == 0) At(new IntVec3((int)Math.Floor(c.X), 0, (int)Math.Floor(c.Z)));
  else foreach (var (x, z) in c.DragCells) At(new IntVec3(x, 0, z));
  if (cells.Count > 0) GenDraw.DrawFieldEdges(cells, color);
 }

 /// <summary>A rectangle too large to frame cell by cell: its four sides.</summary>
 static void Outline(Color color, int minX, int minZ, int maxX, int maxZ) {
  var material = SolidColorMaterials.SimpleSolidColorMaterial(color);
  float y = AltitudeLayer.MetaOverlays.AltitudeFor();
  Vector3 a = new Vector3(minX, y, minZ), b = new Vector3(maxX, y, minZ), d = new Vector3(maxX, y, maxZ), e = new Vector3(minX, y, maxZ);
  GenDraw.DrawLineBetween(a, b, material, 0.2f); GenDraw.DrawLineBetween(b, d, material, 0.2f);
  GenDraw.DrawLineBetween(d, e, material, 0.2f); GenDraw.DrawLineBetween(e, a, material, 0.2f);
 }
}

[HarmonyPatch(typeof(MapInterface), nameof(MapInterface.MapInterfaceUpdate))]
static class PlacementPreviewDrawPatch {
 static void Postfix() { if (Session.LockstepInputActive && Current.ProgramState == ProgramState.Playing) PlacementPreview.Draw(); }
}
}
