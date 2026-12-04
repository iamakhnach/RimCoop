using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Frame = RimCoop.Core.Frame;

namespace RimCoop {
/// <summary>
/// Other players' mouse cursors on the map, and a strip of player names to jump to where each one is
/// looking. Outside the shared simulation: a guest sends its cursor to the host five times a second, the
/// host sends everyone the cursors of the others. Nothing here touches the game.
/// </summary>
public static partial class Session {
 static readonly Dictionary<Peer, CursorInfo> peerCursors = new Dictionary<Peer, CursorInfo>();
 static List<CursorInfo> otherCursors = new List<CursorInfo>();
 static double nextCursorSend;
 const double CursorInterval = 0.2;

 internal static IReadOnlyList<CursorInfo> OtherCursors => otherCursors;

 static readonly Color[] cursorColors = {
  new Color(1f, 0.85f, 0.2f), new Color(0.35f, 0.8f, 1f), new Color(1f, 0.45f, 0.45f), new Color(0.5f, 1f, 0.5f),
  new Color(0.85f, 0.55f, 1f), new Color(1f, 0.65f, 0.25f), new Color(0.6f, 1f, 0.95f), new Color(1f, 0.6f, 0.85f),
 };
 internal static Color CursorColor(byte index) => cursorColors[index % cursorColors.Length];

 /// <summary>This player's cursor and selection: on a map, or on the world map (tile under the mouse).</summary>
 static CursorInfo? OwnCursor() {
  if (Current.ProgramState != ProgramState.Playing || !LockstepInputActive) return null;
  var c = new CursorInfo { Name = PlayerName };
  try {
   if (WorldRendererUtility.WorldSelected) {
    c.World = true;
    var tile = GenWorld.MouseTile(false);
    if (tile.Valid) { c.Tile = tile.tileId; c.Layer = tile.Layer?.LayerID ?? 0; }
   } else {
    var map = Find.CurrentMap;
    if (map == null) return null;
    var mouse = UI.MouseMapPosition();
    var cam = Find.CameraDriver.MapPosition;
    c.Map = map.uniqueID; c.X = mouse.x; c.Z = mouse.z; c.CamX = cam.x; c.CamZ = cam.z;
   }
   c.PlacingGravship = Hosting && Find.DesignatorManager?.SelectedDesignator is Designator_MoveGravship;
   foreach (var o in Find.Selector.SelectedObjectsListForReading) if (o is Thing t && t.Spawned && c.Things.Count < CursorWire.MaxSelected) c.Things.Add(t.thingIDNumber);
   foreach (var o in Find.WorldSelector.SelectedObjects) if (o != null && c.WorldObjects.Count < CursorWire.MaxSelected) c.WorldObjects.Add(o.ID);
  } catch { return null; }
  return c;
 }

 /// <summary>Host: a guest's Cursor frame.</summary>
 internal static bool HostHandleCursor(Peer peer, Frame frame) {
  if (frame.Kind != Kind.Cursor) return false;
  var c = CursorWire.Own(frame.Payload);
  c.Name = NameOf(peer);
  peerCursors[peer] = c;
  return true;
 }

 /// <summary>Guest: the Cursors frame (everyone but this player).</summary>
 internal static bool ClientHandleCursors(Frame frame) {
  if (frame.Kind != Kind.Cursors) return false;
  otherCursors = CursorWire.Decode(frame.Payload);
  return true;
 }

 /// <summary>Called every frame by the session update.</summary>
 internal static void PumpCursors() {
  double now = Time.realtimeSinceStartup;
  if (now < nextCursorSend) return;
  // Faster while the host moves the gravship's landing spot: guests follow the ship's outline.
  nextCursorSend = now + (Hosting && Find.DesignatorManager?.SelectedDesignator is Designator_MoveGravship ? 0.05 : CursorInterval);
  if (Hosting) {
   foreach (var stale in peerCursors.Keys.Where(p => !guests.Contains(p) || !p.Connected).ToList()) peerCursors.Remove(stale);
   var connected = guests.Where(g => g.Connected).ToList();
   // Colours by place in the session: the host 0, guests 1, 2, …
   var all = new List<(Peer? peer, CursorInfo c)>();
   var own = OwnCursor();
   if (own != null) { own.Color = 0; all.Add((null, own)); }
   for (int i = 0; i < connected.Count; i++) if (peerCursors.TryGetValue(connected[i], out var pc)) { pc.Color = (byte)(i + 1); all.Add((connected[i], pc)); }
   otherCursors = all.Where(e => e.peer != null).Select(e => e.c).ToList();
   foreach (var g in connected) {
    var list = all.Where(e => e.peer != g).Select(e => e.c).Take(CursorWire.MaxCursors).ToList();
    try { g.Send(Kind.Cursors, CursorWire.Encode(list)); } catch (Exception e) { Log.Warning("[RimCoop] Cursor send failed: " + e.Message); }
   }
  } else if (client != null && client.Connected) {
   var own = OwnCursor();
   if (own != null && client.OutgoingCount < 32) { try { client.Send(Kind.Cursor, CursorWire.Own(own)); } catch { } }
  }
 }

