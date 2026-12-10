using System;
using System.Collections.Generic;
using System.Linq;
using RimCoop.Core;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// The sharp picture of a zoomed minimap: several pixels a cell, with the ground's grain, soft shores, round
/// crowns and crisp edges of rock and walls. Drawn in square chunks, only those in view and a couple a frame,
/// over the one-pixel-a-cell picture, which shows through until a chunk is ready. Only reads the game.
/// </summary>
internal static class MiniMapDetail {
 const int Chunk = 24, Margin = 2, Grain = 64;
 const float Refresh = 2f;

 sealed class Piece { public Texture2D Texture = null!; public float At; }
 static readonly Dictionary<(int x, int z), Piece> pieces = new Dictionary<(int, int), Piece>();
 static Map? drawn;
 static int scale;

 static void Reset() {
  foreach (var p in pieces.Values) UnityEngine.Object.Destroy(p.Texture);
  pieces.Clear();
 }

 static IEnumerable<(int x, int z)> Visible(MiniMapView view) {
  for (int z = (int)(view.Z / Chunk); z <= (int)((view.Z + view.Height - 0.01f) / Chunk); z++)
   for (int x = (int)(view.X / Chunk); x <= (int)((view.X + view.Width - 0.01f) / Chunk); x++) yield return (x, z);
 }

 internal static void Update(Map map, MiniMapView view, float side) {
  if (view.Width >= map.Size.x) { if (pieces.Count > 0) Reset(); return; }
  // Two screen pixels for every point of the panel, so a Retina screen gets a sharp picture too.
  int wanted = Mathf.Clamp(Mathf.CeilToInt(side * 2f / view.Width), 4, 12);
  if (map != drawn || wanted != scale) { Reset(); drawn = map; scale = wanted; }
  float now = Time.realtimeSinceStartup;
  var visible = Visible(view).ToList();
  int made = 0;
  foreach (var key in visible) {
   if (pieces.ContainsKey(key)) continue;
   Render(map, key);
   if (++made >= 2) return;
  }
  if (made > 0) return;
  // Everything is there: bring the oldest one up to date.
  var stale = visible.OrderBy(k => pieces[k].At).FirstOrDefault();
  if (pieces.TryGetValue(stale, out var old) && now - old.At > Refresh) Render(map, stale);
  if (pieces.Count > 80) foreach (var key in pieces.Keys.Except(visible).ToList()) { UnityEngine.Object.Destroy(pieces[key].Texture); pieces.Remove(key); }
 }

 internal static void Draw(Map map, Rect r, MiniMapView view) {
  if (map != drawn || view.Width >= map.Size.x) return;
  foreach (var key in Visible(view)) {
   if (!pieces.TryGetValue(key, out var piece)) continue;
   float x0 = key.x * Chunk, z0 = key.z * Chunk, w = piece.Texture.width / (float)scale, h = piece.Texture.height / (float)scale;
   float left = Mathf.Max(x0, view.X), right = Mathf.Min(x0 + w, view.X + view.Width);
   float bottom = Mathf.Max(z0, view.Z), top = Mathf.Min(z0 + h, view.Z + view.Height);
   if (right <= left || top <= bottom) continue;
   var (u0, v0) = view.ToPicture(left, top);
   var (u1, v1) = view.ToPicture(right, bottom);
   GUI.DrawTextureWithTexCoords(Rect.MinMaxRect(r.x + u0 * r.width, r.y + v0 * r.height, r.x + u1 * r.width, r.y + v1 * r.height), piece.Texture,
    new Rect((left - x0) / w, (bottom - z0) / h, (right - left) / w, (top - bottom) / h));
  }
 }

 // ---- one chunk ----

 const byte Open = 0, Rock = 1, Wall = 2, Thing_ = 3, Fog = 4;
 struct Spot { public byte Kind, Plant; public Color Color; public float Snow; public float[]? Grain; }
 static bool Raised(in Spot s) => s.Kind == Rock || s.Kind == Wall || s.Kind == Fog;

