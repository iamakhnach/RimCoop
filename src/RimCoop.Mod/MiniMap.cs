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
internal static class MiniMap {
 static readonly float[] Sizes = { 180f, 240f, 320f };
 const float Pad = 8f, Header = 28f, Status = 18f, Bar = 28f, Chip = 24f;

 static bool dragging, moving, pingMode;
 static Vector2 grab;
 static Vector2 center;          // what a zoomed view is centred on; held still while the mouse is on the picture
 static string follow = "";      // the player whose view this camera follows
 static int enemyIndex;

 static RimCoopSettings Settings => RimCoopSettings.Current;
 internal static bool Wanted => Settings.showMiniMap && CoopChat.Active && Find.CurrentMap != null && !WorldRendererUtility.WorldSelected;

 // ---- the picture of the ground ----

 static Texture2D? picture;
 static Color32[] pixels = Array.Empty<Color32>();
 static Map? pictured;
 static int row;
 static float nextPass;
 const float PassInterval = 1.5f;
 const int SlicesPerPass = 10;

 /// <summary>Every frame: a few rows of the picture, so that a large map never costs one long frame.</summary>
 internal static void Update() {
  if (!Wanted || Settings.miniMapCollapsed) return;
  var map = Find.CurrentMap;
  var size = map.Size;
  if (picture == null || pictured != map) {
   if (picture != null) UnityEngine.Object.Destroy(picture);
   picture = new Texture2D(size.x, size.z, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
   pixels = new Color32[size.x * size.z];
   pictured = map; row = 0;
   center = new Vector2(Find.CameraDriver.MapPosition.x, Find.CameraDriver.MapPosition.z);
   follow = "";
   Rows(map, size.z);
  } else if (row > 0 || Time.realtimeSinceStartup >= nextPass) Rows(map, size.z / SlicesPerPass + 1);
  Follow(map);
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
  if (!cell.InBounds(map) || map.fogGrid.IsFogged(cell)) return false;
  var edifice = map.edificeGrid[cell];
  return edifice != null && edifice.def.passability == Traversability.Impassable;
 }

 // A map's own palette: the game's ground textures average to nearly the same brown, so the kinds of ground
 // get clearly different colours. Built floors keep their own.
 static readonly Dictionary<TerrainDef, Color> ground = new Dictionary<TerrainDef, Color>();
 static Color Ground(TerrainDef def) {
  if (ground.TryGetValue(def, out var color)) return color;
  string name = def.defName;
  if (def.IsWater) color = def.passability == Traversability.Impassable || name.Contains("Deep") ? Rgb(46, 98, 158) : Rgb(74, 140, 188);
  else if (name.Contains("Lava")) color = Rgb(214, 92, 34);
  else if (name.Contains("Ice") || name.Contains("Snow")) color = Rgb(196, 214, 224);
  else if (name.Contains("Marsh") || name.Contains("Mud")) color = Rgb(94, 104, 74);
  else if (name.Contains("Sand")) color = Rgb(196, 170, 112);
  else if (name.EndsWith("_Rough") || name.EndsWith("_RoughHewn")) color = Rgb(128, 126, 122);
  else if (def.BuildableByPlayer) color = Color.Lerp(TilePreview.ColorFor(def), Rgb(190, 160, 120), 0.4f);
  else if (def.fertility >= 1.2f) color = Rgb(82, 112, 54);
  else if (def.fertility >= 0.95f) color = Rgb(116, 128, 70);
  else if (def.fertility >= 0.5f) color = Rgb(150, 132, 90);
  else color = TilePreview.ColorFor(def);
  return ground[def] = color;
 }

 static Color Rgb(byte r, byte g, byte b) => new Color32(r, g, b, 255);

 // Light from the north west: raised cells are bright on that side and cast a shadow to the south east.
 static Color32 CellColor(Map map, int x, int z) {
  var cell = new IntVec3(x, 0, z);
  // Unexplored cells are the insides of mountains: slate with a faint grain, not a black hole.
  if (map.fogGrid.IsFogged(cell)) return (x * 7 + z * 13) % 11 < 3 ? new Color32(58, 60, 70, 255) : new Color32(52, 54, 63, 255);
  var edifice = map.edificeGrid[cell];
  bool rock = edifice != null && edifice.def.building != null && edifice.def.building.isNaturalRock;
  bool raised = edifice != null && edifice.def.passability == Traversability.Impassable;
  Color color;
  if (rock) color = Color.Lerp(edifice!.def.graphicData?.color ?? Color.gray, Rgb(104, 104, 114), 0.6f);
  else if (raised) color = Color.Lerp(edifice!.DrawColor, Rgb(236, 226, 200), 0.7f);
  else if (edifice != null) color = Color.Lerp(edifice.DrawColor, Rgb(214, 150, 80), 0.65f);
  else {
   color = Ground(map.terrainGrid.TerrainAt(cell));
   var plant = cell.GetPlant(map);
   if (plant != null) color = plant.def.plant.IsTree ? Color.Lerp(color, Rgb(34, 78, 36), 0.75f) : Color.Lerp(color, Rgb(104, 142, 62), 0.3f);
   color = Color.Lerp(color, Rgb(232, 238, 242), Mathf.Clamp01(map.snowGrid.GetDepth(cell)) * 0.85f);
  }
  float light = raised ? (Raised(map, x - 1, z + 1) ? 1f : 1.3f) * (Raised(map, x + 1, z - 1) ? 1f : 0.75f) : Raised(map, x - 1, z + 1) ? 0.68f : 1f;
  color *= light;
  color.a = 1f;
  return color;
 }

 // ---- markers ----

 struct Mark { public Vector2 At; public Color Color; public float Size; public string Name; }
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
   if (!fire.Position.Fogged(map)) marks.Add(new Mark { At = Center(fire.Position), Color = new Color(1f, 0.55f, 0.1f), Size = 5f, Name = "" });
  foreach (var p in map.mapPawns.AllPawnsSpawned) {
   if (p.Position.Fogged(map)) continue;
   var mark = new Mark { At = Center(p.Position), Size = 7f, Name = p.LabelShortCap };
   if (Hostile(p)) { mark.Color = new Color(1f, 0.25f, 0.2f); mark.Size = 8f; enemyCount++; }
   else if (p.IsColonist) { mark.Color = new Color(0.45f, 1f, 0.45f); colonistCount++; }
   else if (p.Faction == Faction.OfPlayer) { mark.Color = new Color(0.85f, 0.75f, 0.45f); mark.Size = 5f; }
   else if (p.RaceProps.Humanlike) mark.Color = new Color(0.92f, 0.92f, 0.92f);
   else continue;
   marks.Add(mark);
  }
 }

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