 static void ClearCursors() { peerCursors.Clear(); otherCursors = new List<CursorInfo>(); }
}

internal static class CoopCursorsUi {
 static Texture2D Arrow => BaseContent.WhiteTex;

 // Things other players have selected, looked up by id on the map in view (refreshed a few times a second).
 static readonly Dictionary<int, Thing> things = new Dictionary<int, Thing>();
 static int thingsMap = -1;
 static float thingsAt = -10f;

 static Thing? FindThing(Map map, int id) {
  float now = Time.realtimeSinceStartup;
  if (thingsMap != map.uniqueID || now - thingsAt > 0.25f) {
   things.Clear(); thingsMap = map.uniqueID; thingsAt = now;
   var wanted = new HashSet<int>();
   foreach (var c in Session.OtherCursors) foreach (var t in c.Things) wanted.Add(t);
   if (wanted.Count > 0) foreach (var t in map.listerThings.AllThings) if (wanted.Contains(t.thingIDNumber)) things[t.thingIDNumber] = t;
  }
  return things.TryGetValue(id, out var thing) && thing.Spawned && thing.Map == map ? thing : null;
 }

 /// <summary>On the map: other players' cursors and a frame around what each of them has selected.</summary>
 internal static void DrawMap() {
  var cursors = Session.OtherCursors;
  if (cursors.Count == 0) return;
  var map = Find.CurrentMap;
  if (map == null || WorldRendererUtility.WorldSelected) return;
  Text.Font = GameFont.Tiny;
  foreach (var c in RimCoopSettings.Current.showCursors ? cursors : Array.Empty<CursorInfo>()) {
   var color = Session.CursorColor(c.Color);
   foreach (var id in c.Things) {
    var thing = FindThing(map, id);
    if (thing != null) Frame(thing, color);
   }
   if (c.World || c.Map != map.uniqueID) continue;
   Vector2 screen = new Vector3(c.X, 0f, c.Z).MapToUIPosition();
   Dot(screen, color, c.Name);
  }
  if (RimCoopSettings.Current.showPlayerStrip) Strip(cursors, TopY);
 }

 /// <summary>On the world map: other players' cursors (the tile they point at) and their selected world objects.</summary>
 internal static void DrawWorld() {
  var cursors = Session.OtherCursors;
  if (cursors.Count == 0 || !WorldRendererUtility.WorldSelected || Find.World == null) return;
  Text.Font = GameFont.Tiny;
  foreach (var c in RimCoopSettings.Current.showCursors ? cursors : Array.Empty<CursorInfo>()) {
   var color = Session.CursorColor(c.Color);
   foreach (var id in c.WorldObjects) {
    var wo = Find.WorldObjects.AllWorldObjects.FirstOrDefault(o => o.ID == id);
    if (wo == null) continue;
    var pos = wo.DrawPos;
    if (WorldRendererUtility.HiddenBehindTerrainNow(pos)) continue;
    Vector2 at = GenWorldUI.WorldToUIPosition(pos);
    var rect = new Rect(at.x - 17f, at.y - 17f, 34f, 34f);
    GUI.color = color; Widgets.DrawBox(rect, 2); GUI.color = Color.white;
   }
   if (!c.World || c.Tile < 0) continue;
   Vector3 center;
   try { center = Find.WorldGrid.GetTileCenter(new PlanetTile(c.Tile, c.Layer)); } catch { continue; }
   if (WorldRendererUtility.HiddenBehindTerrainNow(center)) continue;
   Dot(GenWorldUI.WorldToUIPosition(center), color, c.Name);
  }
  if (RimCoopSettings.Current.showPlayerStrip) Strip(cursors, TopY);
 }

 static void Dot(Vector2 screen, Color color, string name) {
  GUI.color = color;
  GUI.DrawTexture(new Rect(screen.x - 3f, screen.y - 3f, 7f, 7f), Arrow);
  GUI.color = Color.white;
  GenMapUI.DrawThingLabel(screen + new Vector2(0f, 14f), name, color);
 }

