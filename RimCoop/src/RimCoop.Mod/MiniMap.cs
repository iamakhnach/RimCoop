using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace RimCoop {
/// <summary>
/// The co-op minimap: terrain, buildings, colonists, enemies, fires, pings and the other players' cursors.
/// Click or drag moves the camera, right click pings for everyone, the wheel and +/- zoom. Only reads the
/// game and only on this player's screen; a ping goes through the same command as Alt + click.
/// </summary>
[StaticConstructorOnStartup]
internal static partial class MiniMap {
 static readonly float[] Sizes = { 180f, 240f, 320f };
 const float Pad = 10f, Header = 38f, Tiles = 50f, Bar = 30f, Chip = 28f, Space = 8f;

 static bool dragging, moving, resizing, pingMode;
 static float resizeFrom;
 static Vector2 resizeAt;
 static Rect insetRect;          // the whole-map overview shown while the screen is wider than the minimap
 static Vector2 grab;
 static Vector2 center;          // what a zoomed view is centred on; held still while the mouse is on the picture
 static int follow = -1;         // the colour (place in the session) of the player whose view this camera follows
 static int enemyIndex;

 static RimCoopSettings Settings => RimCoopSettings.Current;
 internal static bool Wanted => Settings.showMiniMap && CoopChat.Active && Find.CurrentMap != null && !WorldRendererUtility.WorldSelected;

 /// <summary>Whether the minimap's own list of players is on the screen now.</summary>
 internal static bool ListsPlayers => Wanted && Settings.mmPlayers && !Settings.miniMapCollapsed && !Settings.miniMapBare && Session.Players.Count > 0;

 /// <summary>What the chat stands beside: the minimap on the screen, or else the spot it is set to.</summary>
 internal static Rect ChatAnchor => Wanted && panelRect.width > 0f ? panelRect
  : new Rect(Mathf.Max(0f, UI.screenWidth - 260f - Settings.miniMapRight), Settings.miniMapTop, 260f, 0f);

 // ---- the picture of the ground ----

 static Texture2D? picture;
 static MiniMapView shown;
 static Rect pictureRect, panelRect;
 static float zoomNow = 1f, scrolled, steppedAt;
 static Vector2 anchorCell, anchorAt;   // the cell the wheel zooms around, and where on the picture it stays
 static bool anchored;
 static float TargetZoom => MiniMapView.Zooms[Mathf.Clamp(Settings.miniMapZoom, 0, MiniMapView.Zooms.Length - 1)];
 static Color32[] pixels = Array.Empty<Color32>();
 static Map? pictured;
 static int styleDrawn = -1;
 static int row;
 static float nextPass;
 const float PassInterval = 1.5f;
 const int SlicesPerPass = 10;

 /// <summary>The session ended: the picture's video memory and the map are let go.</summary>
 internal static void Release() {
  if (picture != null) UnityEngine.Object.Destroy(picture);
  picture = null; pictured = null; pixels = Array.Empty<Color32>();
  MiniMapDetail.Reset();
 }

 /// <summary>Every frame: a few rows of the picture, so that a large map never costs one long frame.</summary>
 internal static void Update() {
  if (!Wanted || Settings.miniMapCollapsed) return;
  var map = Find.CurrentMap;
  var size = map.Size;
  if (styleDrawn != Settings.miniMapStyle) { styleDrawn = Settings.miniMapStyle; pictured = null; MiniMapDetail.Reset(); }
  if (picture == null || pictured != map) {
   if (picture != null) UnityEngine.Object.Destroy(picture);
   picture = new Texture2D(size.x, size.z, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
   pixels = new Color32[size.x * size.z];
   pictured = map; row = 0; shown = default; zoomNow = TargetZoom; anchored = false;
   center = new Vector2(Find.CameraDriver.MapPosition.x, Find.CameraDriver.MapPosition.z);
   follow = -1;
   Rows(map, size.z);
  } else if (row > 0 || Time.realtimeSinceStartup >= nextPass) Rows(map, size.z / SlicesPerPass + 1);
  Follow(map);
  Glide(map);
  if (shown.Width > 0f) MiniMapDetail.Update(map, shown, Detail(map));
 }

 /// <summary>Once a frame: the zoom and the centre of the view move smoothly to where they should be.</summary>
 static void Glide(Map map) {
  float step = 1f - Mathf.Exp(-Mathf.Min(Time.unscaledDeltaTime, 0.1f) * 12f);
  float target = TargetZoom;
  zoomNow = Mathf.Abs(zoomNow - target) < 0.01f ? target : zoomNow * Mathf.Pow(target / zoomNow, step);
  if (anchored) {
   float w = map.Size.x / zoomNow, h = map.Size.z / zoomNow;
   var held = MiniMapView.Zoomed(map.Size.x, map.Size.z, zoomNow, anchorCell.x + (0.5f - anchorAt.x) * w, anchorCell.y + (anchorAt.y - 0.5f) * h);
   center = new Vector2(held.X + held.Width / 2f, held.Z + held.Height / 2f);
   if (zoomNow == target) anchored = false;
  } else if (MouseIn(insetRect) || !dragging && !MouseIn(pictureRect)) {
   var camera = Find.CameraDriver.MapPosition;
   center = Vector2.Lerp(center, new Vector2(camera.x, camera.z), step);
  }
 }

 // How sharp the chunks need to be, by the screen pixels a cell gets once the zoom has settled.
 static int Detail(Map map) {
  float pixels = pictureRect.width * Prefs.UIScale * TargetZoom / map.Size.x;
  return pixels > 20f ? 2 : pixels > 9f ? 1 : 0;
 }

 static bool MouseIn(Rect r) => r.Contains(UI.MousePositionOnUIInverted);

 /// <summary>The wheel or the trackpad over the panel: one level a notch, however finely the device reports it.</summary>
 internal static void Wheel(Event ev) {
  var map = pictured;
  if (map == null || Settings.miniMapCollapsed || !pictureRect.Contains(UI.MousePositionOnUIInverted)) return;
  if (scrolled * ev.delta.y < 0f) scrolled = 0f;
  scrolled += ev.delta.y;
  if (Mathf.Abs(scrolled) < 2.5f || Time.realtimeSinceStartup - steppedAt < 0.18f) return;
  var at = UI.MousePositionOnUIInverted - pictureRect.position;
  anchorAt = new Vector2(at.x / pictureRect.width, at.y / pictureRect.height);
  var (x, z) = shown.ToMap(anchorAt.x, anchorAt.y);
  anchorCell = new Vector2(x, z);
  anchored = true;
  Zoom(scrolled > 0f ? -1 : 1);
  scrolled = 0f; steppedAt = Time.realtimeSinceStartup;
 }

 /// <summary>The wheel over the panel belongs to the minimap, not to the game's camera.</summary>
 internal static void KeepWheel() {
  var ev = Event.current;
  if (ev == null || ev.type != EventType.ScrollWheel || !Wanted) return;
  var mouse = UI.MousePositionOnUIInverted;
  if (!panelRect.Contains(mouse) || Find.WindowStack.GetWindowAt(mouse) != null) return;
  Wheel(ev);
  ev.Use();
 }

 static void Rows(Map map, int count) {
  var size = map.Size;
  for (int end = Math.Min(size.z, row + count); row < end; row++)
   for (int x = 0; x < size.x; x++) pixels[row * size.x + x] = CellColor(map, x, row);
  if (row < size.z) return;
  picture!.SetPixels32(pixels);
  picture.Apply(false);
  row = 0;
  nextPass = Time.realtimeSinceStartup + PassInterval;
 }

 static bool Raised(Map map, int x, int z) {
  var cell = new IntVec3(x, 0, z);
  if (!cell.InBounds(map)) return false;
  if (map.fogGrid.IsFogged(cell)) return true;
  var edifice = map.edificeGrid[cell];
  return edifice != null && edifice.def.passability == Traversability.Impassable;
 }

 /// <summary>The game's own colour of a terrain (the average of its texture); water, which a shader draws, gets blue.</summary>
 internal static Color Ground(TerrainDef def) => def.IsWater
  ? def.passability == Traversability.Impassable || def.defName.Contains("Deep") ? Rgb(48, 78, 108) : Rgb(86, 124, 140)
  : TilePreview.ColorFor(def);

 internal static Color Rgb(byte r, byte g, byte b) => new Color32(r, g, b, 255);

 static Color EdificeColor(Building edifice) {
  var color = edifice.def.building != null && edifice.def.building.isNaturalRock ? edifice.def.graphicData?.color ?? Color.gray : edifice.DrawColor;
  return color * 0.8f;
 }

 // Light from the north west: raised cells are bright on that side and cast a shadow to the south east.
 static Color32 CellColor(Map map, int x, int z) {
  var cell = new IntVec3(x, 0, z);
  // Unexplored cells are the insides of mountains: warm stone in soft patches, lit along the north west slopes.
  if (map.fogGrid.IsFogged(cell)) {
   var stone = Color.Lerp(Rgb(62, 56, 54), Rgb(96, 87, 78), Mathf.PerlinNoise(x * 0.085f, z * 0.085f));
   stone *= 0.92f + 0.16f * Mathf.PerlinNoise(x * 0.37f + 40f, z * 0.37f + 40f);
   stone *= !Raised(map, x - 2, z + 2) ? 1.4f : !Raised(map, x + 2, z - 2) ? 0.7f : 1f;
   stone.a = 1f;
   return Styled(stone);
  }
  var edifice = map.edificeGrid[cell];
  bool raised = edifice != null && edifice.def.passability == Traversability.Impassable;
  Color color;
  if (edifice != null) color = EdificeColor(edifice);
  else {
   color = Ground(map.terrainGrid.TerrainAt(cell));
   color = Color.Lerp(color, Rgb(232, 238, 242), Mathf.Clamp01(map.snowGrid.GetDepth(cell)) * 0.85f);
  }
  float light = raised ? (Raised(map, x - 1, z + 1) ? 1f : 1.3f) * (Raised(map, x + 1, z - 1) ? 1f : 0.75f) : Raised(map, x - 1, z + 1) ? 0.68f : 1f;
  color *= light;
  color.a = 1f;
  return Styled(color);
 }

 internal static bool StyleOn => Settings.miniMapStyle != 0;

 /// <summary>The map style: the same ground in another palette. 0 is the game's own colours.</summary>
 internal static Color32 Styled(Color c) {
  float l = c.r * 0.3f + c.g * 0.59f + c.b * 0.11f;
  Color o;
  switch (Settings.miniMapStyle) {
   case 1: o = c * 0.5f; break;
   case 2: o = new Color(l, l, l); break;
   case 3: o = Color.Lerp(Rgb(8, 22, 48), Rgb(150, 215, 255), Mathf.Clamp01(l * 1.15f)); break;
   case 4: o = Color.Lerp(Rgb(28, 18, 10), Rgb(240, 214, 168), Mathf.Clamp01(l * 1.1f)); break;
   case 5: o = new Color(Mathf.Clamp01(l + (c.r - l) * 1.7f), Mathf.Clamp01(l + (c.g - l) * 1.7f), Mathf.Clamp01(l + (c.b - l) * 1.7f)); break;
   default: o = c; break;
  }
  o.a = 1f;
  return o;
 }

 internal static void Refresh() { nextMarks = 0f; }
 internal static void SaveSettings() => Save();

 // ---- markers ----

 struct Mark { public Vector2 At; public Color Color; public float Size; public string Name; public int Rank; public bool Drafted, Animal; }
 // Rank decides what is drawn on top, and who pulses.
 const int Colonist = 1, Enemy = 2, Hurt = 3;
 static int colonistCount, enemyCount;
 static readonly List<Mark> marks = new List<Mark>();
 static float nextMarks;
 static Map? marked;

 static void Collect(Map map) {
  if (marked == map && Time.realtimeSinceStartup < nextMarks) return;
  marked = map; nextMarks = Time.realtimeSinceStartup + 0.2f;
  marks.Clear();
  colonistCount = enemyCount = 0;
  foreach (var fire in map.listerThings.ThingsOfDef(ThingDefOf.Fire))
   if (Settings.mmFires && !fire.Position.Fogged(map)) marks.Add(new Mark { At = Center(fire.Position), Color = new Color(1f, 0.55f, 0.1f), Size = 5f, Name = "" });
  foreach (var p in map.mapPawns.AllPawnsSpawned) {
   if (p.Position.Fogged(map)) continue;
   var mark = new Mark { At = Center(p.Position), Size = 7f, Name = p.LabelShortCap };
   if (Hostile(p)) { mark.Color = new Color(1f, 0.25f, 0.2f); mark.Size = 8f; mark.Rank = Enemy; enemyCount++; }
   else if (p.IsColonist) {
    mark.Color = p.Downed ? new Color(1f, 0.6f, 0.1f) : new Color(0.45f, 1f, 0.45f);
    mark.Rank = p.Downed ? Hurt : Colonist;
    mark.Drafted = p.Drafted;
    if (p.Downed) mark.Name += " — " + CoopUi.T("MiniMap.Downed");
    colonistCount++;
   }
   else if (p.RaceProps.Animal) {
    // A hostile one is above, among the enemies, and shows whatever the switch says.
    if (!Settings.miniMapAnimals) continue;
    bool tame = p.Faction == Faction.OfPlayer;
    mark.Color = tame ? new Color(0.9f, 0.76f, 0.4f) : new Color(0.76f, 0.62f, 0.95f);
    mark.Size = tame ? 6f : 5f;
    mark.Animal = true;
   }
   else if (p.Faction == Faction.OfPlayer) { mark.Color = new Color(0.85f, 0.75f, 0.45f); mark.Size = 5f; }
   else if (p.RaceProps.Humanlike) mark.Color = new Color(0.92f, 0.92f, 0.92f);
   else continue;
   if (!KindShown(mark)) continue;
   marks.Add(mark);
  }
  marks.Sort((a, b) => a.Rank.CompareTo(b.Rank));
 }

 static bool KindShown(Mark m) => m.Rank == Enemy ? Settings.mmEnemies : m.Rank == Colonist || m.Rank == Hurt ? Settings.mmColonists : m.Animal || Settings.mmOthers;

 static Vector2 Center(IntVec3 c) => new Vector2(c.x + 0.5f, c.z + 0.5f);
 static bool Hostile(Pawn p) => !p.Downed && !p.IsPsychologicallyInvisible() && p.HostileTo(Faction.OfPlayer);

 // Cursors arrive up to 20 times a second; the dot eases toward the latest one.
 static readonly Dictionary<string, Vector2> eased = new Dictionary<string, Vector2>();
 static Vector2 Eased(CursorInfo c) {
  var target = new Vector2(c.X, c.Z);
  string key = c.Name + "@" + c.Map;
  if (!eased.TryGetValue(key, out var at)) at = target;
  if (Event.current.type == EventType.Repaint) at = Vector2.Lerp(at, target, 1f - Mathf.Exp(-Mathf.Min(Time.unscaledDeltaTime, 0.1f) * 16f));
  if (eased.Count > 64) eased.Clear();
  return eased[key] = at;
 }

 static Texture2D? disc, ring;
 /// <summary>A smooth white circle with a dark rim, or a thin ring.</summary>
 static Texture2D Circle(bool hollow) {
  var cached = hollow ? ring : disc;
  if (cached != null) return cached;
  const int n = 32;
  var data = new Color32[n * n];
  for (int y = 0; y < n; y++)
   for (int x = 0; x < n; x++) {
    float d = Mathf.Sqrt((x - 15.5f) * (x - 15.5f) + (y - 15.5f) * (y - 15.5f));
    float alpha = Mathf.Clamp01(15.5f - d) * (hollow ? Mathf.Clamp01(d - 10.5f) : 1f);
    byte shade = hollow ? (byte)255 : (byte)Mathf.Lerp(255f, 20f, Mathf.Clamp01(d - 11f));
    data[y * n + x] = new Color32(shade, shade, shade, (byte)(alpha * 255f));
   }
  var tex = new Texture2D(n, n, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
  tex.SetPixels32(data);
  tex.Apply(false);
  if (hollow) ring = tex; else disc = tex;
  return tex;
 }

 static Texture2D? diamond;
 /// <summary>A diamond with a dark rim, white inside so the tint shows.</summary>
 static Texture2D Diamond() {
  if (diamond != null) return diamond;
  const int n = 32;
  var data = new Color32[n * n];
  for (int y = 0; y < n; y++)
   for (int x = 0; x < n; x++) {
    float d = Mathf.Abs(x - 15.5f) + Mathf.Abs(y - 15.5f);
    byte shade = (byte)Mathf.Lerp(255f, 20f, Mathf.Clamp01(d - 12f));
    data[y * n + x] = new Color32(shade, shade, shade, (byte)(Mathf.Clamp01(16f - d) * 255f));
   }
  diamond = new Texture2D(n, n, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
  diamond.SetPixels32(data);
  diamond.Apply(false);
  return diamond;
 }

 static Texture2D? pointer;
 /// <summary>A mouse pointer, white with a dark outline, its tip in the top left corner.</summary>
 static Texture2D Pointer() {
  if (pointer != null) return pointer;
  var shape = new[] { new Vector2(3f, 3f), new Vector2(3f, 40f), new Vector2(13f, 31f), new Vector2(20f, 45f), new Vector2(28f, 41f), new Vector2(21f, 28f), new Vector2(34f, 28f) };
  const int n = 48;
  var data = new Color32[n * n];
  for (int y = 0; y < n; y++)
   for (int x = 0; x < n; x++) {
    var p = new Vector2(x + 0.5f, y + 0.5f);
    bool inside = false;
    float edge = float.MaxValue;
    for (int a = 0, b = shape.Length - 1; a < shape.Length; b = a++) {
     if (shape[a].y > p.y != shape[b].y > p.y && p.x < (shape[b].x - shape[a].x) * (p.y - shape[a].y) / (shape[b].y - shape[a].y) + shape[a].x) inside = !inside;
     var side = shape[b] - shape[a];
     edge = Mathf.Min(edge, (p - shape[a] - side * Mathf.Clamp01(Vector2.Dot(p - shape[a], side) / side.sqrMagnitude)).magnitude);
    }
    byte shade = inside && edge > 3f ? (byte)255 : (byte)15;
    byte alpha = (byte)(255f * (inside ? 1f : Mathf.Clamp01(2.5f - edge)));
    data[(n - 1 - y) * n + x] = new Color32(shade, shade, shade, alpha);
   }
  pointer = new Texture2D(n, n, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
  pointer.SetPixels32(data);
  pointer.Apply(false);
  return pointer;
 }

 static void Draw(Vector2 at, float size, Color color, bool hollow = false) {
  GUI.color = color;
  GUI.DrawTexture(new Rect(at.x - size / 2f, at.y - size / 2f, size, size), Circle(hollow));
  GUI.color = Color.white;
 }

 /// <summary>A pawn's mark in the chosen shape: a dot, a square, a diamond or a ring.</summary>
 static void Dot(Vector2 at, float size, Color color) {
  switch (Settings.mmMarkerStyle) {
   case 1: {
    float side = size * 0.9f;
    Widgets.DrawBoxSolid(new Rect(at.x - side / 2f - 1f, at.y - side / 2f - 1f, side + 2f, side + 2f), new Color(0f, 0f, 0f, 0.75f));
    Widgets.DrawBoxSolid(new Rect(at.x - side / 2f, at.y - side / 2f, side, side), color);
    break;
   }
   case 2: {
    float side = size * 1.45f;
    GUI.color = color;
    GUI.DrawTexture(new Rect(at.x - side / 2f, at.y - side / 2f, side, side), Diamond());
    GUI.color = Color.white;
    break;
   }
   case 3: Draw(at, size + 2f, color, hollow: true); break;
   default: Draw(at, size, color); break;
  }
 }

 static Vector2 Place(Rect r, MiniMapView view, Vector2 cell) {
  var (u, v) = view.ToPicture(cell.x, cell.y);
  return new Vector2(r.x + u * r.width, r.y + v * r.height);
 }

 static Color ColorOf(string name) {
  foreach (var c in Session.OtherCursors) if (c.Name == name) return Squads.PlayerColor(c.Name, c.Color);
  return Color.yellow;
 }

 // ---- the panel ----

 internal static void OnGUI() {
  if (!Wanted || !Settings.miniMapCollapsed && pictured != Find.CurrentMap) return;
  var map = Find.CurrentMap;
  var settings = Settings;
  var font = Text.Font;
  var anchor = Text.Anchor;
  var players = Session.OtherCursors.ToList();
  var roster = Session.Players;
  bool showCard = settings.mmPlayers && roster.Count > 0, showTools = ToolsShown(settings), showStats = settings.mmStats;
  float head = HeaderHeight(settings);
  float above = (showStats ? Gap + StatsHeight : 0f) + (showTools ? Gap + ToolsHeight : 0f);
  // One column of players is the tallest the list can be: the limit does not depend on the width it limits.
  float below = above + (showCard ? Gap + PlayersHeight(0f, roster.Count) : 0f);
  // Everything but the picture: what is left of the screen's height limits how large it can be dragged.
  float around = head + below + BottomPad;
  float largest = Mathf.Max(SmallestSide, Mathf.Min(UI.screenWidth - 2f * Pad, (UI.screenHeight - around) * map.Size.x / map.Size.z));
  float side = Mathf.Clamp(settings.miniMapSide > 0f ? settings.miniMapSide : Sizes[Mathf.Clamp(settings.miniMapSize, 0, Sizes.Length - 1)], SmallestSide, largest);
  float height = side * map.Size.z / map.Size.x;
  float card = showCard ? PlayersHeight(side, roster.Count) : 0f;
  below = above + (showCard ? Gap + card : 0f);
  float full = settings.miniMapCollapsed ? head + 4f : head + height + below + BottomPad;
  float width = side + 2f * Pad;
  var panel = new Rect(Mathf.Clamp(UI.screenWidth - width - settings.miniMapRight, 0f, Math.Max(0f, UI.screenWidth - width)),
   Mathf.Clamp(settings.miniMapTop, 0f, Math.Max(0f, UI.screenHeight - full)), width, full);

  if (settings.miniMapBare && !settings.miniMapCollapsed) {
   Bare(map, panel, side, height, players);
   Text.Font = font;
   Text.Anchor = anchor;
   return;
  }
  Background(panel);
  HeaderRow(new Rect(panel.x + Pad, panel.y + 4f, side, head - 6f), panel, width);
  if (!settings.miniMapCollapsed && head > 20f && !Tactical) Widgets.DrawBoxSolid(new Rect(panel.x + Pad, panel.y + head - 5f, side, 1f), new Color(1f, 1f, 1f, 0.11f));
  if (!settings.miniMapCollapsed) {
   var r = new Rect(panel.x + Pad, panel.y + head, side, height);
   Picture(map, r, players);
   Frame(r);
   float y = r.yMax;
   if (showStats) { Stats(map, new Rect(r.x, y + Gap, side, StatsHeight)); y += Gap + StatsHeight; }
   if (showTools) { Tools(map, new Rect(r.x, y + Gap, side, ToolsHeight)); y += Gap + ToolsHeight; }
   if (showCard) Chips(Tactical ? new Rect(r.x, y + Gap, side, card) : CoopUi.Section(new Rect(r.x, y + Space, side, card), CoopUi.T("Players", roster.Count)), roster, players);
  }
  panelRect = panel;
  if (settings.miniMapCollapsed) pictureRect = insetRect = default;
  else Grip(panel, side, largest, (float)map.Size.z / map.Size.x);
  // Nothing under the panel gets its clicks or the wheel.
  var ev = Event.current;
  if ((ev.type == EventType.MouseDown || ev.type == EventType.ScrollWheel) && Mouse.IsOver(panel)) ev.Use();
  Text.Font = font;
  Text.Anchor = anchor;
 }

 /// <summary>Just the picture, where the panel's top right corner was, with a small way back to the full panel.</summary>
 static void Bare(Map map, Rect panel, float side, float height, List<CursorInfo> players) {
  var r = new Rect(panel.xMax - Pad - side, panel.y + Pad, side, height);
  var back = new Rect(r.xMax - 30f, r.yMax - 28f, 26f, 24f);
  var ev = Event.current;
  bool onBack = Mouse.IsOver(back);
  if (ev.type == EventType.MouseDown && ev.button == 0 && onBack) { Settings.miniMapBare = false; Save(); ev.Use(); return; }
  Picture(map, r, players);
  Frame(r);
  Widgets.DrawBoxSolid(back, new Color(0f, 0f, 0f, onBack ? 0.75f : 0.45f));
  Text.Font = GameFont.Tiny;
  Text.Anchor = TextAnchor.MiddleCenter;
  GUI.color = new Color(1f, 1f, 1f, onBack ? 1f : 0.7f);
  Widgets.Label(back, "UI");
  GUI.color = Color.white;
  TooltipHandler.TipRegion(back, CoopUi.T("MiniMap.ShowUiTip"));
  pictureRect = r;
  panelRect = r.ExpandedBy(3f);
  insetRect = default;
  if (ev.type == EventType.MouseDown && Mouse.IsOver(r.ExpandedBy(3f))) ev.Use();
 }

 static float HeaderHeight(RimCoopSettings s) => s.mmTitle || s.mmBtnSettings || s.mmBtnSize || s.mmBtnBare || s.mmBtnCollapse ? Tactical ? SlateHeader : Header : 18f;

 static bool ToolsShown(RimCoopSettings s) => s.mmTools && (s.mmToolZoom || s.mmToolEnemy || s.mmToolPing || s.mmToolAnimals);

 /// <summary>The panel's own background, as clear as the player chose.</summary>
 static void Background(Rect r) {
  if (Tactical) { SlateBackground(r); return; }
  float a = Mathf.Clamp(Settings.mmPanelAlpha, 0.2f, 1f);
  var fill = Widgets.WindowBGFillColor;
  Widgets.DrawBoxSolid(r, new Color(fill.r, fill.g, fill.b, fill.a * a));
  var edge = new Color(0.45f, 0.45f, 0.45f, 0.6f);
  GUI.color = new Color(edge.r, edge.g, edge.b, edge.a * a);
  Widgets.DrawBox(r);
  GUI.color = Color.white;
 }

 const float SmallestSide = 200f;

 /// <summary>The corner at the lower left: pulling it away from the panel makes the minimap larger.
 /// The panel's right edge and top stay where they are.</summary>
 static void Grip(Rect panel, float side, float largest, float aspect) {
  var grip = new Rect(panel.x + (Tactical ? 4f : 2f), panel.yMax - (Tactical ? 20f : 18f), 16f, 16f);
  bool hot = resizing || Mouse.IsOver(grip);
  var color = new Color(1f, 1f, 1f, hot ? 0.95f : 0.5f);
  for (int row = 0; row < 3; row++)
   for (int column = 0; column <= row; column++) Widgets.DrawBoxSolid(new Rect(grip.x + 2f + column * 5f, grip.y + 2f + row * 5f, 3f, 3f), color);
  TooltipHandler.TipRegion(grip, CoopUi.T("MiniMap.ResizeTip"));
  var ev = Event.current;
  if (ev.type == EventType.MouseDown && ev.button == 0 && Mouse.IsOver(grip)) { resizing = true; resizeFrom = side; resizeAt = UI.MousePositionOnUIInverted; ev.Use(); }
  if (!resizing) return;
  if (!Input.GetMouseButton(0)) { resizing = false; Save(); return; }
  var by = UI.MousePositionOnUIInverted - resizeAt;
  // Left or down, whichever was pulled further.
  float across = -by.x, down = by.y / aspect;
  Settings.miniMapSide = Mathf.Clamp(resizeFrom + (Mathf.Abs(across) > Mathf.Abs(down) ? across : down), SmallestSide, largest);
 }

 static void Save() { try { Settings.Write(); } catch (Exception e) { Log.WarningOnce("[RimCoop] Could not save the minimap settings: " + e.Message, 0x4D4D4150); } }

 static bool Button(Rect r, string label, string tip, bool bare = false) {
  TooltipHandler.TipRegion(r, tip);
  if (Tactical) return FlatButton(r, label, Look.Plain, bare);
  Text.Font = GameFont.Small;
  if (Text.CalcSize(label).x > r.width - 8f) Text.Font = GameFont.Tiny;
  bool pressed = Widgets.ButtonText(r, label);
  Text.Font = GameFont.Small;
  return pressed;
 }

 static void HeaderRow(Rect r, Rect panel, float width) {
  var settings = Settings;
  float right = r.xMax;
  Rect Slot() { var slot = new Rect(right - 28f, r.center.y - 13f, 28f, 26f); right -= 32f; return slot; }
  if (settings.mmBtnCollapse && Button(Slot(), settings.miniMapCollapsed ? "►" : "▼", CoopUi.T("MiniMap.CollapseTip"), bare: true)) { settings.miniMapCollapsed = !settings.miniMapCollapsed; follow = -1; dragging = false; Save(); }
  if (settings.mmBtnSize && Button(Slot(), new[] { "S", "M", "L" }[Mathf.Clamp(settings.miniMapSize, 0, 2)], CoopUi.T("MiniMap.SizeTip"), bare: true)) { settings.miniMapSize = (settings.miniMapSize + 1) % Sizes.Length; settings.miniMapSide = 0f; Save(); }
  if (settings.mmBtnBare && !settings.miniMapCollapsed && Button(Slot(), "UI", CoopUi.T("MiniMap.HideUiTip"), bare: true)) { settings.miniMapBare = true; follow = -1; dragging = moving = resizing = pingMode = false; Save(); }
  if (settings.mmBtnSettings && Button(Slot(), "...", CoopUi.T("MM.OpenTip"), bare: true)) Find.WindowStack.Add(new MiniMapSettingsWindow());
  var title = new Rect(r.x, r.y, Mathf.Max(8f, right - r.x), r.height);
  if (settings.mmTitle) {
   Text.Font = Tactical ? GameFont.Small : GameFont.Medium;
   Text.Anchor = TextAnchor.MiddleLeft;
   if (Tactical) GUI.color = Ink;
   Widgets.Label(title, CoopUi.T("MiniMap.Title"));
   GUI.color = Color.white;
   Text.Anchor = TextAnchor.UpperLeft;
   Text.Font = GameFont.Small;
  }
  TooltipHandler.TipRegion(title, CoopUi.T("MiniMap.Help"));
  if (Event.current.type == EventType.MouseDown && Event.current.button == 1 && Mouse.IsOver(title)) { Find.WindowStack.Add(new MiniMapSettingsWindow()); Event.current.Use(); }

  // The title bar moves the panel.
  var ev = Event.current;
  if (ev.type == EventType.MouseDown && ev.button == 0 && Mouse.IsOver(title)) { moving = true; grab = ev.mousePosition - new Vector2(panel.x, panel.y); ev.Use(); }
  if (!moving) return;
  if (!Input.GetMouseButton(0)) { moving = false; Save(); return; }
  var at = ev.mousePosition - grab;
  settings.miniMapRight = Mathf.Clamp(UI.screenWidth - width - at.x, 0f, Math.Max(0f, UI.screenWidth - width));
  settings.miniMapTop = Mathf.Clamp(at.y, 0f, Math.Max(0f, UI.screenHeight - panel.height));
 }

 static Texture2D? shade;

 // Darkening towards the edges of the picture, so the dots in the middle stand out and the map sits in the panel.
 static Texture2D Shade() {
  if (shade != null) return shade;
  const int n = 64;
  var data = new Color32[n * n];
  for (int y = 0; y < n; y++)
   for (int x = 0; x < n; x++) {
    float edge = Mathf.Min(Mathf.Min(x, n - 1 - x), Mathf.Min(y, n - 1 - y)) / (n * 0.12f);
    float dark = Mathf.Clamp01(1f - edge);
    data[y * n + x] = new Color32(0, 0, 0, (byte)(110f * dark * dark));
   }
  shade = new Texture2D(n, n, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
  shade.SetPixels32(data);
  shade.Apply(false);
  return shade;
 }

 /// <summary>Over the picture: a frame (pulsing red while enemies are in sight) and the north mark.</summary>
 static void Frame(Rect r) {
  int style = Settings.mmFrameStyle;
  if (style == 1) { GUI.color = new Color(1f, 1f, 1f, 0.35f); Widgets.DrawBox(r.ExpandedBy(1f)); GUI.color = Color.white; }
  else if (style == 0 && Tactical) Brackets(r);
  else if (style == 0) {
   GUI.color = new Color(0f, 0f, 0f, 0.7f);
   Widgets.DrawBox(r.ExpandedBy(3f), 2);
   GUI.color = enemyCount > 0 ? new Color(CoopUi.Bad.r, CoopUi.Bad.g, CoopUi.Bad.b, 0.45f + 0.55f * Mathf.PingPong(Time.realtimeSinceStartup * 1.6f, 1f))
    : new Color(CoopUi.Accent.r, CoopUi.Accent.g, CoopUi.Accent.b, 0.55f);
   Widgets.DrawBox(r.ExpandedBy(1f), enemyCount > 0 ? 2 : 1);
   GUI.color = Color.white;
  }
  if (!Settings.mmNorth) return;
  var north = new Rect(r.center.x - 10f, r.y + 3f, 20f, 20f);
  GUI.color = new Color(0f, 0f, 0f, 0.6f);
  GUI.DrawTexture(north, Circle(false));
  Text.Font = GameFont.Tiny;
  Text.Anchor = TextAnchor.MiddleCenter;
  GUI.color = Tactical ? Highlight : CoopUi.Accent;
  Widgets.Label(north, CoopUi.T("MiniMap.North"));
  GUI.color = Color.white;
  Text.Anchor = TextAnchor.UpperLeft;
 }

 /// <summary>What lies under the mouse: the ground or the building and the cell, along the lower edge.</summary>
 static void Readout(Map map, Rect r, float x, float z) {
  var cell = new IntVec3((int)x, 0, (int)z);
  if (!cell.InBounds(map) || cell.Fogged(map)) return;
  string text = (cell.GetEdifice(map)?.LabelCap ?? map.terrainGrid.TerrainAt(cell).LabelCap.ToString()) + "  " + cell.x + ", " + cell.z;
  Text.Font = GameFont.Tiny;
  float width = Mathf.Min(Text.CalcSize(text).x + 12f, r.width - 8f);
  var box = new Rect(r.x + 4f, r.yMax - 22f, width, 18f);
  Widgets.DrawBoxSolid(box, new Color(0.06f, 0.07f, 0.08f, 0.82f));
  Text.Anchor = TextAnchor.MiddleCenter;
  Widgets.Label(box, text.Truncate(width - 6f));
  Text.Anchor = TextAnchor.UpperLeft;
  Text.Font = GameFont.Small;
 }

 /// <summary>Three figures at a glance, as in the session window: colonists, enemies, zoom. Each is also a button:
 /// to the colonists, to the next enemy, to the next zoom.</summary>
 static void Stats(Map map, Rect r) {
  float w = (r.width - 12f) / 3f;
  bool Tile(int i, string label, string value, Color color, Color stripe, string tip) {
   var tile = new Rect(r.x + i * (w + 6f), r.y, w, r.height);
   if (Tactical) return Figure(tile, label, value, color, i == 0 ? Circle(false) : i == 1 ? Diamond() : null, tip);
   CoopUi.Panel(tile);
   if (Mouse.IsOver(tile)) Widgets.DrawBoxSolid(tile, new Color(1f, 1f, 1f, 0.06f));
   Widgets.DrawBoxSolid(new Rect(tile.x, tile.y, tile.width, 3f), stripe);
   Text.Anchor = TextAnchor.UpperCenter;
   Text.Font = GameFont.Medium; GUI.color = color;
   Widgets.Label(new Rect(tile.x, tile.y + 5f, tile.width, 30f), value);
   Text.Font = GameFont.Tiny; GUI.color = CoopUi.Subtle;
   Widgets.Label(new Rect(tile.x, tile.y + 31f, tile.width, 18f), label.Truncate(tile.width - 4f));
   GUI.color = Color.white; Text.Font = GameFont.Small; Text.Anchor = TextAnchor.UpperLeft;
   TooltipHandler.TipRegion(tile, tip);
   var ev = Event.current;
   if (ev.type != EventType.MouseDown || ev.button != 0 || !Mouse.IsOver(tile)) return false;
   ev.Use();
   return true;
  }
  var calm = new Color(1f, 1f, 1f, 0.16f);
  if (Tile(0, CoopUi.T("MiniMap.Colonists"), colonistCount.ToString(), CoopUi.Good, CoopUi.Good, CoopUi.T("MiniMap.HomeTip"))) Home(map);
  if (Tile(1, CoopUi.T("MiniMap.Enemies"), enemyCount.ToString(), enemyCount > 0 ? CoopUi.Bad : Color.white, enemyCount > 0 ? CoopUi.Bad : calm, CoopUi.T("MiniMap.EnemyTip"))) NextEnemy(map);
  int level = Mathf.Clamp(Settings.miniMapZoom, 0, MiniMapView.Zooms.Length - 1);
  if (Tile(2, CoopUi.T("MiniMap.Zoom"), "×" + MiniMapView.Zooms[level], Color.white, calm, CoopUi.T("MiniMap.ZoomCycleTip"))) {
   anchored = false;
   Zoom(level == MiniMapView.Zooms.Length - 1 ? -level : 1);
  }
  // The stripe of the zoom tile fills up with the level.
  if (!Tactical) Widgets.DrawBoxSolid(new Rect(r.x + 2f * (w + 6f), r.y, w * (level + 1) / MiniMapView.Zooms.Length, 3f), CoopUi.Accent);
 }

 static void Zoom(int step) {
  int level = Mathf.Clamp(Settings.miniMapZoom + step, 0, MiniMapView.Zooms.Length - 1);
  if (level == Settings.miniMapZoom) return;
  Settings.miniMapZoom = level;
  Save();
 }

 static void Picture(Map map, Rect r, List<CursorInfo> players) {
  var ev = Event.current;
  bool over = Mouse.IsOver(r);
  var view = MiniMapView.Zoomed(map.Size.x, map.Size.z, zoomNow, center.x, center.y);
  pictureRect = r;

  GUI.DrawTextureWithTexCoords(r, picture!, new Rect(view.X / map.Size.x, view.Z / map.Size.z, view.Width / map.Size.x, view.Height / map.Size.z));

  shown = view;
  MiniMapDetail.Draw(map, r, view, Detail(map));

  bool Inside(Vector2 p) => p.x >= r.x && p.x <= r.xMax && p.y >= r.y && p.y <= r.yMax;
  Vector2 Edge(Vector2 p) => new Vector2(Mathf.Clamp(p.x, r.x + 4f, r.xMax - 4f), Mathf.Clamp(p.y, r.y + 4f, r.yMax - 4f));

  Collect(map);
  var mouse = ev.mousePosition;
  var seen = Find.CameraDriver.CurrentViewRect;
  // Zoomed in further than the screen: the screen's frame cannot fit, so a small whole map shows where all of it is.
  bool wider = view.Width < map.Size.x && (seen.Width > view.Width * 0.95f || seen.Height > view.Height * 0.95f);
  float insetWidth = Mathf.Min(r.width * 0.36f, 190f);
  insetRect = wider && Settings.mmInset ? new Rect(r.xMax - insetWidth - 4f, r.yMax - insetWidth * map.Size.z / map.Size.x - 4f, insetWidth, insetWidth * map.Size.z / map.Size.x) : default;
  bool onInset = wider && insetRect.Contains(mouse);
  string hovered = "";
  float beat = (Time.realtimeSinceStartup * 1.1f) % 1f;
  foreach (var m in marks) {
   var at = Place(r, view, m.At);
   // Enemies and downed colonists outside a zoomed view stay on its edge, so the direction is clear.
   if (!Inside(at)) { if (m.Rank < Enemy) continue; at = Edge(at); }
   if (m.Rank >= Enemy) Draw(at, m.Size + 12f * beat, new Color(m.Color.r, m.Color.g, m.Color.b, 0.9f * (1f - beat)), hollow: true);
   if (m.Drafted) Draw(at, m.Size + 7f, Color.white, hollow: true);
   Dot(at, m.Size * Settings.mmMarkerScale, m.Color);
   if (over && m.Name.Length > 0 && (at - mouse).sqrMagnitude < 36f) hovered = m.Name;
  }

  // What this camera sees.
  var a = Place(r, view, new Vector2(seen.minX, seen.maxZ + 1));
  var b = Place(r, view, new Vector2(seen.maxX + 1, seen.minZ));
  var frame = Rect.MinMaxRect(Mathf.Max(a.x, r.x), Mathf.Max(a.y, r.y), Mathf.Min(b.x, r.xMax), Mathf.Min(b.y, r.yMax));
  if (Settings.mmCameraFrame && frame.width > 2f && frame.height > 2f) { GUI.color = new Color(1f, 1f, 1f, 0.85f); Widgets.DrawBox(frame); GUI.color = Color.white; }
  // A faint frame under the mouse: where a click would take the camera.
  if (Settings.mmHoverFrame && over && !onInset && !dragging && !pingMode) {
   float w = Mathf.Min((seen.Width) / view.Width * r.width, r.width), h = Mathf.Min((seen.Height) / view.Height * r.height, r.height);
   GUI.color = new Color(1f, 1f, 1f, 0.35f);
   Widgets.DrawBox(new Rect(Mathf.Clamp(mouse.x - w / 2f, r.x, r.xMax - w), Mathf.Clamp(mouse.y - h / 2f, r.y, r.yMax - h), w, h));
   GUI.color = Color.white;
  }

  // The other players: a ring where each one looks and a dot with the name where their mouse is.
  foreach (var c in players) {
   if (c.World || c.Map != map.uniqueID || !Settings.mmCursors) continue;
   var color = Squads.PlayerColor(c.Name, c.Color);
   var looks = Place(r, view, new Vector2(c.CamX, c.CamZ));
   if (Inside(looks)) Draw(looks, 16f, new Color(color.r, color.g, color.b, 0.75f), hollow: true);
   var at = Place(r, view, Eased(c));
   bool inside = Inside(at);
   at = Edge(at);
   // Pinned to the edge only while there is no overview to show where they really are.
   if (!inside) { if (!wider) Draw(at, 9f, color); continue; }
   GUI.color = color;
   GUI.DrawTexture(new Rect(at.x - 1f, at.y - 1f, 18f, 18f), Pointer());
   GUI.color = Color.white;
   Text.Font = GameFont.Tiny;
   var label = Text.CalcSize(c.Name);
   var text = new Rect(Mathf.Clamp(at.x + 8f, r.x, r.xMax - label.x), at.y + 15f > r.yMax - 16f ? at.y - 18f : at.y + 15f, label.x, 18f);
   GUI.color = Color.black;
   Widgets.Label(new Rect(text.x + 1f, text.y + 1f, text.width, text.height), c.Name);
   GUI.color = color;
   Widgets.Label(text, c.Name);
   GUI.color = Color.white;
  }

  foreach (var (cell, author, age) in CoopChat.PingsOn(map)) {
   if (!Settings.mmPings) break;
   var at = Edge(Place(r, view, Center(cell)));
   var color = ColorOf(author);
   float phase = (age * 1.5f) % 1f;
   Draw(at, 8f + 22f * phase, new Color(color.r, color.g, color.b, 1f - phase), hollow: true);
   Draw(at, 7f, color);
  }

  if (Settings.mmShade) GUI.DrawTexture(r, Shade());
  if (wider && Settings.mmInset) Inset(map, view, seen, players);

  if (Settings.mmReadout && over && !onInset) { var (x, z) = view.ToMap((mouse.x - r.x) / r.width, (mouse.y - r.y) / r.height); Readout(map, r, x, z); }
  if (pingMode) { GUI.color = Color.yellow; Widgets.DrawBox(r, 2); GUI.color = Color.white; }
  if (hovered.Length > 0) TooltipHandler.TipRegion(r, new TipSignal(hovered, 0x4D4D5450));

  (float x, float z) Under() => onInset
   ? MiniMapView.Zoomed(map.Size.x, map.Size.z, 1f, 0f, 0f).ToMap((mouse.x - insetRect.x) / insetRect.width, (mouse.y - insetRect.y) / insetRect.height)
   : view.ToMap((mouse.x - r.x) / r.width, (mouse.y - r.y) / r.height);

  if (ev.type == EventType.ScrollWheel && over) { Wheel(ev); ev.Use(); }
  if (ev.type == EventType.MouseDown && over) {
   var (x, z) = Under();
   if (ev.button == 1 || ev.button == 0 && (pingMode || ev.alt)) { CoopChat.SendPing(map, new IntVec3((int)x, 0, (int)z)); pingMode = false; }
   else if (ev.button == 0) { dragging = true; follow = -1; Jump(x, z); }
   ev.Use();
  }
  if (!dragging) return;
  if (!Input.GetMouseButton(0)) { dragging = false; return; }
  if (ev.type == EventType.Repaint) { var (x, z) = Under(); Jump(x, z); }
 }

 /// <summary>The whole map in a corner: white is the screen, yellow is the part the minimap shows.</summary>
 static void Inset(Map map, MiniMapView view, CellRect seen, List<CursorInfo> players) {
  var r = insetRect;
  var whole = MiniMapView.Zoomed(map.Size.x, map.Size.z, 1f, 0f, 0f);
  Widgets.DrawBoxSolid(r.ExpandedBy(2f), new Color(0.08f, 0.09f, 0.1f, 1f));
  GUI.DrawTexture(r, picture!);
  void Box(float minX, float minZ, float maxX, float maxZ, Color color) {
   var a = Place(r, whole, new Vector2(minX, maxZ));
   var b = Place(r, whole, new Vector2(maxX, minZ));
   var box = Rect.MinMaxRect(Mathf.Max(a.x, r.x), Mathf.Max(a.y, r.y), Mathf.Min(b.x, r.xMax), Mathf.Min(b.y, r.yMax));
   if (box.width < 2f || box.height < 2f) return;
   GUI.color = color;
   Widgets.DrawBox(box);
   GUI.color = Color.white;
  }
  // Animals would only speckle so small a map.
  foreach (var m in marks) if (!m.Animal) Draw(Place(r, whole, m.At), 4f, m.Color);
  foreach (var c in players)
   if (!c.World && c.Map == map.uniqueID) Draw(Place(r, whole, Eased(c)), 6f, Squads.PlayerColor(c.Name, c.Color));
  Box(view.X, view.Z, view.X + view.Width, view.Z + view.Height, new Color(1f, 0.85f, 0.3f, 0.95f));
  Box(seen.minX, seen.minZ, seen.maxX + 1, seen.maxZ + 1, new Color(1f, 1f, 1f, 0.9f));
 }

 static void Jump(float x, float z) => Find.CameraDriver.JumpToCurrentMapLoc(new Vector3(x, 0f, z));

 static void JumpTo(IntVec3 cell) {
  follow = -1;
  center = Center(cell);
  Find.CameraDriver.JumpToCurrentMapLoc(cell);
 }

 static void Tools(Map map, Rect r) {
  var o = Settings;
  int wides = (o.mmToolEnemy ? 1 : 0) + (o.mmToolPing ? 1 : 0) + (o.mmToolAnimals ? 1 : 0), items = (o.mmToolZoom ? 2 : 0) + wides;
  float small = 26f, wide = wides == 0 ? 0f : (r.width - (o.mmToolZoom ? 2f * small : 0f) - (items - 1) * 4f) / wides, x = r.x;
  Rect Next(float w) { var rect = new Rect(x, r.y, w, r.height); x += w + 4f; return rect; }
  if (o.mmToolZoom) {
   if (Button(Next(small), "-", CoopUi.T("MiniMap.ZoomOutTip"))) { anchored = false; Zoom(-1); }
   if (Button(Next(small), "+", CoopUi.T("MiniMap.ZoomInTip"))) { anchored = false; Zoom(1); }
  }
  // Red while there are enemies, the main-action gold while a ping is being placed.
  if (o.mmToolEnemy) {
   var enemy = Next(wide);
   if (enemyCount == 0) { if (Button(enemy, CoopUi.T("MiniMap.Enemy"), CoopUi.T("MiniMap.EnemyTip"))) NextEnemy(map); }
   else {
    TooltipHandler.TipRegion(enemy, CoopUi.T("MiniMap.EnemyTip"));
    if (Tactical ? FlatButton(enemy, CoopUi.T("MiniMap.Enemy"), Look.Alarm) : CoopUi.DangerButton(enemy, CoopUi.T("MiniMap.Enemy"))) NextEnemy(map);
   }
  }
  if (o.mmToolPing) {
   var ping = Next(wide);
   if (!pingMode) { if (Button(ping, CoopUi.T("MiniMap.Ping"), CoopUi.T("MiniMap.PingTip"))) pingMode = true; }
   else {
    TooltipHandler.TipRegion(ping, CoopUi.T("MiniMap.PingTip"));
    if (Tactical ? FlatButton(ping, CoopUi.T("MiniMap.Ping"), Look.On) : ModTheme.ClassicButton(ping, CoopUi.T("MiniMap.Ping"), true)) pingMode = false;
   }
  }
  // Gold while the animals are shown.
  if (o.mmToolAnimals) {
   var animals = Next(wide);
   bool on = Settings.miniMapAnimals, pressed;
   if (!on) pressed = Button(animals, CoopUi.T("MiniMap.Animals"), CoopUi.T("MiniMap.AnimalsTip"));
   else {
    TooltipHandler.TipRegion(animals, CoopUi.T("MiniMap.AnimalsTip"));
    pressed = Tactical ? FlatButton(animals, CoopUi.T("MiniMap.Animals"), Look.On) : ModTheme.ClassicButton(animals, CoopUi.T("MiniMap.Animals"), true);
   }
   if (pressed) { Settings.miniMapAnimals = !on; nextMarks = 0f; Save(); }
  }
 }

 // The colonist closest to the middle of all colonists: the camera never lands between two outposts.
 static void Home(Map map) {
  var colonists = map.mapPawns.FreeColonistsSpawned;
  if (colonists.Count == 0) { JumpTo(map.Center); return; }
  var middle = new Vector2((float)colonists.Average(p => p.Position.x), (float)colonists.Average(p => p.Position.z));
  JumpTo(colonists.OrderBy(p => (Center(p.Position) - middle).sqrMagnitude).First().Position);
 }

 static void NextEnemy(Map map) {
  var enemies = map.mapPawns.AllPawnsSpawned.Where(p => !p.Position.Fogged(map) && Hostile(p)).ToList();
  if (enemies.Count == 0) { Messages.Message(CoopUi.T("MiniMap.NoEnemies"), MessageTypeDefOf.RejectInput, false); return; }
  JumpTo(enemies[enemyIndex++ % enemies.Count].Position);
 }

 /// <summary>A line per player, drawn like the session window's: click looks where they look, right click follows them until clicked again.</summary>
 static void Chips(Rect r, IReadOnlyList<RosterEntry> roster, List<CursorInfo> players) {
  // A player's place in the session is also the colour of their cursor.
  for (int i = 0; i < roster.Count; i++) {
   var player = roster[i];
   var c = player.You ? null : players.FirstOrDefault(o => o.Color == i);
   var row = PlayerRow(r, i, roster.Count);
   bool followed = c != null && follow == c.Color;
   var color = Squads.PlayerColor(player.Name, i);
   var map = c == null ? null : Find.Maps.FirstOrDefault(m => m.uniqueID == c.Map);
   var (state, tint) = c == null ? player.State == RosterState.Playing ? (CoopUi.T("StatePlaying"), CoopUi.Good) : (CoopUi.T(player.State == RosterState.Loading ? "StateLoading" : "StateConnecting"), CoopUi.Warn)
    : c.World ? (CoopUi.T("MiniMap.OnWorld"), CoopUi.Subtle) : map != Find.CurrentMap ? (CoopUi.T("MiniMap.OtherMap"), CoopUi.Subtle)
    : followed ? (CoopUi.T("MiniMap.Following"), CoopUi.Accent) : (CoopUi.T("StatePlaying"), CoopUi.Good);
   if (Tactical) SlatePlayer(row, player, color, state, tint, followed, c != null && (c.World || map != Find.CurrentMap), c == null ? null : CoopUi.T("MiniMap.PlayerTip", player.Name));
   else {
    PlayerLine(row, player, color, state, tint, followed, c != null && Mouse.IsOver(row));
    if (c != null) TooltipHandler.TipRegion(row, CoopUi.T("MiniMap.PlayerTip", player.Name));
   }
   if (c == null) continue;
   var ev = Event.current;
   if (ev.type == EventType.MouseDown && Mouse.IsOver(row)) {
    if (ev.button == 1) follow = followed ? -1 : c.Color;
    else if (ev.button == 0) { follow = -1; CoopCursorsUi.Jump(c); }
    ev.Use();
   }
  }
 }

 /// <summary>A player's line of the classic theme: a stripe and a square in their colour, the name and what they are doing.</summary>
 static void PlayerLine(Rect row, RosterEntry player, Color color, string state, Color tint, bool followed, bool over) {
  Widgets.DrawBoxSolid(row, new Color(0f, 0f, 0f, 0.24f));
  if (followed || over) Widgets.DrawBoxSolid(row, new Color(1f, 1f, 1f, followed ? 0.1f : 0.06f));
  Widgets.DrawBoxSolid(new Rect(row.x, row.y, 3f, row.height), color);
  Widgets.DrawBoxSolid(new Rect(row.x + 8f, row.center.y - 5f, 10f, 10f), color);
  Text.Font = GameFont.Tiny;
  float right = Text.CalcSize(state).x + 6f;
  Text.Anchor = TextAnchor.MiddleRight;
  GUI.color = tint;
  Widgets.Label(new Rect(row.x, row.y, row.width - 6f, row.height), state);
  GUI.color = Color.white;
  Text.Font = GameFont.Small;
  Text.Anchor = TextAnchor.MiddleLeft;
  string name = player.Name + (player.You ? " " + CoopUi.T("You") : "");
  Widgets.Label(new Rect(row.x + 24f, row.y, row.width - right - 28f, row.height), name.Truncate(row.width - right - 28f));
  Text.Anchor = TextAnchor.UpperLeft;
 }

 // Following ends when the player leaves this map, or this player moves the camera with the keys.
 static void Follow(Map map) {
  if (follow < 0) return;
  var c = Session.OtherCursors.FirstOrDefault(o => o.Color == follow);
  bool own = KeyBindingDefOf.MapDolly_Left.IsDown || KeyBindingDefOf.MapDolly_Right.IsDown || KeyBindingDefOf.MapDolly_Up.IsDown || KeyBindingDefOf.MapDolly_Down.IsDown;
  if (own || c == null || c.World || c.Map != map.uniqueID) { follow = -1; return; }
  var now = Find.CameraDriver.MapPosition;
  var to = Vector2.Lerp(new Vector2(now.x, now.z), new Vector2(c.CamX, c.CamZ), 1f - Mathf.Exp(-Mathf.Min(Time.unscaledDeltaTime, 0.1f) * 6f));
  Jump(to.x, to.y);
 }
}

[HarmonyPatch(typeof(CameraDriver), nameof(CameraDriver.CameraDriverOnGUI))]
static class MiniMapWheelPatch {
 static void Prefix() => MiniMap.KeepWheel();
}

[HarmonyPatch(typeof(MapInterface), nameof(MapInterface.MapInterfaceUpdate))]
static class MiniMapUpdatePatch {
 static void Postfix() => MiniMap.Update();
}

[HarmonyPatch(typeof(MapInterface), nameof(MapInterface.MapInterfaceOnGUI_AfterMainTabs))]
static class MiniMapOverlayPatch {
 static void Postfix() => MiniMap.OnGUI();
}
}
