using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using Thing = Verse.Thing;

namespace MinimapPreview {
/// <summary>
/// The minimap drawn with the game's own pictures: terrain textures, linked rock and walls and the other
/// buildings, composed on the processor in square chunks. Only chunks in view, a few a frame, over the
/// one-pixel-a-cell picture, which shows through until a chunk has faded in. Only reads the game.
/// </summary>
internal static class MiniMapDetail {
 const int Reach = 5;
 const float Fade = 0.25f;

 sealed class Piece { public Texture2D Texture = null!; public float Born, At; public int Signature; }

 /// <summary>One sharpness: how many pixels a cell gets, how many cells a chunk covers and how large the
 /// game's textures are read for it. A terrain texture repeats every 16 cells.</summary>
 sealed class Level {
  public int Scale, Chunk, Terrain, Atlas, Sprite;
  public readonly Dictionary<(int x, int z), Piece> Pieces = new Dictionary<(int, int), Piece>();
 }
 static readonly Level far = new Level { Scale = 8, Chunk = 16, Terrain = 128, Atlas = 256, Sprite = 64 };
 static readonly Level near = new Level { Scale = 16, Chunk = 16, Terrain = 256, Atlas = 512, Sprite = 128 };
 static readonly Level closest = new Level { Scale = 32, Chunk = 8, Terrain = 512, Atlas = 1024, Sprite = 256 };
 // From coarse to fine; a finer one is drawn over the coarser ones, which show while it is being made.
 static readonly Level[] levels = { far, near, closest };
 static readonly int[] kept = { 300, 100, 140 };
 static Map? drawn;
 static int sinceRefresh;

 static void Drop(Level level, IEnumerable<(int, int)> keys) {
  foreach (var key in keys.ToList()) { UnityEngine.Object.Destroy(level.Pieces[key].Texture); level.Pieces.Remove(key); }
 }

 static IEnumerable<(int x, int z)> Visible(Level level, MiniMapView view) {
  for (int z = (int)(view.Z / level.Chunk); z <= (int)((view.Z + view.Height - 0.01f) / level.Chunk); z++)
   for (int x = (int)(view.X / level.Chunk); x <= (int)((view.X + view.Width - 0.01f) / level.Chunk); x++) yield return (x, z);
 }

 /// <summary>The map style changed: every chunk is drawn again.</summary>
 internal static void Reset() { foreach (var each in levels) Drop(each, each.Pieces.Keys); drawn = null; }

 /// <summary>Draws missing chunks for up to a few milliseconds a frame, then keeps the visible ones fresh.</summary>
 internal static void Update(Map map, MiniMapView view, int detail) {
  if (map != drawn) { foreach (var each in levels) Drop(each, each.Pieces.Keys); drawn = map; }
  var level = levels[detail];
  var visible = Visible(level, view).ToList();
  var watch = System.Diagnostics.Stopwatch.StartNew();
  bool made = false;
  foreach (var key in visible) {
   if (level.Pieces.ContainsKey(key)) continue;
   Render(map, level, key);
   made = true;
   if (watch.ElapsedMilliseconds >= 10) break;
  }
  if (level.Pieces.Count > kept[detail]) Drop(level, level.Pieces.Keys.Except(visible));
  if (made || ++sinceRefresh < 6) return;
  // Everything is there: look at the one checked longest ago and redraw it only if the map there has changed.
  sinceRefresh = 0;
  var stale = visible.OrderBy(k => level.Pieces.TryGetValue(k, out var p) ? p.At : float.MaxValue).FirstOrDefault();
  if (!level.Pieces.TryGetValue(stale, out var old) || Time.realtimeSinceStartup - old.At < 1.5f) return;
  if (Signature(map, level, stale) != old.Signature) Render(map, level, stale);
  else old.At = Time.realtimeSinceStartup;
 }

