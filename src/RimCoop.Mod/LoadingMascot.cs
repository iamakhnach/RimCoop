using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace RimCoop {
internal static class LoadingMascot {
 internal enum Scene { Signal, World, Map, Save, Transfer, Restore, Workshop, Resync }

 static readonly Dictionary<Scene, Texture2D?> poses = new Dictionary<Scene, Texture2D?>();
 static Texture2D? fallback;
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
  if (!poses.TryGetValue(scene, out var pose)) {
   string path = scene == Scene.Map ? "RimCoop/LoadingMascotWithMap" : "RimCoop/LoadingMascots/" + scene;
   pose = ContentFinder<Texture2D>.Get(path, false);
   poses.Add(scene, pose);
  }
  if (pose == null) fallback ??= ContentFinder<Texture2D>.Get("RimCoop/LoadingMascot", false);
  var texture = pose ?? fallback;
  if (texture == null) return;

  float time = Time.realtimeSinceStartup;
  float rhythm = scene switch {
   Scene.Signal => 2.5f, Scene.World => 1.8f, Scene.Save => 2.2f,
   Scene.Transfer => 4.2f, Scene.Restore => 2.9f, Scene.Workshop => 5.2f,
   Scene.Resync => 3.5f, _ => 3.2f,
  };
  float beat = Mathf.Sin(time * rhythm);
  float scale = Mathf.Min(bounds.width / texture.width, bounds.height * 0.91f / texture.height);
  float width = texture.width * scale, height = texture.height * scale;
  float lift = bounds.height * 0.034f * beat;
  float drift = scene == Scene.Transfer ? bounds.height * 0.05f * beat : 0f;
  var image = new Rect(bounds.center.x - width / 2f + drift, bounds.center.y - height / 2f + lift, width, height);
  Color previous = GUI.color;
  Matrix4x4 matrix = GUI.matrix;
  try {
   GUI.color = Color.white;
   float tilt = scene == Scene.Workshop ? -5f * Mathf.Max(0f, beat) : 2.5f * Mathf.Sin(time * rhythm * 0.65f);
   GUIUtility.RotateAroundPivot(tilt, image.center);
   GUI.DrawTexture(image, texture, ScaleMode.StretchToFill, true);
   if (pose == null) return;
   if (scene == Scene.Map) DrawMapScan(image, time);
   else DrawEffects(image, scene, time);
  } finally {
   GUI.matrix = matrix;
   GUI.color = previous;
  }
 }

 static void DrawEffects(Rect image, Scene scene, float time) {
  Vector2 Point(float x, float y) => new Vector2(image.x + image.width * x, image.y + image.height * y);
  void Light(float x, float y, float size, Color color, float opacity) {
   if (opacity <= 0f) return;
   Vector2 point = Point(x, y);
   float radius = image.height * size;
   var tint = new Color(color.r, color.g, color.b, opacity);
   Widgets.DrawBoxSolid(new Rect(point.x - radius, point.y - radius * 0.24f, radius * 2f, radius * 0.48f), tint);
   Widgets.DrawBoxSolid(new Rect(point.x - radius * 0.24f, point.y - radius, radius * 0.48f, radius * 2f), tint);
  }

  float phase = Mathf.Repeat(time * 0.78f, 1f);
  switch (scene) {
   case Scene.Signal:
    for (int i = 0; i < 3; i++) {
     float wave = Mathf.Repeat(phase + i / 3f, 1f);
     Light(0.24f - wave * 0.17f, 0.24f - wave * 0.18f, 0.015f + wave * 0.018f, Cyan, (1f - wave) * 0.84f);
    }
    break;
   case Scene.World:
    float orbit = time * 2.1f;
    Light(0.57f + Mathf.Cos(orbit) * 0.16f, 0.68f + Mathf.Sin(orbit) * 0.10f, 0.031f, Cyan, 0.88f);
    break;
   case Scene.Save:
    Light(Mathf.Lerp(0.40f, 0.57f, phase), Mathf.Lerp(0.69f, 0.78f, phase), 0.028f, Amber, Mathf.Sin(phase * Mathf.PI));
    Light(0.57f, 0.78f, 0.018f, Cyan, phase * phase);
    break;
   case Scene.Transfer:
    for (int i = 0; i < 3; i++) {
     float packet = Mathf.Repeat(phase + i / 3f, 1f);
     Light(Mathf.Lerp(0.65f, 0.84f, packet), Mathf.Lerp(0.62f, 0.41f, packet), 0.026f - i * 0.004f, Cyan, Mathf.Sin(packet * Mathf.PI));
    }
    break;
   case Scene.Restore:
    for (int i = 0; i < 3; i++) {
     float rise = Mathf.Repeat(phase + i / 3f, 1f);
     Light(0.56f + (i - 1) * rise * 0.13f, Mathf.Lerp(0.70f, 0.39f, rise), 0.027f, Amber, Mathf.Sin(rise * Mathf.PI));
    }
    break;
   case Scene.Workshop:
    float spark = Mathf.Repeat(time * 1.5f, 1f);
    Light(0.67f + spark * 0.13f, 0.60f - spark * 0.13f, 0.036f, Amber, (1f - spark) * (1f - spark));
    Light(0.66f - spark * 0.10f, 0.61f - spark * 0.09f, 0.022f, Cyan, (1f - spark) * (1f - spark));
    break;
   case Scene.Resync:
    float converge = Mathf.Min(1f, phase * 1.4f);
    Light(Mathf.Lerp(0.25f, 0.54f, converge), 0.67f, 0.025f, Cyan, 1f - converge);
    Light(Mathf.Lerp(0.78f, 0.54f, converge), 0.67f, 0.025f, Amber, 1f - converge);
    Light(0.54f, 0.67f, 0.042f, Cyan, Mathf.Sin(Mathf.PI * Mathf.Clamp01((phase - 0.65f) / 0.35f)));
    break;
  }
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
