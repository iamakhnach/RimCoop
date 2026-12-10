using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimCoop.Core;
using UnityEngine;
using Verse;
using Thing = Verse.Thing;

namespace RimCoop {
/// <summary>
/// The minimap drawn with the game's own pictures: terrain textures, linked rock and walls, plants, buildings
/// and items, composed on the processor in square chunks. Only chunks in view, a few a frame, over the
/// one-pixel-a-cell picture, which shows through until a chunk has faded in. Only reads the game.
/// </summary>
internal static class MiniMapDetail {
 const int Chunk = 24, Scale = 8, Reach = 5;
 // A terrain texture repeats every 16 cells here: 8 pixels a cell, the same as the chunks.
 const int TerrainPixels = 128, AtlasPixels = 256, SpritePixels = 64;
 const float Fade = 0.25f;

 sealed class Piece { public Texture2D Texture = null!; public float Born, At; }
 static readonly Dictionary<(int x, int z), Piece> pieces = new Dictionary<(int, int), Piece>();
 static Map? drawn;
 static int sinceRefresh;

 static void Reset() {
  foreach (var p in pieces.Values) UnityEngine.Object.Destroy(p.Texture);
  pieces.Clear();
 }

 static IEnumerable<(int x, int z)> Visible(MiniMapView view) {
  for (int z = (int)(view.Z / Chunk); z <= (int)((view.Z + view.Height - 0.01f) / Chunk); z++)
   for (int x = (int)(view.X / Chunk); x <= (int)((view.X + view.Width - 0.01f) / Chunk); x++) yield return (x, z);
 }

 internal static void Update(Map map, MiniMapView view) {
  if (map != drawn) { Reset(); drawn = map; }
  var visible = Visible(view).ToList();
  int made = 0;
  foreach (var key in visible) {
   if (pieces.ContainsKey(key)) continue;
   Render(map, key);
   if (++made >= 3) return;
  }
  if (made > 0 || ++sinceRefresh < 3) return;
  // Everything is there: bring the oldest one up to date.
  sinceRefresh = 0;
  var stale = visible.OrderBy(k => pieces.TryGetValue(k, out var p) ? p.At : 0f).FirstOrDefault();
  if (pieces.TryGetValue(stale, out var old) && Time.realtimeSinceStartup - old.At > 2f) Render(map, stale);
 }

 internal static void Draw(Map map, Rect r, MiniMapView view) {
  if (map != drawn) return;
  float now = Time.realtimeSinceStartup;
  foreach (var key in Visible(view)) {
   if (!pieces.TryGetValue(key, out var piece)) continue;
   float x0 = key.x * Chunk, z0 = key.z * Chunk, w = piece.Texture.width / (float)Scale, h = piece.Texture.height / (float)Scale;
   float left = Mathf.Max(x0, view.X), right = Mathf.Min(x0 + w, view.X + view.Width);
   float bottom = Mathf.Max(z0, view.Z), top = Mathf.Min(z0 + h, view.Z + view.Height);
   if (right <= left || top <= bottom) continue;
   var (u0, v0) = view.ToPicture(left, top);
   var (u1, v1) = view.ToPicture(right, bottom);
   GUI.color = new Color(1f, 1f, 1f, Mathf.Clamp01((now - piece.Born) / Fade));
   GUI.DrawTextureWithTexCoords(Rect.MinMaxRect(r.x + u0 * r.width, r.y + v0 * r.height, r.x + u1 * r.width, r.y + v1 * r.height), piece.Texture,
    new Rect((left - x0) / w, (bottom - z0) / h, (right - left) / w, (top - bottom) / h));
  }
  GUI.color = Color.white;
 }

 // ---- the game's textures, read back once ----

 static readonly Dictionary<(Texture, int), Color32[]?> read = new Dictionary<(Texture, int), Color32[]?>();