 /// <summary>What a chunk shows, as a number: ground, snow, fog and buildings around it.</summary>
 static int Signature(Map map, Level level, (int x, int z) key) {
  int hash = 17;
  int x0 = key.x * level.Chunk, z0 = key.z * level.Chunk;
  for (int z = Math.Max(0, z0 - 2); z < Math.Min(map.Size.z, z0 + level.Chunk + 2); z++)
   for (int x = Math.Max(0, x0 - 2); x < Math.Min(map.Size.x, x0 + level.Chunk + 2); x++) {
    var cell = new IntVec3(x, 0, z);
    unchecked {
     hash = hash * 31 + map.terrainGrid.TerrainAt(cell).shortHash;
     hash = hash * 31 + (map.fogGrid.IsFogged(cell) ? 1 : 0) + 2 * (int)(map.snowGrid.GetDepth(cell) * 5f);
     var edifice = cell.GetEdifice(map);
     if (edifice != null) hash = hash * 31 + edifice.thingIDNumber;
    }
   }
  return hash;
 }

 internal static void Draw(Map map, Rect r, MiniMapView view, int detail) {
  if (map != drawn) return;
  for (int i = 0; i <= detail; i++) Draw(levels[i], r, view);
  GUI.color = Color.white;
 }

 static void Draw(Level level, Rect r, MiniMapView view) {
  float now = Time.realtimeSinceStartup;
  foreach (var key in Visible(level, view)) {
   if (!level.Pieces.TryGetValue(key, out var piece)) continue;
   float x0 = key.x * level.Chunk, z0 = key.z * level.Chunk, w = piece.Texture.width / (float)level.Scale, h = piece.Texture.height / (float)level.Scale;
   float left = Mathf.Max(x0, view.X), right = Mathf.Min(x0 + w, view.X + view.Width);
   float bottom = Mathf.Max(z0, view.Z), top = Mathf.Min(z0 + h, view.Z + view.Height);
   if (right <= left || top <= bottom) continue;
   var (u0, v0) = view.ToPicture(left, top);
   var (u1, v1) = view.ToPicture(right, bottom);
   GUI.color = new Color(1f, 1f, 1f, Mathf.Clamp01((now - piece.Born) / Fade));
   var to = Rect.MinMaxRect(r.x + u0 * r.width, r.y + v0 * r.height, r.x + u1 * r.width, r.y + v1 * r.height);
   var from = new Rect((left - x0) / w, (bottom - z0) / h, (right - left) / w, (top - bottom) / h);
   // Neighbouring chunks overlap by a fraction of a pixel, or the coarse picture shows through as a seam.
   const float overlap = 0.6f;
   float du = from.width * overlap / to.width, dv = from.height * overlap / to.height;
   to.width += overlap; to.height += overlap;
   from = new Rect(from.x, from.y - dv, from.width + du, from.height + dv);
   GUI.DrawTextureWithTexCoords(to, piece.Texture, from);
  }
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
  } catch (Exception e) { Log.WarningOnce("[Minimap & Map Preview] Minimap: cannot read texture " + source.name + ": " + e.Message, source.name.GetHashCode()); }
  return read[(source, size)] = data;
 }

 /// <summary>A smooth sample between four texture pixels, so that nothing turns into blocks when magnified.
 /// Colour is weighted by opacity: the empty surroundings of a picture do not darken its edge.</summary>
 static Color32 Sample(Color32[] data, int size, float x, float y, bool wrap) {
  x -= 0.5f; y -= 0.5f;
  int x0 = Mathf.FloorToInt(x), y0 = Mathf.FloorToInt(y);
  float fx = x - x0, fy = y - y0;
  int x1 = x0 + 1, y1 = y0 + 1;
  if (wrap) { x0 &= size - 1; x1 &= size - 1; y0 &= size - 1; y1 &= size - 1; }
  else { x0 = Mathf.Clamp(x0, 0, size - 1); x1 = Mathf.Clamp(x1, 0, size - 1); y0 = Mathf.Clamp(y0, 0, size - 1); y1 = Mathf.Clamp(y1, 0, size - 1); }
  Color32 a = data[y0 * size + x0], b = data[y0 * size + x1], c = data[y1 * size + x0], d = data[y1 * size + x1];
  float wa = (1f - fx) * (1f - fy) * a.a, wb = fx * (1f - fy) * b.a, wc = (1f - fx) * fy * c.a, wd = fx * fy * d.a;
  float sum = wa + wb + wc + wd;
  if (sum <= 0f) return default;
  return new Color32((byte)((a.r * wa + b.r * wb + c.r * wc + d.r * wd) / sum), (byte)((a.g * wa + b.g * wb + c.g * wc + d.g * wd) / sum),
   (byte)((a.b * wa + b.b * wb + c.b * wc + d.b * wd) / sum), (byte)sum);
 }