 static Spot Read(Map map, int x, int z) {
  var cell = new IntVec3(Mathf.Clamp(x, 0, map.Size.x - 1), 0, Mathf.Clamp(z, 0, map.Size.z - 1));
  var spot = new Spot();
  if (map.fogGrid.IsFogged(cell)) { spot.Kind = Fog; return spot; }
  var terrain = map.terrainGrid.TerrainAt(cell);
  spot.Color = MiniMap.Ground(terrain);
  spot.Grain = GrainOf(terrain);
  spot.Snow = Mathf.Clamp01(map.snowGrid.GetDepth(cell)) * 0.85f;
  var edifice = map.edificeGrid[cell];
  if (edifice != null) {
   spot.Kind = edifice.def.building != null && edifice.def.building.isNaturalRock ? Rock : edifice.def.passability == Traversability.Impassable ? Wall : Thing_;
   spot.Color = MiniMap.EdificeColor(edifice);
   return spot;
  }
  var plant = cell.GetPlant(map);
  if (plant != null) spot.Plant = plant.def.plant.IsTree ? (byte)2 : (byte)1;
  return spot;
 }

 static readonly Dictionary<TerrainDef, float[]?> grains = new Dictionary<TerrainDef, float[]?>();

 /// <summary>The light and dark of a terrain's own texture, around 1.</summary>
 static float[]? GrainOf(TerrainDef def) {
  if (grains.TryGetValue(def, out var cached)) return cached;
  float[]? grain = null;
  try {
   var source = def.graphic?.MatSingle?.mainTexture;
   if (source != null) {
    var rt = RenderTexture.GetTemporary(Grain, Grain, 0, RenderTextureFormat.ARGB32);
    var previous = RenderTexture.active;
    Graphics.Blit(source, rt);
    RenderTexture.active = rt;
    var read = new Texture2D(Grain, Grain, TextureFormat.RGBA32, false);
    read.ReadPixels(new Rect(0, 0, Grain, Grain), 0, 0);
    read.Apply(false);
    RenderTexture.active = previous;
    RenderTexture.ReleaseTemporary(rt);
    var light = read.GetPixels().Select(p => p.r * 0.3f + p.g * 0.6f + p.b * 0.1f).ToArray();
    UnityEngine.Object.Destroy(read);
    float mean = light.Average();
    if (mean > 0.02f) grain = light.Select(l => Mathf.Clamp(1f + (l / mean - 1f) * 0.8f, 0.75f, 1.25f)).ToArray();
   }
  } catch (Exception e) { Log.Warning("[RimCoop] Minimap: no grain for terrain " + def.defName + ": " + e.Message); }
  return grains[def] = grain;
 }

