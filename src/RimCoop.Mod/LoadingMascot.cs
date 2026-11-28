using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace RimCoop {
internal static class LoadingMascot {
 internal enum Scene { Signal, World, Map, Save, Transfer, Restore, Workshop, Resync }

 static Texture2D? sprite;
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
  float bob = Mathf.Sin(time * (scene == Scene.Map ? 4.8f : 3.2f)) * 3f;
  Color previous = GUI.color;
  GUI.color = Color.white;
  try {
   GUI.DrawTexture(Box(4f, 6f + bob, 76f, 76f), sprite, ScaleMode.ScaleToFit, true);
   switch (scene) {
    case Scene.Map: {
     float phase = Mathf.Repeat(time * 0.65f, 1f);
     Tile(78f, 35f, 77f, 42f, Dark);
     // A chart unfolds from the robot outward and the highlighted sector moves across it.
     int columns = Mathf.Min(5, 1 + Mathf.FloorToInt(phase * 8f));
     for (int column = 0; column < columns; column++) {
      for (int row = 0; row < 3; row++) {
       Color terrain = (column + row * 2) % 5 < 2 ? Blue : new Color(0.29f, 0.50f, 0.34f);
       Tile(82f + column * 14f, 39f + row * 12f, 12f, 10f, terrain);
      }
     }
     Tile(82f + (columns - 1) * 14f, 39f, 2f, 34f, Amber);
     Tile(82f + phase * 64f, 23f + Mathf.Sin(phase * Mathf.PI) * -10f, 5f, 5f, Cyan);
     break;
    }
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