 static Vector2 Place(Rect r, MiniMapView view, Vector2 cell) {
  var (u, v) = view.ToPicture(cell.x, cell.y);
  return new Vector2(r.x + u * r.width, r.y + v * r.height);
 }

 static Color ColorOf(string name) {
  foreach (var c in Session.OtherCursors) if (c.Name == name) return Session.CursorColor(c.Color);
  return Color.yellow;
 }

 // ---- shapes ----

 static readonly Dictionary<string, Texture2D> shapes = new Dictionary<string, Texture2D>();

 /// <summary>A white 32×32 picture from its coverage at each point (y down), four samples a pixel.</summary>
 static Texture2D Shape(string key, Func<float, float, float> alpha) {
  if (shapes.TryGetValue(key, out var tex)) return tex;
  const int n = 32;
  var data = new Color32[n * n];
  for (int y = 0; y < n; y++)
   for (int x = 0; x < n; x++) {
    float sum = 0f;
    for (int i = 0; i < 4; i++) sum += alpha(x + 0.25f + 0.5f * (i % 2), y + 0.25f + 0.5f * (i / 2));
    data[(n - 1 - y) * n + x] = new Color32(255, 255, 255, (byte)(Mathf.Clamp01(sum / 4f) * 255f));
   }
  tex = new Texture2D(n, n, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
  tex.SetPixels32(data);
  tex.Apply(false);
  return shapes[key] = tex;
 }

 // Distance to the rounded square that fills the picture, negative inside; the corner is a quarter of it.
 static float Corner(float x, float y, float inset) {
  float dx = Mathf.Abs(x - 16f) - (8f), dy = Mathf.Abs(y - 16f) - (8f);
  return new Vector2(Mathf.Max(dx, 0f), Mathf.Max(dy, 0f)).magnitude + Mathf.Min(Mathf.Max(dx, dy), 0f) - (8f - inset);
 }

 static void Box(Rect r, Color color) { GUI.color = color; Widgets.DrawAtlas(r, Shape("fill", (x, y) => Corner(x, y, 0f) <= 0f ? 1f : 0f)); GUI.color = Color.white; }
 static void Outline(Rect r, Color color) { GUI.color = color; Widgets.DrawAtlas(r, Shape("line", (x, y) => { float d = Corner(x, y, 0f); return d <= 0f && d > -1.2f ? 1f : 0f; })); GUI.color = Color.white; }
 static void Shadow(Rect r) { GUI.color = new Color(0f, 0f, 0f, 0.5f); Widgets.DrawAtlas(r.ExpandedBy(6f), Shape("shadow", (x, y) => { float k = Mathf.Clamp01(-Corner(x, y, 0f) / 7f); return k * k; })); GUI.color = Color.white; }

 static bool In(float x, float y, float x0, float y0, float x1, float y1) => x >= x0 && x <= x1 && y >= y0 && y <= y1;

 static Texture2D Icon(string name) => Shape(name, (x, y) => {
  float d = Mathf.Sqrt((x - 16f) * (x - 16f) + (y - 16f) * (y - 16f));
  bool on = name switch {
   "minus" => In(x, y, 6f, 14f, 26f, 18f),
   "plus" => In(x, y, 6f, 14f, 26f, 18f) || In(x, y, 14f, 6f, 18f, 26f),
   "home" => y >= 4f && y <= 16f && Mathf.Abs(x - 16f) <= (y - 4f) * 1.15f || In(x, y, 7f, 15f, 25f, 28f) && !In(x, y, 13f, 19f, 19f, 28f),
   "enemy" => d >= 7f && d <= 10.5f || d <= 2.5f || (In(x, y, 14.5f, 1f, 17.5f, 9f) || In(x, y, 14.5f, 23f, 17.5f, 31f) || In(x, y, 1f, 14.5f, 9f, 17.5f) || In(x, y, 23f, 14.5f, 31f, 17.5f)),
   "ping" => d <= 4.5f || d >= 8f && d <= 10.5f || d >= 13f && d <= 15.5f,
   "eye" => (x - 16f) * (x - 16f) / 225f + (y - 16f) * (y - 16f) / 81f <= 1f && (x - 16f) * (x - 16f) / 132f + (y - 16f) * (y - 16f) / 36f >= 1f || d <= 4f,
   _ => false,
  };
  return on ? 1f : 0f;
 });

 static void Picto(string name, float x, float y, float size, Color color) {
  GUI.color = color;
  GUI.DrawTexture(new Rect(x, y, size, size), Icon(name));
  GUI.color = Color.white;
 }

 // ---- the panel ----

 internal static void OnGUI() {
  if (!Wanted || !Settings.miniMapCollapsed && pictured != Find.CurrentMap) return;
  var map = Find.CurrentMap;
  var settings = Settings;
  var font = Text.Font;
  var anchor = Text.Anchor;
  float side = Sizes[Mathf.Clamp(settings.miniMapSize, 0, Sizes.Length - 1)];
  float height = side * map.Size.z / map.Size.x;
  var players = Session.OtherCursors.ToList();
  float full = settings.miniMapCollapsed ? Header + 4f : Header + height + 6f + Status + 4f + Bar + (players.Count > 0 ? 4f + players.Count * Chip : 0f) + Pad;
  float width = side + 2f * Pad;
  var panel = new Rect(Mathf.Clamp(UI.screenWidth - width - settings.miniMapRight, 0f, Math.Max(0f, UI.screenWidth - width)),
   Mathf.Clamp(settings.miniMapTop, 0f, Math.Max(0f, UI.screenHeight - full)), width, full);

  Shadow(panel);
  Box(panel, new Color(0.085f, 0.095f, 0.11f, 0.96f));
  Box(new Rect(panel.x, panel.y, panel.width, Header + 2f), new Color(1f, 1f, 1f, 0.045f));
  Outline(panel, new Color(CoopUi.Accent.r, CoopUi.Accent.g, CoopUi.Accent.b, 0.45f));

  HeaderRow(new Rect(panel.x + Pad, panel.y + 2f, side, Header - 2f), panel, width);
  if (!settings.miniMapCollapsed) {
   Widgets.DrawBoxSolid(new Rect(panel.x + Pad, panel.y + Header, side, 1f), new Color(CoopUi.Accent.r, CoopUi.Accent.g, CoopUi.Accent.b, 0.35f));
   var r = new Rect(panel.x + Pad, panel.y + Header + 4f, side, height);
   Widgets.DrawBoxSolid(r.ExpandedBy(2f), new Color(0f, 0f, 0f, 0.75f));
   Picture(map, r, players);
   Frame(r);
   StatusRow(new Rect(r.x, r.yMax + 5f, side, Status));
   var bar = new Rect(r.x, r.yMax + 6f + Status + 3f, side, Bar);
   Tools(map, bar);
   Chips(new Rect(r.x, bar.yMax + 5f, side, Chip), players);
  }
  // Nothing under the panel gets its clicks or the wheel.
  var ev = Event.current;
  if ((ev.type == EventType.MouseDown || ev.type == EventType.ScrollWheel) && Mouse.IsOver(panel)) ev.Use();
  Text.Font = font;
  Text.Anchor = anchor;
 }

 static void Save() { try { Settings.Write(); } catch (Exception e) { Log.WarningOnce("[RimCoop] Could not save the minimap settings: " + e.Message, 0x4D4D4150); } }

 static bool Button(Rect r, string tip, bool on, Color edge) {
  TooltipHandler.TipRegion(r, tip);
  bool over = Mouse.IsOver(r);
  Box(r, on ? new Color(CoopUi.Accent.r, CoopUi.Accent.g, CoopUi.Accent.b, 0.32f) : new Color(1f, 1f, 1f, over ? 0.15f : 0.07f));
  Outline(r, over || on ? new Color(CoopUi.Accent.r, CoopUi.Accent.g, CoopUi.Accent.b, 0.85f) : edge);
  if (!Widgets.ButtonInvisible(r)) return false;
  SoundDefOf.Click.PlayOneShotOnCamera();
  return true;
 }

 static readonly Color Edge0 = new Color(1f, 1f, 1f, 0.09f);

 /// <summary>An icon, and its word too when the button is wide enough for both.</summary>
 static bool Tool(Rect r, string icon, string label, string tip, bool on = false, Color? tint = null) {
  bool pressed = Button(r, tip, on, tint is { } t ? new Color(t.r, t.g, t.b, 0.7f) : Edge0);
  Text.Font = GameFont.Tiny;
  float word = label.Length > 0 ? Text.CalcSize(label).x : 0f;
  bool both = label.Length > 0 && r.width >= word + 23f;
  float x = r.center.x - (both ? word + 17f : 14f) / 2f;
  Picto(icon, x, r.center.y - 7f, 14f, tint ?? Color.white);
  if (both) {
   Text.Anchor = TextAnchor.MiddleLeft;
   Widgets.Label(new Rect(x + 17f, r.y, word + 4f, r.height), label);
   Text.Anchor = TextAnchor.UpperLeft;
  }
  return pressed;
 }

 static void HeaderRow(Rect r, Rect panel, float width) {
  var settings = Settings;
  var collapse = new Rect(r.xMax - 22f, r.center.y - 10f, 22f, 20f);
  var resize = new Rect(collapse.x - 26f, collapse.y, 22f, 20f);
  var title = new Rect(r.x, r.y, resize.x - r.x - 4f, r.height);

  // A grip: the title bar moves the panel.
  for (int i = 0; i < 6; i++) Widgets.DrawBoxSolid(new Rect(r.x + 1f + 4f * (i % 2), r.center.y - 5f + 4f * (i / 2), 2f, 2f), new Color(1f, 1f, 1f, 0.28f));
  GUI.color = CoopUi.Accent;
  Text.Font = GameFont.Small;
  Text.Anchor = TextAnchor.MiddleLeft;
  Widgets.Label(new Rect(title.x + 13f, title.y + 1f, title.width - 13f, title.height), CoopUi.T("MiniMap.Title"));
  GUI.color = Color.white;
  TooltipHandler.TipRegion(title, CoopUi.T("MiniMap.Help"));

  bool size = Button(resize, CoopUi.T("MiniMap.SizeTip"), false, Edge0);
  bool fold = Button(collapse, CoopUi.T("MiniMap.CollapseTip"), false, Edge0);
  Text.Font = GameFont.Tiny;
  Text.Anchor = TextAnchor.MiddleCenter;
  Widgets.Label(resize, new[] { "S", "M", "L" }[Mathf.Clamp(settings.miniMapSize, 0, 2)]);
  Widgets.Label(collapse, settings.miniMapCollapsed ? "►" : "▼");
  Text.Anchor = TextAnchor.UpperLeft;
  if (size) { settings.miniMapSize = (settings.miniMapSize + 1) % Sizes.Length; Save(); }
  if (fold) { settings.miniMapCollapsed = !settings.miniMapCollapsed; follow = ""; dragging = false; Save(); }

  var ev = Event.current;
  if (ev.type == EventType.MouseDown && ev.button == 0 && Mouse.IsOver(title)) { moving = true; grab = ev.mousePosition - new Vector2(panel.x, panel.y); ev.Use(); }
  if (!moving) return;
  if (!Input.GetMouseButton(0)) { moving = false; Save(); return; }
  var at = ev.mousePosition - grab;
  settings.miniMapRight = Mathf.Clamp(UI.screenWidth - width - at.x, 0f, Math.Max(0f, UI.screenWidth - width));
  settings.miniMapTop = Mathf.Clamp(at.y, 0f, Math.Max(0f, UI.screenHeight - panel.height));
 }

 /// <summary>Over the picture: a soft inner shade, the north mark, and a red pulse while enemies are about.</summary>
 static void Frame(Rect r) {
  for (int i = 0; i < 4; i++) {
   GUI.color = new Color(0f, 0f, 0f, 0.28f - 0.07f * i);
   Widgets.DrawBox(r.ContractedBy(i));
  }
  GUI.color = enemyCount > 0 ? new Color(1f, 0.3f, 0.25f, 0.45f + 0.45f * Mathf.PingPong(Time.realtimeSinceStartup * 1.6f, 1f)) : new Color(CoopUi.Accent.r, CoopUi.Accent.g, CoopUi.Accent.b, 0.4f);
  Widgets.DrawBox(r.ExpandedBy(2f), enemyCount > 0 ? 2 : 1);
  GUI.color = Color.white;
  var north = new Rect(r.center.x - 9f, r.y + 3f, 18f, 16f);
  Box(north, new Color(0f, 0f, 0f, 0.5f));
  Text.Font = GameFont.Tiny;
  Text.Anchor = TextAnchor.MiddleCenter;
  Widgets.Label(north, CoopUi.T("MiniMap.North"));
  Text.Anchor = TextAnchor.UpperLeft;
 }

 /// <summary>How many colonists and enemies are in sight, and the zoom.</summary>
 static void StatusRow(Rect r) {
  Text.Font = GameFont.Tiny;
  Text.Anchor = TextAnchor.MiddleLeft;
  float x = r.x + 1f;
  void Count(Color color, string text, bool alive) {
   Draw(new Vector2(x + 4f, r.center.y), 9f, alive ? color : new Color(color.r, color.g, color.b, 0.35f));
   GUI.color = alive ? Color.white : CoopUi.Subtle;
   float w = Text.CalcSize(text).x;
   Widgets.Label(new Rect(x + 12f, r.y, w + 4f, r.height), text);
   GUI.color = Color.white;
   x += w + 24f;
  }
  Count(new Color(0.45f, 1f, 0.45f), colonistCount.ToString(), colonistCount > 0);
  Count(new Color(1f, 0.25f, 0.2f), enemyCount.ToString(), enemyCount > 0);
  TooltipHandler.TipRegion(new Rect(r.x, r.y, x - r.x, r.height), CoopUi.T("MiniMap.Counts", colonistCount, enemyCount));
  Text.Anchor = TextAnchor.MiddleRight;
  GUI.color = CoopUi.Subtle;
  Widgets.Label(r, "×" + MiniMapView.Zooms[Mathf.Clamp(Settings.miniMapZoom, 0, MiniMapView.Zooms.Length - 1)]);
  GUI.color = Color.white;
  Text.Anchor = TextAnchor.UpperLeft;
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
  var camera = Find.CameraDriver.MapPosition;
  if (!over && !dragging && ev.type == EventType.Repaint) center = new Vector2(camera.x, camera.z);
  var view = MiniMapView.At(map.Size.x, map.Size.z, Settings.miniMapZoom, center.x, center.y);

  GUI.DrawTextureWithTexCoords(r, picture!, new Rect(view.X / map.Size.x, view.Z / map.Size.z, view.Width / map.Size.x, view.Height / map.Size.z));

  bool Inside(Vector2 p) => p.x >= r.x && p.x <= r.xMax && p.y >= r.y && p.y <= r.yMax;
  Vector2 Edge(Vector2 p) => new Vector2(Mathf.Clamp(p.x, r.x + 4f, r.xMax - 4f), Mathf.Clamp(p.y, r.y + 4f, r.yMax - 4f));

  Collect(map);
  var mouse = ev.mousePosition;
  string hovered = "";
  foreach (var m in marks) {
   var at = Place(r, view, m.At);
   if (!Inside(at)) continue;
   Draw(at, m.Size, m.Color);
   if (over && m.Name.Length > 0 && (at - mouse).sqrMagnitude < 36f) hovered = m.Name;
  }

  // What this camera sees.
  var seen = Find.CameraDriver.CurrentViewRect;
  var a = Place(r, view, new Vector2(seen.minX, seen.maxZ + 1));
  var b = Place(r, view, new Vector2(seen.maxX + 1, seen.minZ));
  var frame = Rect.MinMaxRect(Mathf.Max(a.x, r.x), Mathf.Max(a.y, r.y), Mathf.Min(b.x, r.xMax), Mathf.Min(b.y, r.yMax));
  if (frame.width > 2f && frame.height > 2f) { GUI.color = new Color(1f, 1f, 1f, 0.85f); Widgets.DrawBox(frame); GUI.color = Color.white; }

  // The other players: a ring where each one looks and a dot with the name where their mouse is.
  foreach (var c in players) {
   if (c.World || c.Map != map.uniqueID) continue;
   var color = Session.CursorColor(c.Color);
   var looks = Place(r, view, new Vector2(c.CamX, c.CamZ));
   if (Inside(looks)) Draw(looks, 16f, new Color(color.r, color.g, color.b, 0.75f), hollow: true);
   var at = Place(r, view, Eased(c));
   bool inside = Inside(at);
   at = Edge(at);
   if (!inside) { Draw(at, 9f, color); continue; }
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
   var at = Edge(Place(r, view, Center(cell)));
   var color = ColorOf(author);
   float phase = (age * 1.5f) % 1f;
   Draw(at, 8f + 22f * phase, new Color(color.r, color.g, color.b, 1f - phase), hollow: true);
   Draw(at, 7f, color);
  }

  if (pingMode) { GUI.color = Color.yellow; Widgets.DrawBox(r, 2); GUI.color = Color.white; }
  if (hovered.Length > 0) TooltipHandler.TipRegion(r, new TipSignal(hovered, 0x4D4D5450));

  (float x, float z) Under() => view.ToMap((mouse.x - r.x) / r.width, (mouse.y - r.y) / r.height);

  if (ev.type == EventType.ScrollWheel && over) { Zoom(ev.delta.y > 0f ? -1 : 1); ev.Use(); }
  if (ev.type == EventType.MouseDown && over) {
   var (x, z) = Under();
   if (ev.button == 1 || ev.button == 0 && (pingMode || ev.alt)) { CoopChat.SendPing(map, new IntVec3((int)x, 0, (int)z)); pingMode = false; }
   else if (ev.button == 0) { dragging = true; follow = ""; Jump(x, z); }
   ev.Use();
  }
  if (!dragging) return;
  if (!Input.GetMouseButton(0)) { dragging = false; return; }
  if (ev.type == EventType.Repaint) { var (x, z) = Under(); Jump(x, z); }
 }

 static void Jump(float x, float z) => Find.CameraDriver.JumpToCurrentMapLoc(new Vector3(x, 0f, z));

 static void JumpTo(IntVec3 cell) {
  follow = "";
  center = Center(cell);
  Find.CameraDriver.JumpToCurrentMapLoc(cell);
 }

 static void Tools(Map map, Rect r) {
  float small = 26f, wide = (r.width - 2f * small - 4f * 4f) / 3f, x = r.x;
  Rect Next(float w) { var rect = new Rect(x, r.y, w, r.height); x += w + 4f; return rect; }
  if (Tool(Next(small), "minus", "", CoopUi.T("MiniMap.ZoomOutTip"))) Zoom(-1);
  if (Tool(Next(small), "plus", "", CoopUi.T("MiniMap.ZoomInTip"))) Zoom(1);
  if (Tool(Next(wide), "home", CoopUi.T("MiniMap.Home"), CoopUi.T("MiniMap.HomeTip"))) Home(map);
  if (Tool(Next(wide), "enemy", CoopUi.T("MiniMap.Enemy"), CoopUi.T("MiniMap.EnemyTip"), tint: enemyCount > 0 ? new Color(1f, 0.42f, 0.36f) : (Color?)null)) NextEnemy(map);
  if (Tool(Next(wide), "ping", CoopUi.T("MiniMap.Ping"), CoopUi.T("MiniMap.PingTip"), pingMode)) pingMode = !pingMode;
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

 /// <summary>A line per player: click looks where they look, right click follows them until clicked again.</summary>
 static void Chips(Rect r, List<CursorInfo> players) {
  foreach (var c in players) {
   var row = new Rect(r.x, r.y, r.width, Chip - 3f);
   bool followed = follow == c.Name;
   var color = Session.CursorColor(c.Color);
   Box(row, new Color(color.r, color.g, color.b, followed ? 0.26f : Mouse.IsOver(row) ? 0.18f : 0.08f));
   if (followed) Outline(row, new Color(color.r, color.g, color.b, 0.9f));
   Widgets.DrawBoxSolid(new Rect(row.x + 3f, row.y + 4f, 3f, row.height - 8f), color);
   var map = Find.Maps.FirstOrDefault(m => m.uniqueID == c.Map);
   string where = c.World ? CoopUi.T("MiniMap.OnWorld") : map != Find.CurrentMap ? CoopUi.T("MiniMap.OtherMap") : followed ? CoopUi.T("MiniMap.Following") : "";
   Text.Font = GameFont.Tiny;
   float right = where.Length > 0 ? Text.CalcSize(where).x + 6f : 0f;
   Text.Anchor = TextAnchor.MiddleLeft;
   Widgets.Label(new Rect(row.x + 12f, row.y, row.width - right - 32f, row.height), c.Name.Truncate(row.width - right - 32f));
   GUI.color = CoopUi.Subtle;
   Text.Anchor = TextAnchor.MiddleRight;
   Widgets.Label(new Rect(row.x, row.y, row.width - 24f, row.height), where);
   GUI.color = Color.white;
   Text.Anchor = TextAnchor.UpperLeft;
   if (followed || Mouse.IsOver(row)) Picto("eye", row.xMax - 19f, row.center.y - 7f, 14f, followed ? color : CoopUi.Subtle);
   TooltipHandler.TipRegion(row, CoopUi.T("MiniMap.PlayerTip", c.Name));
   var ev = Event.current;
   if (ev.type == EventType.MouseDown && Mouse.IsOver(row)) {
    if (ev.button == 1) follow = followed ? "" : c.Name;
    else if (ev.button == 0) { follow = ""; if (!c.World && map != null) CameraJumper.TryJump(new GlobalTargetInfo(new IntVec3((int)c.CamX, 0, (int)c.CamZ), map)); }
    ev.Use();
   }
   r.y += Chip;
  }
 }

 // Following ends when the player leaves this map, or this player moves the camera with the keys.
 static void Follow(Map map) {
  if (follow.Length == 0) return;
  var c = Session.OtherCursors.FirstOrDefault(o => o.Name == follow);
  bool own = KeyBindingDefOf.MapDolly_Left.IsDown || KeyBindingDefOf.MapDolly_Right.IsDown || KeyBindingDefOf.MapDolly_Up.IsDown || KeyBindingDefOf.MapDolly_Down.IsDown;
  if (own || c == null || c.World || c.Map != map.uniqueID) { follow = ""; return; }
  var now = Find.CameraDriver.MapPosition;
  var to = Vector2.Lerp(new Vector2(now.x, now.z), new Vector2(c.CamX, c.CamZ), 1f - Mathf.Exp(-Mathf.Min(Time.unscaledDeltaTime, 0.1f) * 6f));
  Jump(to.x, to.y);
 }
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