 // ---- one chunk ----

 /// <summary>A picture to lay on the chunk: where (in cells), how big, which part of its texture, tinted how.</summary>
 struct Sprite {
  public Color32[] Texture; public int Size; public float X, Z, Width, Height; public Rect Part; public Color Tint; public int Turn;
  public float Layer;
 }

 static void Render(Map map, Level level, (int x, int z) key) {
  int Scale = level.Scale;
  int x0 = key.x * level.Chunk, z0 = key.z * level.Chunk;
  int w = Math.Min(level.Chunk, map.Size.x - x0), h = Math.Min(level.Chunk, map.Size.z - z0);
  if (w <= 0 || h <= 0) return;
  int width = w * Scale, height = h * Scale;
  var pixels = new Color32[width * height];
  Ground(map, level, x0, z0, width, height, pixels);

  var sprites = new List<Sprite>();
  var seen = new HashSet<Thing>();
  for (int z = z0 - Reach; z < z0 + h + Reach; z++)
   for (int x = x0 - Reach; x < x0 + w + Reach; x++) {
    var cell = new IntVec3(x, 0, z);
    if (!cell.InBounds(map) || map.fogGrid.IsFogged(cell)) continue;
    foreach (var thing in map.thingGrid.ThingsListAtFast(cell)) {
     if (!seen.Add(thing)) continue;
     try { Add(map, level, thing, sprites); }
     catch (Exception e) { Log.WarningOnce("[Minimap & Map Preview] Minimap: cannot draw " + thing.def.defName + ": " + e.Message, thing.def.shortHash); }
    }
   }
  // Walls and rock first, other buildings over them.
  sprites.Sort((a, b) => a.Layer != b.Layer ? a.Layer.CompareTo(b.Layer) : b.Z.CompareTo(a.Z));
  foreach (var s in sprites) Lay(pixels, width, height, x0, z0, Scale, s);
  Fog(map, x0, z0, width, height, Scale, pixels);
  if (MiniMap.StyleOn) for (int i = 0; i < pixels.Length; i++) pixels[i] = MiniMap.Styled(pixels[i]);

  if (!level.Pieces.TryGetValue(key, out var piece)) {
   var tex = new Texture2D(width, height, TextureFormat.RGBA32, true) { filterMode = FilterMode.Trilinear, wrapMode = TextureWrapMode.Clamp };
   level.Pieces[key] = piece = new Piece { Texture = tex, Born = Time.realtimeSinceStartup };
  }
  piece.Texture.SetPixels32(pixels);
  piece.Texture.Apply(true);
  piece.At = Time.realtimeSinceStartup;
  piece.Signature = Signature(map, level, key);
 }

 struct Soil { public Color32[]? Texture; public Color Tint; }

 static Soil SoilAt(Map map, Level level, int x, int z) {
  var def = map.terrainGrid.TerrainAt(new IntVec3(Mathf.Clamp(x, 0, map.Size.x - 1), 0, Mathf.Clamp(z, 0, map.Size.z - 1)));
  // Water is drawn by a shader of its own: its flat colour here.
  if (def.IsWater) return new Soil { Tint = MiniMap.Ground(def) };
  var data = Pixels(def.graphic?.MatSingle?.mainTexture, level.Terrain);
  return new Soil { Texture = data, Tint = data == null ? MiniMap.Ground(def) : def.graphic!.color };
 }

 // How far the border between two grounds strays from the cell edge, tabulated: eight samples a cell, repeating.
 const int NoiseSize = 256;
 static float[]? noise;

 static float[] Noise() {
  if (noise != null) return noise;
  noise = new float[NoiseSize * NoiseSize];
  for (int y = 0; y < NoiseSize; y++)
   for (int x = 0; x < NoiseSize; x++) noise[y * NoiseSize + x] = (Mathf.PerlinNoise(x / 8f * 1.3f, y / 8f * 1.3f) - 0.5f) * 0.9f;
  return noise;
 }