 static Color32[]? Pixels(Texture? source, int size) {
  if (source == null) return null;
  if (read.TryGetValue((source, size), out var cached)) return cached;
  Color32[]? data = null;
  try {
   var rt = RenderTexture.GetTemporary(size, size, 0, RenderTextureFormat.ARGB32);
   var previous = RenderTexture.active;
   Graphics.Blit(source, rt);
   RenderTexture.active = rt;
   var copy = new Texture2D(size, size, TextureFormat.RGBA32, false);
   copy.ReadPixels(new Rect(0, 0, size, size), 0, 0);
   copy.Apply(false);
   RenderTexture.active = previous;
   RenderTexture.ReleaseTemporary(rt);
   data = copy.GetPixels32();
   UnityEngine.Object.Destroy(copy);
  } catch (Exception e) { Log.WarningOnce("[RimCoop] Minimap: cannot read texture " + source.name + ": " + e.Message, source.name.GetHashCode()); }
  return read[(source, size)] = data;
 }

 // ---- one chunk ----

 /// <summary>A picture to lay on the chunk: where (in cells), how big, which part of its texture, tinted how.</summary>
 struct Sprite {
  public Color32[] Texture; public int Size; public float X, Z, Width, Height; public Rect Part; public Color Tint; public int Turn; public bool Flip;
  public float Layer;
 }

 static void Render(Map map, (int x, int z) key) {
  int x0 = key.x * Chunk, z0 = key.z * Chunk;
  int w = Math.Min(Chunk, map.Size.x - x0), h = Math.Min(Chunk, map.Size.z - z0);
  if (w <= 0 || h <= 0) return;
  int width = w * Scale, height = h * Scale;
  var pixels = new Color32[width * height];
  Ground(map, x0, z0, width, height, pixels);

  var sprites = new List<Sprite>();
  var seen = new HashSet<Thing>();
  for (int z = z0 - Reach; z < z0 + h + Reach; z++)
   for (int x = x0 - Reach; x < x0 + w + Reach; x++) {
    var cell = new IntVec3(x, 0, z);
    if (!cell.InBounds(map) || map.fogGrid.IsFogged(cell)) continue;
    foreach (var thing in map.thingGrid.ThingsListAtFast(cell)) {
     if (!seen.Add(thing)) continue;
     try { Add(map, thing, sprites); }
     catch (Exception e) { Log.WarningOnce("[RimCoop] Minimap: cannot draw " + thing.def.defName + ": " + e.Message, thing.def.shortHash); }
    }
   }
  // Low things first; of two plants the southern one covers the northern one.
  sprites.Sort((a, b) => a.Layer != b.Layer ? a.Layer.CompareTo(b.Layer) : b.Z.CompareTo(a.Z));
  foreach (var s in sprites) Lay(pixels, width, height, x0, z0, s);
  Fog(map, x0, z0, width, height, pixels);

  if (!pieces.TryGetValue(key, out var piece)) {
   var tex = new Texture2D(width, height, TextureFormat.RGBA32, true) { filterMode = FilterMode.Trilinear, wrapMode = TextureWrapMode.Clamp };
   pieces[key] = piece = new Piece { Texture = tex, Born = Time.realtimeSinceStartup };
  }
  piece.Texture.SetPixels32(pixels);
  piece.Texture.Apply(true);
  piece.At = Time.realtimeSinceStartup;
 }

 struct Soil { public Color32[]? Texture; public Color Tint; }

 static Soil SoilAt(Map map, int x, int z) {
  var def = map.terrainGrid.TerrainAt(new IntVec3(Mathf.Clamp(x, 0, map.Size.x - 1), 0, Mathf.Clamp(z, 0, map.Size.z - 1)));
  // Water is drawn by a shader of its own: its flat colour here.
  if (def.IsWater) return new Soil { Tint = MiniMap.Ground(def) };
  var data = Pixels(def.graphic?.MatSingle?.mainTexture, TerrainPixels);
  return new Soil { Texture = data, Tint = data == null ? MiniMap.Ground(def) : def.graphic!.color };
 }

