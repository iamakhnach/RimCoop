using UnityEngine;
using Verse;

namespace MinimapPreview {
/// <summary>The picture shown while a map preview is being built.</summary>
[StaticConstructorOnStartup]
internal static class LoadingMascot {
 static Texture2D? pose;
 static readonly Color Cyan = new Color(0.46f, 0.88f, 0.94f);

 internal static void Draw(Rect bounds) {
  if (Event.current.type != EventType.Repaint || bounds.width <= 0f || bounds.height <= 0f) return;
  pose ??= ContentFinder<Texture2D>.Get("MinimapPreview/LoadingMascotWithMap", false);
  if (pose == null) return;
  float time = Time.realtimeSinceStartup;
  float scale = Mathf.Min(bounds.width / pose.width, bounds.height * 0.91f / pose.height);
  float width = pose.width * scale, height = pose.height * scale;
  var image = new Rect(bounds.center.x - width / 2f, bounds.center.y - height / 2f + bounds.height * 0.034f * Mathf.Sin(time * 3.2f), width, height);
  GUI.DrawTexture(image, pose, ScaleMode.StretchToFill, true);
  DrawMapScan(image, time);
 }

 static void DrawMapScan(Rect image, float time) {
  float width = image.width, height = image.height;
  // Tablet display bounds within the holding pose, in normalized sprite coordinates.
  var display = new Rect(image.x + width * 0.34f, image.y + height * 0.612f, width * 0.32f, height * 0.19f);
  float glowWidth = width * 0.025f;
  float scanX = display.x + (display.width - glowWidth) * Mathf.PingPong(time * 0.8f, 1f);
  Widgets.DrawBoxSolid(new Rect(scanX, display.y, glowWidth, display.height), new Color(Cyan.r, Cyan.g, Cyan.b, 0.20f));
  Widgets.DrawBoxSolid(new Rect(scanX + glowWidth * 0.4f, display.y, glowWidth * 0.25f, display.height), new Color(Cyan.r, Cyan.g, Cyan.b, 0.78f));
 }
}
}
