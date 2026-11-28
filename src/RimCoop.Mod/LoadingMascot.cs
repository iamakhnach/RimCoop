using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace RimCoop {
internal static class LoadingMascot {
 internal enum Scene { Signal, World, Map, Save, Transfer, Restore, Workshop, Resync }

 static Texture2D? sprite;
 static Texture2D? holdingMapSprite;
 static bool lookedUp;
 static readonly Color Dark = new Color(0.08f, 0.15f, 0.20f);
 static readonly Color Blue = new Color(0.24f, 0.52f, 0.65f);
 static readonly Color Cyan = new Color(0.46f, 0.88f, 0.94f);
 static readonly Color Amber = new Color(1f, 0.68f, 0.29f);

 internal static Scene ForEvent(string key) => key switch {
  "GeneratingWorld" => Scene.World,
  "GeneratingMap" or "GeneratingMapForNewEncounter" => Scene.Map,
  "RimCoopNativeGameCheckpoint" => Scene.Save,
  "LoadingLongEvent" or "LoadingGame" => Scene.Restore,
  _ => Scene.Signal,
 };

 internal static void Draw(Rect bounds, Scene scene) {
  if (Event.current.type != EventType.Repaint || bounds.width <= 0f || bounds.height <= 0f) return;
  if (!lookedUp) {
   sprite = ContentFinder<Texture2D>.Get("RimCoop/LoadingMascot", false);
   holdingMapSprite = ContentFinder<Texture2D>.Get("RimCoop/LoadingMascotWithMap", false);
   lookedUp = true;
  }
  if (sprite == null) return;

  const float width = 160f, height = 88f;
  float scale = Mathf.Min(bounds.width / width, bounds.height / height);
  float x = bounds.center.x - width * scale / 2f;
  float y = bounds.center.y - height * scale / 2f;
  Rect Box(float left, float top, float w, float h) => new Rect(x + left * scale, y + top * scale, w * scale, h * scale);
  void Tile(float left, float top, float w, float h, Color color) => Widgets.DrawBoxSolid(Box(left, top, w, h), color);

  float time = Time.realtimeSinceStartup;
  float bob = Mathf.Sin(time * 3.2f) * 3f;
  Color previous = GUI.color;
  GUI.color = Color.white;
  try {
   if (scene == Scene.Map) {
    if (holdingMapSprite != null) DrawHoldingMap(Box(0f, 3f + bob, width, 82f), holdingMapSprite, time);
    else GUI.DrawTexture(Box(42f, 6f + bob, 76f, 76f), sprite, ScaleMode.ScaleToFit, true);
    return;
   }

   GUI.DrawTexture(Box(4f, 6f + bob, 76f, 76f), sprite, ScaleMode.ScaleToFit, true);
   switch (scene) {
    case Scene.World: {
     Tile(95f, 16f, 42f, 54f, Dark);
     Tile(89f, 24f, 54f, 38f, Dark);
     for (int row = 0; row < 3; row++) Tile(93f, 28f + row * 13f, 46f, 2f, Blue);
     float sweep = 98f + Mathf.PingPong(time * 36f, 34f);
     Tile(sweep, 21f, 3f, 44f, Cyan);
     Tile(83f + Mathf.PingPong(time * 28f, 60f), 12f, 5f, 5f, Amber);
     break;
    }
    case Scene.Save:
    case Scene.Restore:
    case Scene.Workshop: {
     Tile(110f, 42f, 43f, 30f, Dark);
     Tile(110f, 69f, 43f, 3f, Blue);
     for (int i = 0; i < 3; i++) {
      float progress = Mathf.Repeat(time * 0.7f + i / 3f, 1f);
      float travel = scene == Scene.Restore ? 1f - progress : progress;
      float left = scene == Scene.Workshop ? 116f + i * 10f : Mathf.Lerp(82f, 132f, travel);
      float top = scene == Scene.Workshop ? Mathf.Lerp(16f, 62f, progress) : 51f - Mathf.Sin(travel * Mathf.PI) * 25f;
      Tile(left, top, 8f, 8f, i == 0 ? Amber : Cyan);
     }
     break;
    }
    case Scene.Resync:
    case Scene.Transfer: {
     Tile(81f, 41f, 11f, 16f, Blue);
     Tile(141f, 41f, 11f, 16f, Blue);
     Tile(92f, 48f, 49f, 2f, Dark);
     for (int i = 0; i < 3; i++) {
      float offset = (time * 40f + i * 16f) % 48f;
      Tile(92f + offset, 41f, 5f, 5f, Cyan);
      if (scene == Scene.Resync) Tile(140f - offset, 52f, 5f, 5f, Amber);
     }
     break;
    }
    default:
     for (int i = 0; i < 5; i++) {
      float pulse = Mathf.Repeat(time * 1.4f - i * 0.16f, 1f);
      float barHeight = 6f + 22f * (1f - pulse);
      Tile(88f + i * 12f, 58f - barHeight, 7f, barHeight, Color.Lerp(Blue, Cyan, 1f - pulse));
     }
     break;
   }
  } finally {
   GUI.color = previous;
  }
 }

 static void DrawHoldingMap(Rect bounds, Texture2D pose, float time) {
  float width = Mathf.Min(bounds.width, bounds.height * pose.width / pose.height);
  float height = width * pose.height / pose.width;
  var image = new Rect(bounds.center.x - width / 2f, bounds.center.y - height / 2f, width, height);
  Matrix4x4 matrix = GUI.matrix;
  try {
   GUIUtility.RotateAroundPivot(Mathf.Sin(time * 2.1f) * 2.5f, image.center);
   GUI.DrawTexture(image, pose, ScaleMode.StretchToFill, true);
   // Tablet display bounds within the holding pose, in normalized sprite coordinates.
   var display = new Rect(image.x + width * 0.34f, image.y + height * 0.612f, width * 0.32f, height * 0.19f);
   float glowWidth = width * 0.025f;
   float scanX = display.x + (display.width - glowWidth) * Mathf.PingPong(time * 0.8f, 1f);
   Widgets.DrawBoxSolid(new Rect(scanX, display.y, glowWidth, display.height), new Color(Cyan.r, Cyan.g, Cyan.b, 0.20f));
   Widgets.DrawBoxSolid(new Rect(scanX + glowWidth * 0.4f, display.y, glowWidth * 0.25f, display.height), new Color(Cyan.r, Cyan.g, Cyan.b, 0.78f));
  } finally {
   GUI.matrix = matrix;
  }
 }

}

[HarmonyPatch]
internal static class CoopLongEventMascotPatch {
 static IEnumerable<MethodBase> TargetMethods() {
  yield return AccessTools.Method(typeof(LongEventHandler), "DrawLongEventWindow", new[] { typeof(Rect) });
  yield return AccessTools.Method(typeof(LongEventHandler), "DrawLongEventWindowContents", new[] { typeof(Rect) });
 }

 static void Postfix(MethodBase __originalMethod, Rect __0) {
  // The standard window draws its contents in a clipped group with local coordinates.
  // Draw above it after the group has closed. The full-screen path passes a screen rect.
  if (__originalMethod.Name == "DrawLongEventWindowContents" && __0.y <= 0f) return;
  if (Event.current.type != EventType.Repaint || (!Session.Hosting && !Session.Connected)) return;
  string key = LoadingScreen.EventKey();
  if (key.Length == 0) return;
  float height = Mathf.Min(88f, __0.y - 12f);
  if (height < 28f) return;
  LoadingMascot.Draw(new Rect(__0.center.x - 80f, __0.y - height - 6f, 160f, height), LoadingMascot.ForEvent(key));
 }
}
}