 /// <summary>A frame in the player's colour around a selected thing (its cells; a pawn's own cell where it is drawn).</summary>
 static void Frame(Thing thing, Color color) {
  Vector3 min, max;
  if (thing is Pawn) { var p = thing.DrawPos; min = new Vector3(p.x - 0.5f, 0f, p.z - 0.5f); max = new Vector3(p.x + 0.5f, 0f, p.z + 0.5f); }
  else { var r = thing.OccupiedRect(); min = new Vector3(r.minX, 0f, r.minZ); max = new Vector3(r.maxX + 1f, 0f, r.maxZ + 1f); }
  Vector2 a = min.MapToUIPosition(), b = max.MapToUIPosition();
  var rect = Rect.MinMaxRect(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y), Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y));
  if (rect.xMax < 0f || rect.yMax < 0f || rect.xMin > UI.screenWidth || rect.yMin > UI.screenHeight) return;
  GUI.color = new Color(color.r, color.g, color.b, 0.9f);
  Widgets.DrawBox(rect.ExpandedBy(2f), rect.width > 24f ? 2 : 1);
  GUI.color = Color.white;
 }

 // The strip sits at the top right: the top left is the game's resource list, and nothing of the game is at
 // the top right, so it covers neither the resources, nor the bottom bar, the chat or the inspector.
 const float TopY = 8f, EdgeGap = 12f;

 // Player strip (top right, from the right edge): click a name to look where that player looks; the host
 // can right-click a name to remove that player.
 static void Strip(IReadOnlyList<CursorInfo> cursors, float y) {
  Text.Font = GameFont.Small;
  float total = 0f;
  foreach (var c in cursors) total += Text.CalcSize(c.Name).x + 22f + 6f;
  float x = Math.Max(EdgeGap, UI.screenWidth - EdgeGap - total + 6f);
  foreach (var c in cursors) {
   float w = Text.CalcSize(c.Name).x + 22f;
   var rect = new Rect(x, y, w, 24f);
   Widgets.DrawBoxSolid(rect, new Color(0f, 0f, 0f, 0.45f));
   GUI.color = Session.CursorColor(c.Color);
   Widgets.Label(new Rect(rect.x + 6f, rect.y + 2f, rect.width, rect.height), "● " + c.Name);
   GUI.color = Color.white;
   if (Widgets.ButtonInvisible(rect)) Jump(c);
   TooltipHandler.TipRegion(rect, "RimCoop.JumpToPlayer".Translate(c.Name).ToString() + (Session.Hosting ? "\n" + "RimCoop.Kick.StripTip".Translate().ToString() : ""));
   if (Session.Hosting && Event.current.type == EventType.MouseDown && Event.current.button == 1 && Mouse.IsOver(rect)) {
    string who = c.Name;
    Find.WindowStack.Add(new FloatMenu(new List<FloatMenuOption> { new FloatMenuOption("RimCoop.Kick.Button".Translate() + ": " + who, () => Session.KickByName(who)) }));
    Event.current.Use();
   }
   x += w + 6f;
  }
  Text.Font = GameFont.Small;
 }

 static void Jump(CursorInfo c) {
  if (c.World) {
   if (c.Tile >= 0) CameraJumper.TryJump(new GlobalTargetInfo(new PlanetTile(c.Tile, c.Layer)));
   else CameraJumper.TryShowWorld();
   return;
  }
  var map = Find.Maps.FirstOrDefault(m => m.uniqueID == c.Map);
  if (map == null) { Messages.Message("RimCoop.PlayerNotOnMap".Translate(c.Name), MessageTypeDefOf.RejectInput, false); return; }
  var cell = new IntVec3((int)c.CamX, 0, (int)c.CamZ);
  if (!cell.InBounds(map)) cell = map.Center;
  CameraJumper.TryJump(new GlobalTargetInfo(cell, map));
 }
}

[HarmonyPatch(typeof(MapInterface), nameof(MapInterface.MapInterfaceOnGUI_AfterMainTabs))]
static class CoopCursorsOverlayPatch {
 static void Postfix() { if (Session.LockstepInputActive && Current.ProgramState == ProgramState.Playing) CoopCursorsUi.DrawMap(); }
}

[HarmonyPatch(typeof(WorldInterface), nameof(WorldInterface.WorldInterfaceOnGUI))]
static class CoopCursorsWorldOverlayPatch {
 static void Postfix() { if (Session.LockstepInputActive && Current.ProgramState == ProgramState.Playing) CoopCursorsUi.DrawWorld(); }
}
}