 static void Ground(Map map, Level level, int x0, int z0, int width, int height, Color32[] pixels) {
  int Scale = level.Scale, size = level.Terrain, mask = size - 1;
  int w = width / Scale + 2, h = height / Scale + 2;
  var soils = new Soil[w * h];
  var snow = new float[w * h];
  for (int z = 0; z < h; z++)
   for (int x = 0; x < w; x++) {
    soils[z * w + x] = SoilAt(map, level, x0 + x - 1, z0 + z - 1);
    snow[z * w + x] = Mathf.Clamp01(map.snowGrid.GetDepth(new IntVec3(Mathf.Clamp(x0 + x - 1, 0, map.Size.x - 1), 0, Mathf.Clamp(z0 + z - 1, 0, map.Size.z - 1))));
   }
  var table = Noise();
  var white = new Color32(222, 228, 234, 255);
  float cells = 1f / Scale;
  for (int py = 0; py < height; py++) {
   float wz = z0 + (py + 0.5f) * cells;
   int nz = (z0 * 8 + py * 8 / Scale) & (NoiseSize - 1), tz = (z0 * Scale + py) & mask;
   for (int px = 0; px < width; px++) {
    float wx = x0 + (px + 0.5f) * cells;
    int nx = (x0 * 8 + px * 8 / Scale) & (NoiseSize - 1);
    // The border between two grounds wanders instead of following the cells, as the game blends them.
    int cx = Mathf.Clamp((int)(wx + table[nz * NoiseSize + nx] - x0 + 1f), 0, w - 1);
    int cz = Mathf.Clamp((int)(wz + table[((nz + 133) & (NoiseSize - 1)) * NoiseSize + ((nx + 71) & (NoiseSize - 1))] - z0 + 1f), 0, h - 1);
    int at = cz * w + cx;
    var tint = soils[at].Tint;
    var texture = soils[at].Texture;
    Color32 color;
    if (texture != null) {
     // The texture is read at the chunk's own density, so a pixel of it is a pixel here.
     var t = texture[tz * size + ((x0 * Scale + px) & mask)];
     color = new Color32((byte)(t.r * tint.r), (byte)(t.g * tint.g), (byte)(t.b * tint.b), 255);
    } else {
     float light = 1f + table[((nz * 3) & (NoiseSize - 1)) * NoiseSize + nx] * 0.15f;
     color = new Color32((byte)Mathf.Min(255f, tint.r * light * 255f), (byte)Mathf.Min(255f, tint.g * light * 255f), (byte)Mathf.Min(255f, tint.b * light * 255f), 255);
    }
    if (snow[at] > 0.02f) color = Color32.Lerp(color, white, snow[at] * 0.9f);
    pixels[py * width + px] = color;
   }
  }
 }

