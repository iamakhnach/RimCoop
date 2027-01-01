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
/// looking. Outside the shared simulation: a guest sends its cursor to the host up to twenty times a second, only while it changes, the
/// host sends everyone the cursors of the others. Nothing here touches the game.
/// </summary>
public static partial class Session {
 static readonly Dictionary<Peer, CursorInfo> peerCursors = new Dictionary<Peer, CursorInfo>();
 static List<CursorInfo> otherCursors = new List<CursorInfo>();
 static double nextCursorSend;
 const double CursorInterval = 0.05, CursorHeartbeat = 1.0; // 20 checks a second; a frame goes out only when something moved, else once a second
 static string lastOwnSignature = "";
 static double lastCursorSent;
 static bool cursorsDirty;
 // Where this player last pointed with the game in front, and on which map.
 static Vector3 pointedAt;
 static int pointedMap = -1;

 /// <summary>
 /// The mouse on the map, held still while the game is not in front or the mouse has left its window: the game
 /// goes on reading the position then, and the others would see the cursor and the ghost fly off.
 /// </summary>
 static Vector3 PointedAt(Map map) {
  var mouse = UI.MouseMapPosition();
  var at = UI.MousePositionOnUI;
  if (DevTools.CheatMouse != null || Application.isFocused && at.x >= 0f && at.y >= 0f && at.x <= UI.screenWidth && at.y <= UI.screenHeight) {
   pointedAt = mouse;
   pointedMap = map.uniqueID;
  } else if (pointedMap == map.uniqueID) return pointedAt;
  return mouse;
 }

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
    var mouse = PointedAt(map);
    var cam = Find.CameraDriver.MapPosition;
    c.Map = map.uniqueID; c.X = mouse.x; c.Z = mouse.z; c.CamX = cam.x; c.CamZ = cam.z;
   }
   c.PlacingGravship = Hosting && Find.DesignatorManager?.SelectedDesignator is Designator_MoveGravship;
   PlacementPreview.Capture(c);
   ModHooks.OwnAim?.Invoke(c);
   SharedMusic.Capture(c);
   foreach (var o in Find.Selector.SelectedObjectsListForReading) if (o is Thing t && t.Spawned && c.Things.Count < CursorWire.MaxSelected) c.Things.Add(t.thingIDNumber);
   foreach (var o in Find.WorldSelector.SelectedObjects) if (o != null && c.WorldObjects.Count < CursorWire.MaxSelected) c.WorldObjects.Add(o.ID);
  } catch (Exception e) { Log.WarningOnce("[RimCoop] Could not read this player's cursor: " + e, 0x43555253); return null; }
  return c;
 }

 /// <summary>Host: a guest's Cursor frame.</summary>
 internal static bool HostHandleCursor(Peer peer, Frame frame) {
  if (frame.Kind != Kind.Cursor) return false;
  var c = CursorWire.Own(frame.Payload);
  c.Name = NameOf(peer);
  peerCursors[peer] = c;
  cursorsDirty = true;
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
  nextCursorSend = now + CursorInterval;
  bool beat = now - lastCursorSent >= CursorHeartbeat;
  if (Hosting) {
   if (peerCursors.Count > 0 && peerCursors.Keys.Any(p => !guests.Contains(p) || !p.Connected))
    foreach (var stale in peerCursors.Keys.Where(p => !guests.Contains(p) || !p.Connected).ToList()) { peerCursors.Remove(stale); cursorsDirty = true; }
   var own = OwnCursor();
   string sig = Signature(own);
   if (sig != lastOwnSignature) { lastOwnSignature = sig; cursorsDirty = true; }
   if (!cursorsDirty && !beat) return;
   cursorsDirty = false; lastCursorSent = now;
   var connected = guests.Where(g => g.Connected).ToList();
   // Colours by place in the session: the host 0, guests 1, 2, …
   var all = new List<(Peer? peer, CursorInfo c)>();
   if (own != null) { own.Color = 0; all.Add((null, own)); }
   for (int i = 0; i < connected.Count; i++) if (peerCursors.TryGetValue(connected[i], out var pc)) { pc.Color = (byte)(i + 1); all.Add((connected[i], pc)); }
   otherCursors = all.Where(e => e.peer != null).Select(e => e.c).ToList();
   foreach (var g in connected) {
    if (g.OutgoingCount >= 32) continue; // a slow link gets the next state, not a queue of old ones
    var list = all.Where(e => e.peer != g).Select(e => e.c).Take(CursorWire.MaxCursors).ToList();
    try { g.Send(Kind.Cursors, CursorWire.Encode(list)); } catch (Exception e) { Log.Warning("[RimCoop] Cursor send failed: " + e.Message); }
   }
  } else if (client != null && client.Connected) {
   var own = OwnCursor();
   string sig = Signature(own);
   if (sig == lastOwnSignature && !beat) return;
   lastOwnSignature = sig; lastCursorSent = now;
   if (own != null && client.OutgoingCount < 32) { try { client.Send(Kind.Cursor, CursorWire.Own(own)); } catch { } }
  }
 }

 /// <summary>What a cursor frame would say: equal text means nothing worth sending changed (the mouse moves under a hundredth of a cell are not).</summary>
 static string Signature(CursorInfo? c) {
  if (c == null) return "-";
  var sb = new System.Text.StringBuilder();
  sb.Append(c.World ? 'w' : 'm').Append(c.Map).Append(':').Append(c.Tile).Append(':').Append(c.Layer).Append(':').Append(c.PlacingGravship ? 'g' : '-');
  sb.Append(':').Append((int)(c.X * 20f)).Append(',').Append((int)(c.Z * 20f)).Append(':').Append((int)(c.CamX * 4f)).Append(',').Append((int)(c.CamZ * 4f));
  sb.Append('~').Append(c.Song);
  sb.Append('|').Append(c.PlacingDef).Append('/').Append(c.PlacingStuff).Append('/').Append(c.PlacingRot);
  sb.Append(c.UsingTool ? 'u' : '-').Append(c.DragRect ? 'r' : '-');
  foreach (var (x, z) in c.DragCells) sb.Append(';').Append(x).Append(',').Append(z);
  foreach (var t in c.Things) sb.Append('#').Append(t);
  foreach (var t in c.WorldObjects) sb.Append('^').Append(t);
  return sb.ToString();
 }

 static void ClearCursors() { pointedMap = -1; peerCursors.Clear(); otherCursors = new List<CursorInfo>(); }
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

 // Cursors arrive up to 20 times a second; the drawn point eases toward the latest one so the motion looks continuous.
 static readonly Dictionary<string, Vector2> shownAt = new Dictionary<string, Vector2>();
 static int shownFrame = -1;
 static float shownDt;
 static Vector2 Smoothed(CursorInfo c, int map) {
  if (shownFrame != Time.frameCount) { shownFrame = Time.frameCount; shownDt = Mathf.Min(Time.unscaledDeltaTime, 0.1f); }
  var target = new Vector2(c.X, c.Z);
  string key = c.Name + "@" + map;
  // A far jump also glides along the straight line; only a cursor not drawn for a while (another map, the world map) appears in place.
  bool known = shownAt.TryGetValue(key, out var cur) && smoothFrames.TryGetValue(key, out int seen) && shownFrame - seen < 90;
  if (!known) cur = target;
  else if (smoothFrames[key] != shownFrame) cur = Vector2.Lerp(cur, target, 1f - Mathf.Exp(-shownDt * 16f));
  shownAt[key] = cur;
  smoothFrames[key] = shownFrame;
  return cur;
 }
 static readonly Dictionary<string, int> smoothFrames = new Dictionary<string, int>();

 /// <summary>On the map: other players' cursors and a frame around what each of them has selected.</summary>
 internal static void DrawMap() {
  var cursors = Session.OtherCursors;
  if (cursors.Count == 0) return;
  var map = Find.CurrentMap;
  if (map == null || WorldRendererUtility.WorldSelected) return;
  Text.Font = GameFont.Tiny;
  foreach (var c in RimCoopSettings.Current.showCursors ? cursors : Array.Empty<CursorInfo>()) {
   var color = Squads.PlayerColor(c.Name, c.Color);
   foreach (var id in c.Things) {
    var thing = FindThing(map, id);
    if (thing != null) Frame(thing, color);
   }
   if (c.World || c.Map != map.uniqueID) continue;
   var shown = Smoothed(c, map.uniqueID);
   Vector2 screen = new Vector3(shown.x, 0f, shown.y).MapToUIPosition();
   Dot(screen, color, c.Name, PlacementPreview.NamePosition(c));
  }
  // The minimap's list has the same names: the strip is only for when that list is not on the screen.
  if (RimCoopSettings.Current.showPlayerStrip && !MiniMap.ListsPlayers) Strip(cursors, TopY);
 }

 /// <summary>On the world map: other players' cursors (the tile they point at) and their selected world objects.</summary>
 internal static void DrawWorld() {
  var cursors = Session.OtherCursors;
  if (cursors.Count == 0 || !WorldRendererUtility.WorldSelected || Find.World == null) return;
  Text.Font = GameFont.Tiny;
  foreach (var c in RimCoopSettings.Current.showCursors ? cursors : Array.Empty<CursorInfo>()) {
   var color = Squads.PlayerColor(c.Name, c.Color);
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

 static void Dot(Vector2 screen, Color color, string name, Vector2? nameAt = null) {
  GUI.color = color;
  GUI.DrawTexture(new Rect(screen.x - 3f, screen.y - 3f, 7f, 7f), Arrow);
  GUI.color = Color.white;
  GenMapUI.DrawThingLabel(nameAt ?? screen + new Vector2(0f, 14f), name, color);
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
 // Text.CalcSize is not cached in 1.7 and Translate allocates: both ran for every player on every frame.
 static readonly Dictionary<string, float> nameWidths = new Dictionary<string, float>();
 static readonly Dictionary<string, string> stripTips = new Dictionary<string, string>();
 static bool tipsHosting;
 static float NameWidth(string name) {
  if (!nameWidths.TryGetValue(name, out float w)) { if (nameWidths.Count > 64) nameWidths.Clear(); nameWidths[name] = w = Text.CalcSize(name).x; }
  return w;
 }
 static string StripTip(string name) {
  if (tipsHosting != Session.Hosting) { stripTips.Clear(); tipsHosting = Session.Hosting; }
  if (!stripTips.TryGetValue(name, out var tip)) {
   if (stripTips.Count > 64) stripTips.Clear();
   stripTips[name] = tip = "RimCoop.JumpToPlayer".Translate(name).ToString() + (Session.Hosting ? "\n" + "RimCoop.Kick.StripTip".Translate().ToString() : "");
  }
  return tip;
 }

 static void Strip(IReadOnlyList<CursorInfo> cursors, float y) {
  Text.Font = GameFont.Small;
  float total = 0f;
  foreach (var c in cursors) total += NameWidth(c.Name) + 22f + 6f;
  float x = Math.Max(EdgeGap, UI.screenWidth - EdgeGap - total + 6f);
  foreach (var c in cursors) {
   float w = NameWidth(c.Name) + 22f;
   var rect = new Rect(x, y, w, 24f);
   Widgets.DrawBoxSolid(rect, new Color(0f, 0f, 0f, 0.45f));
   GUI.color = Squads.PlayerColor(c.Name, c.Color);
   Widgets.Label(new Rect(rect.x + 6f, rect.y + 2f, rect.width, rect.height), "● " + c.Name);
   GUI.color = Color.white;
   if (Widgets.ButtonInvisible(rect)) Jump(c);
   TooltipHandler.TipRegion(rect, StripTip(c.Name));
   if (Session.Hosting && Event.current.type == EventType.MouseDown && Event.current.button == 1 && Mouse.IsOver(rect)) {
    string who = c.Name;
    Find.WindowStack.Add(new FloatMenu(new List<FloatMenuOption> { new FloatMenuOption("RimCoop.Kick.Button".Translate() + ": " + who, () => Session.KickByName(who)) }));
    Event.current.Use();
   }
   x += w + 6f;
  }
  Text.Font = GameFont.Small;
 }

 internal static void Jump(CursorInfo c) {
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