 static void Ground(Map map, int x0, int z0, int width, int height, Color32[] pixels) {
  var soils = new Dictionary<(int, int), Soil>();
  Soil At(int x, int z) { if (!soils.TryGetValue((x, z), out var s)) soils[(x, z)] = s = SoilAt(map, x, z); return s; }
  for (int py = 0; py < height; py++)
   for (int px = 0; px < width; px++) {
    float wx = x0 + (px + 0.5f) / Scale, wz = z0 + (py + 0.5f) / Scale;
    // The border between two grounds wanders instead of following the cells, as the game blends them.
    float jx = wx + (Mathf.PerlinNoise(wx * 1.3f, wz * 1.3f) - 0.5f) * 0.9f, jz = wz + (Mathf.PerlinNoise(wx * 1.3f + 17f, wz * 1.3f + 17f) - 0.5f) * 0.9f;
    var soil = At(Mathf.FloorToInt(jx), Mathf.FloorToInt(jz));
    Color color = soil.Tint;
    if (soil.Texture != null) {
     var t = soil.Texture[(((int)(wz * Scale)) & (TerrainPixels - 1)) * TerrainPixels + (((int)(wx * Scale)) & (TerrainPixels - 1))];
     color = new Color(t.r / 255f * color.r, t.g / 255f * color.g, t.b / 255f * color.b, 1f);
    } else color *= 0.93f + 0.14f * Mathf.PerlinNoise(wx * 0.6f, wz * 0.9f);
    float snow = Mathf.Clamp01(map.snowGrid.GetDepth(new IntVec3(Mathf.Min((int)wx, map.Size.x - 1), 0, Mathf.Min((int)wz, map.Size.z - 1))));
    if (snow > 0.02f) color = Color.Lerp(color, MiniMap.Rgb(222, 228, 234), snow * 0.9f);
    color.a = 1f;
    pixels[py * width + px] = color;
   }
 }

 static void Add(Map map, Thing thing, List<Sprite> sprites) {
  var def = thing.def;
  bool plant = thing is Plant;
  if (!plant && def.category != ThingCategory.Building && def.category != ThingCategory.Item) return;
  var graphic = thing.Graphic;
  if (graphic == null || def.drawerType == DrawerType.None) return;
  var data = def.graphicData;
  if (data != null && data.linkType != LinkDrawerType.None && def.category == ThingCategory.Building) {
   var atlas = Pixels(graphic.MatSingleFor(thing)?.mainTexture, AtlasPixels);
   if (atlas == null) return;
   var cell = thing.Position;
   int links = (Linked(map, thing, cell + IntVec3.North) ? 1 : 0) | (Linked(map, thing, cell + IntVec3.East) ? 2 : 0)
    | (Linked(map, thing, cell + IntVec3.South) ? 4 : 0) | (Linked(map, thing, cell + IntVec3.West) ? 8 : 0);
   // The game's link atlas: sixteen tiles by neighbours, each with a margin around the cell.
   sprites.Add(new Sprite { Texture = atlas, Size = AtlasPixels, X = cell.x + 0.5f, Z = cell.z + 0.5f, Width = 1f, Height = 1f, Tint = thing.DrawColor, Layer = 1f,
    Part = new Rect((links % 4) * 0.25f + 0.03125f, (links / 4) * 0.25f + 0.03125f, 0.1875f, 0.1875f) });
   return;
  }
  var texture = Pixels(graphic.MatAt(thing.Rotation, thing)?.mainTexture, SpritePixels);
  if (texture == null) return;
  var sprite = new Sprite { Texture = texture, Size = SpritePixels, Tint = thing.DrawColor, Part = new Rect(0f, 0f, 1f, 1f) };
  if (thing is Plant p) {
   float size = def.plant.visualSizeRange.LerpThroughRange(p.Growth);
   int id = thing.thingIDNumber;
   sprite.Width = sprite.Height = size * graphic.drawSize.x;
   sprite.X = thing.Position.x + 0.5f + ((id * 31 % 13) - 6) * 0.025f;
   sprite.Z = thing.Position.z + 0.5f + Mathf.Max(0f, sprite.Height - 1f) * 0.35f + ((id * 17 % 11) - 5) * 0.025f;
   sprite.Tint = Color.white;
   sprite.Flip = (id & 1) == 0;
   sprite.Layer = 3f;
  } else {
   var center = thing.TrueCenter();
   var size = graphic.drawSize;
   if (graphic.ShouldDrawRotated) sprite.Turn = thing.Rotation.AsInt;
   else if (thing.Rotation.IsHorizontal) size = new Vector2(size.y, size.x);
   sprite.X = center.x; sprite.Z = center.z; sprite.Width = size.x; sprite.Height = size.y;
   sprite.Layer = def.category == ThingCategory.Item ? 2f : 1.5f;
  }
  sprites.Add(sprite);
 }

