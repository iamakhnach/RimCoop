using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using Verse;

namespace ModWindowRedux {
/// <summary>
/// The preview pictures of the mod rows. The game keeps every picture it has loaded, so hundreds of rows would load
/// hundreds of files at once: here one file is read per frame, and only the latest used pictures are kept.
/// </summary>
internal static class ModThumbnails {
 const int Kept = 96;
 static readonly Dictionary<ModMetaData, Texture2D?> pictures = new Dictionary<ModMetaData, Texture2D?>();
 static readonly LinkedList<ModMetaData> used = new LinkedList<ModMetaData>();
 static int loadedFrame = -1;

 static Texture2D? Get(ModMetaData mod) {
  if (pictures.TryGetValue(mod, out var picture)) {
   if (used.Last?.Value != mod) { used.Remove(mod); used.AddLast(mod); }
   return picture;
  }
  if (Event.current.type != EventType.Repaint || loadedFrame == Time.frameCount) return null;
  loadedFrame = Time.frameCount;
  try {
   string path = mod.PreviewImagePath;
   if (File.Exists(path)) {
    picture = new Texture2D(2, 2);
    if (!picture.LoadImage(File.ReadAllBytes(path))) { UnityEngine.Object.Destroy(picture); picture = null; }
   }
  } catch (Exception e) { Log.Warning("[Mod Window Redux] Preview of " + mod.Name + " could not be read: " + e.Message); }
  pictures[mod] = picture;
  used.AddLast(mod);
  while (used.Count > Kept) {
   var old = used.First!.Value;
   used.RemoveFirst();
   if (pictures.TryGetValue(old, out var gone) && gone != null) UnityEngine.Object.Destroy(gone);
   pictures.Remove(old);
  }
  return picture;
 }

 /// <summary>The small picture of a row; a large one while the mouse is on it.</summary>
 internal static void Draw(Rect r, ModMetaData mod) {
  Widgets.DrawBoxSolid(r, new Color(0f, 0f, 0f, 0.35f));
  var picture = Get(mod);
  if (picture == null) return;
  GUI.DrawTexture(r, picture, ScaleMode.ScaleToFit);
  if (!Mouse.IsOver(r)) return;
  const float width = 440f;
  float height = Mathf.Min(440f, width * picture.height / Mathf.Max(1, picture.width));
  var mouse = UI.MousePositionOnUIInverted;
  var box = new Rect(mouse.x + 24f, Mathf.Clamp(mouse.y - height / 2f, 4f, UI.screenHeight - height - 4f), width, height);
  if (box.xMax > UI.screenWidth - 4f) box.x = mouse.x - width - 24f;
  Find.WindowStack.ImmediateWindow(0x52434D54, box, WindowLayer.Super, () => GUI.DrawTexture(new Rect(0f, 0f, width, height), picture, ScaleMode.ScaleToFit), false);
 }

 internal static void Clear() {
  foreach (var picture in pictures.Values) if (picture != null) UnityEngine.Object.Destroy(picture);
  pictures.Clear(); used.Clear();
 }
}
}