 static void Render(Map map, (int x, int z) key) {
  int x0 = key.x * Chunk, z0 = key.z * Chunk;
  int w = Math.Min(Chunk, map.Size.x - x0), h = Math.Min(Chunk, map.Size.z - z0);
  if (w <= 0 || h <= 0) return;
  var spots = new Spot[w + 2 * Margin, h + 2 * Margin];
  for (int i = 0; i < spots.GetLength(0); i++)
   for (int j = 0; j < spots.GetLength(1); j++) spots[i, j] = Read(map, x0 + i - Margin, z0 + j - Margin);

  int width = w * scale, height = h * scale;
  var pixels = new Color32[width * height];
  float edge = Mathf.Max(1.2f / scale, 0.16f);
  for (int py = 0; py < height; py++)
   for (int px = 0; px < width; px++) {
    float lx = (px + 0.5f) / scale, lz = (py + 0.5f) / scale;
    int i = (int)lx + Margin, j = (int)lz + Margin;
    float fx = lx - (int)lx, fz = lz - (int)lz, wx = x0 + lx, wz = z0 + lz;
    var s = spots[i, j];
    bool raised = Raised(s);
    // Corners that stick out are rounded: what lies beyond shows there.
    if (raised && s.Kind != Wall) {
     int dx = fx < 0.5f ? -1 : 1, dz = fz < 0.5f ? -1 : 1;
     float cx = Mathf.Abs(fx - 0.5f), cz = Mathf.Abs(fz - 0.5f);
     if (cx * cx + cz * cz > 0.31f && !Raised(spots[i + dx, j]) && !Raised(spots[i, j + dz])) { s = spots[i + dx, j]; raised = false; }
    }
    Color color;
    if (raised) {
     if (s.Kind == Fog) {
      color = Color.Lerp(MiniMap.Rgb(62, 56, 54), MiniMap.Rgb(96, 87, 78), Mathf.PerlinNoise(wx * 0.085f, wz * 0.085f));
      color *= 0.88f + 0.24f * Mathf.PerlinNoise(wx * 0.9f + 40f, wz * 0.9f + 40f);
     } else color = s.Kind == Rock ? s.Color * (0.86f + 0.28f * Mathf.PerlinNoise(wx * 1.6f, wz * 1.6f)) : s.Color;
     if (fz > 1f - edge && !Raised(spots[i, j + 1]) || fx < edge && !Raised(spots[i - 1, j])) color *= 1.35f;
     else if (fz < edge && !Raised(spots[i, j - 1]) || fx > 1f - edge && !Raised(spots[i + 1, j])) color *= 0.6f;
     else if (s.Kind == Wall && (fx < 1f / scale || fz < 1f / scale)) color *= 0.84f;
    } else {
     // The border between two grounds wanders instead of following the cells.
     float jx = lx + (Mathf.PerlinNoise(wx * 1.3f, wz * 1.3f) - 0.5f) * 1.1f, jz = lz + (Mathf.PerlinNoise(wx * 1.3f + 17f, wz * 1.3f + 17f) - 0.5f) * 1.1f;
     var g = spots[Mathf.Clamp((int)(jx + Margin), 0, w + 2 * Margin - 1), Mathf.Clamp((int)(jz + Margin), 0, h + 2 * Margin - 1)];
     if (g.Kind != Open) g = s;
     color = g.Kind == Open ? g.Color : MiniMap.Rgb(128, 122, 108);
     if (g.Grain != null) color *= g.Grain[((int)(wz * 9f) & (Grain - 1)) * Grain + ((int)(wx * 9f) & (Grain - 1))];
     color = Color.Lerp(color, MiniMap.Rgb(232, 238, 242), g.Snow);
     // Shadows of rock and walls to the north west.
     if (Raised(spots[i - 1, j]) && fx < 0.55f) color *= 0.62f + 0.69f * fx;
     else if (Raised(spots[i, j + 1]) && fz > 0.45f) color *= 0.62f + 0.69f * (1f - fz);
     if (s.Kind == Thing_) {
      if (fx > 0.1f && fx < 0.9f && fz > 0.1f && fz < 0.9f) color = fx < 0.2f || fx > 0.8f || fz < 0.2f || fz > 0.8f ? s.Color * 0.6f : s.Color;
     } else if (s.Plant > 0) color = Crown(color, s.Plant == 2, fx, fz, Mathf.PerlinNoise(wx * 4f, wz * 4f));
    }
    color.a = 1f;
    pixels[py * width + px] = color;
   }

  if (!pieces.TryGetValue(key, out var piece)) pieces[key] = piece = new Piece { Texture = new Texture2D(width, height, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp } };
  piece.Texture.SetPixels32(pixels);
  piece.Texture.Apply(false);
  piece.At = Time.realtimeSinceStartup;
 }

 // A round crown lit from the north west, with a small shadow; bushes and grass are smaller and paler.
 static Color Crown(Color ground, bool tree, float fx, float fz, float leaves) {
  float radius = (tree ? 0.44f : 0.22f) + (leaves - 0.5f) * 0.14f;
  float dx = fx - 0.5f, dz = fz - 0.5f;
  if (dx * dx + dz * dz < radius * radius) {
   float light = Mathf.Clamp01(0.5f + (dz - dx) / (2f * radius));
   return tree ? Color.Lerp(MiniMap.Rgb(24, 56, 28), MiniMap.Rgb(78, 128, 58), light) : Color.Lerp(ground, MiniMap.Rgb(120, 162, 72), 0.45f + 0.4f * light);
  }
  return tree && (dx - 0.14f) * (dx - 0.14f) + (dz + 0.14f) * (dz + 0.14f) < radius * radius ? ground * 0.68f : ground;
 }
}
}
