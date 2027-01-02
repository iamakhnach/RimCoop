using System;

namespace MinimapPreview {
/// <summary>The part of a map the minimap shows: cells from (X, Z), Width by Height. Z grows to the north.</summary>
public readonly struct MiniMapView {
 public static readonly int[] Zooms = { 1, 2, 3, 4, 6 };
 public readonly float X, Z, Width, Height;
 MiniMapView(float x, float z, float width, float height) { X = x; Z = z; Width = width; Height = height; }

 /// <summary>The view at a zoom level around a cell, kept inside the map.</summary>
 public static MiniMapView At(int mapWidth, int mapHeight, int level, float centerX, float centerZ) =>
  Zoomed(mapWidth, mapHeight, Zooms[Math.Max(0, Math.Min(Zooms.Length - 1, level))], centerX, centerZ);

 /// <summary>The same for any magnification, as between two levels while the zoom glides.</summary>
 public static MiniMapView Zoomed(int mapWidth, int mapHeight, float zoom, float centerX, float centerZ) {
  zoom = Math.Max(1f, zoom);
  float w = mapWidth / zoom, h = mapHeight / zoom;
  return new MiniMapView(Math.Max(0f, Math.Min(mapWidth - w, centerX - w / 2f)), Math.Max(0f, Math.Min(mapHeight - h, centerZ - h / 2f)), w, h);
 }

 /// <summary>A cell as fractions of the picture: u from the left, v from the top.</summary>
 public (float u, float v) ToPicture(float x, float z) => ((x - X) / Width, 1f - (z - Z) / Height);

 /// <summary>The map position under a point of the picture; points outside it stay on the view's edge.</summary>
 public (float x, float z) ToMap(float u, float v) =>
  (X + Math.Max(0f, Math.Min(0.999f, u)) * Width, Z + Math.Max(0f, Math.Min(0.999f, 1f - v)) * Height);
}
}