 static bool Linked(Map map, Thing thing, IntVec3 at) {
  if (!at.InBounds(map)) return true;
  foreach (var other in map.thingGrid.ThingsListAtFast(at))
   if (other.def.graphicData != null && (other.def.graphicData.linkFlags & thing.def.graphicData.linkFlags) != 0) return true;
  return false;
 }

 static void Lay(Color32[] pixels, int width, int height, int x0, int z0, in Sprite s) {
  bool sideways = (s.Turn & 1) == 1;
  float w = sideways ? s.Height : s.Width, h = sideways ? s.Width : s.Height;
  float left = (s.X - w / 2f - x0) * Scale, bottom = (s.Z - h / 2f - z0) * Scale;
  int fromX = Math.Max(0, (int)Math.Floor(left)), toX = Math.Min(width, (int)Math.Ceiling(left + w * Scale));
  int fromY = Math.Max(0, (int)Math.Floor(bottom)), toY = Math.Min(height, (int)Math.Ceiling(bottom + h * Scale));
  for (int py = fromY; py < toY; py++)
   for (int px = fromX; px < toX; px++) {
    float u = (px + 0.5f - left) / (w * Scale), v = (py + 0.5f - bottom) / (h * Scale);
    if (u < 0f || u >= 1f || v < 0f || v >= 1f) continue;
    // A quarter turn to the east is clockwise on the map.
    if (s.Turn == 1) (u, v) = (1f - v, u);
    else if (s.Turn == 2) (u, v) = (1f - u, 1f - v);
    else if (s.Turn == 3) (u, v) = (v, 1f - u);
    if (s.Flip) u = 1f - u;
    int tx = Mathf.Clamp((int)((s.Part.x + u * s.Part.width) * s.Size), 0, s.Size - 1), ty = Mathf.Clamp((int)((s.Part.y + v * s.Part.height) * s.Size), 0, s.Size - 1);
    var t = s.Texture[ty * s.Size + tx];
    if (t.a < 8) continue;
    float a = t.a / 255f;
    var under = pixels[py * width + px];
    pixels[py * width + px] = new Color32((byte)(under.r + (t.r * s.Tint.r - under.r) * a), (byte)(under.g + (t.g * s.Tint.g - under.g) * a), (byte)(under.b + (t.b * s.Tint.b - under.b) * a), 255);
   }
 }

 /// <summary>Unexplored cells are dark, as in the game, with a soft edge.</summary>
 static void Fog(Map map, int x0, int z0, int width, int height, Color32[] pixels) {
  float Hidden(int x, int z) {
   var cell = new IntVec3(Mathf.Clamp(x, 0, map.Size.x - 1), 0, Mathf.Clamp(z, 0, map.Size.z - 1));
   return map.fogGrid.IsFogged(cell) ? 1f : 0f;
  }
  for (int py = 0; py < height; py++)
   for (int px = 0; px < width; px++) {
    float gx = x0 + (px + 0.5f) / Scale - 0.5f, gz = z0 + (py + 0.5f) / Scale - 0.5f;
    int x = Mathf.FloorToInt(gx), z = Mathf.FloorToInt(gz);
    float fx = gx - x, fz = gz - z;
    float amount = Mathf.Lerp(Mathf.Lerp(Hidden(x, z), Hidden(x + 1, z), fx), Mathf.Lerp(Hidden(x, z + 1), Hidden(x + 1, z + 1), fx), fz);
    if (amount <= 0f) continue;
    pixels[py * width + px] = Color32.Lerp(pixels[py * width + px], new Color32(30, 27, 25, 255), amount);
   }
 }
}
}