 static void Add(Map map, Level level, Thing thing, List<Sprite> sprites) {
  var def = thing.def;
  // The land and what stands built on it: no plants, items or chunks, which only clutter a small map.
  if (def.category != ThingCategory.Building) return;
  var graphic = thing.Graphic;
  if (graphic == null || def.drawerType == DrawerType.None) return;
  var data = def.graphicData;
  if (data != null && data.linkType != LinkDrawerType.None && def.category == ThingCategory.Building) {
   var atlas = Pixels(graphic.MatSingleFor(thing)?.mainTexture, level.Atlas);
   if (atlas == null) return;
   var cell = thing.Position;
   int links = (Linked(map, thing, cell + IntVec3.North) ? 1 : 0) | (Linked(map, thing, cell + IntVec3.East) ? 2 : 0)
    | (Linked(map, thing, cell + IntVec3.South) ? 4 : 0) | (Linked(map, thing, cell + IntVec3.West) ? 8 : 0);
   // The game's link atlas: sixteen tiles by neighbours, each with a margin around the cell.
   sprites.Add(new Sprite { Texture = atlas, Size = level.Atlas, X = cell.x + 0.5f, Z = cell.z + 0.5f, Width = 1f, Height = 1f, Tint = thing.DrawColor, Layer = 1f,
    Part = new Rect((links % 4) * 0.25f + 0.03125f, (links / 4) * 0.25f + 0.03125f, 0.1875f, 0.1875f) });
   // As the game does for rock: where a block of four is solid, the notch between the tiles is filled in.
   if (data.linkType == LinkDrawerType.CornerFiller)
    for (int dx = -1; dx <= 1; dx += 2)
     for (int dz = -1; dz <= 1; dz += 2)
      if (Linked(map, thing, cell + new IntVec3(dx, 0, 0)) && Linked(map, thing, cell + new IntVec3(0, 0, dz)) && Linked(map, thing, cell + new IntVec3(dx, 0, dz)))
       sprites.Add(new Sprite { Texture = atlas, Size = level.Atlas, X = cell.x + 0.5f + dx * 0.5f, Z = cell.z + 0.5f + dz * 0.5f, Width = 0.5f, Height = 0.5f,
        Tint = thing.DrawColor, Layer = 1.1f, Part = new Rect(0.5f, 0.6f, 0f, 0f) });
   return;
  }
  var texture = Pixels(graphic.MatAt(thing.Rotation, thing)?.mainTexture, level.Sprite);
  if (texture == null) return;
  var sprite = new Sprite { Texture = texture, Size = level.Sprite, Tint = thing.DrawColor, Part = new Rect(0f, 0f, 1f, 1f) };
  var center = thing.TrueCenter();
  var size = graphic.drawSize;
  if (graphic.ShouldDrawRotated) sprite.Turn = thing.Rotation.AsInt;
  else if (thing.Rotation.IsHorizontal) size = new Vector2(size.y, size.x);
  sprite.X = center.x; sprite.Z = center.z; sprite.Width = size.x; sprite.Height = size.y;
  sprite.Layer = 1.5f;
  sprites.Add(sprite);
 }

 static bool Linked(Map map, Thing thing, IntVec3 at) {
  if (!at.InBounds(map)) return true;
  foreach (var other in map.thingGrid.ThingsListAtFast(at))
   if (other.def.graphicData != null && (other.def.graphicData.linkFlags & thing.def.graphicData.linkFlags) != 0) return true;
  return false;
 }

 static void Lay(Color32[] pixels, int width, int height, int x0, int z0, int Scale, in Sprite s) {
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
    var t = Sample(s.Texture, s.Size, (s.Part.x + u * s.Part.width) * s.Size, (s.Part.y + v * s.Part.height) * s.Size, wrap: false);
    if (t.a < 8) continue;
    float a = t.a / 255f;
    var under = pixels[py * width + px];
    pixels[py * width + px] = new Color32((byte)(under.r + (t.r * s.Tint.r - under.r) * a), (byte)(under.g + (t.g * s.Tint.g - under.g) * a), (byte)(under.b + (t.b * s.Tint.b - under.b) * a), 255);
   }
 }

 /// <summary>Unexplored cells are dark, as in the game, with a soft edge.</summary>
 static void Fog(Map map, int x0, int z0, int width, int height, int Scale, Color32[] pixels) {
  int w = width / Scale + 2, h = height / Scale + 2;
  var hidden = new float[w * h];
  bool any = false;
  for (int z = 0; z < h; z++)
   for (int x = 0; x < w; x++) {
    var cell = new IntVec3(Mathf.Clamp(x0 + x - 1, 0, map.Size.x - 1), 0, Mathf.Clamp(z0 + z - 1, 0, map.Size.z - 1));
    if (map.fogGrid.IsFogged(cell)) { hidden[z * w + x] = 1f; any = true; }
   }
  if (!any) return;
  var dark = new Color32(30, 27, 25, 255);
  for (int py = 0; py < height; py++)
   for (int px = 0; px < width; px++) {
    float gx = (px + 0.5f) / Scale + 0.5f, gz = (py + 0.5f) / Scale + 0.5f;
    int x = (int)gx, z = (int)gz, i = z * w + x;
    float fx = gx - x, fz = gz - z;
    float amount = Mathf.Lerp(Mathf.Lerp(hidden[i], hidden[i + 1], fx), Mathf.Lerp(hidden[i + w], hidden[i + w + 1], fx), fz);
    if (amount > 0f) pixels[py * width + px] = amount >= 1f ? dark : Color32.Lerp(pixels[py * width + px], dark, amount);
   }
 }
}
}
