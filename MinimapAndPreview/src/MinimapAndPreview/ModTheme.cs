using UnityEngine;
using Verse;

namespace MinimapPreview {
/// <summary>The colours and shapes of the minimap's tactical theme.</summary>
internal static class ModTheme {
 internal static readonly Color Back = Hex(0x14, 0x17, 0x1a), Card = Hex(0x22, 0x27, 0x2c), Hover = Hex(0x31, 0x39, 0x40),
  Amber = Hex(0xe6, 0xb4, 0x5c), OnAmber = Hex(0x1c, 0x14, 0x06), Text = Hex(0xee, 0xea, 0xe2), Muted = Hex(0x8d, 0x8b, 0x84),
  Red = Hex(0xd9, 0x68, 0x5c);
 static Color Hex(int r, int g, int b) => new Color(r / 255f, g / 255f, b / 255f);

 static Texture2D? disc;

 /// <summary>A white antialiased circle: its quarters are the corners of every rounded box.</summary>
 static Texture2D Disc {
  get {
   if (disc != null) return disc;
   const int size = 64;
   disc = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
   var pixels = new Color32[size * size];
   for (int y = 0; y < size; y++)
    for (int x = 0; x < size; x++) {
     float dx = x + 0.5f - size / 2f, dy = y + 0.5f - size / 2f;
     pixels[y * size + x] = new Color32(255, 255, 255, (byte)(255f * Mathf.Clamp01(size / 2f - Mathf.Sqrt(dx * dx + dy * dy))));
    }
   disc.SetPixels32(pixels);
   disc.Apply();
   return disc;
  }
 }

 /// <summary>A filled box with rounded corners, whatever design the mod window has.</summary>
 internal static void Rounded(Rect r, Color color, float radius = 6f) {
  radius = Mathf.Floor(Mathf.Min(radius, Mathf.Min(r.width, r.height) / 2f));
  if (radius < 1f) { Widgets.DrawBoxSolid(r, color); return; }
  if (color.a >= 0.99f) {
   // Whole discs under two crossing bands: pieces that only touch leave hairline seams on the screen.
   if (Event.current.type == EventType.Repaint) {
    var tint = GUI.color; GUI.color = color;
    foreach (float x in new[] { r.x, r.xMax - 2f * radius })
     foreach (float y in new[] { r.y, r.yMax - 2f * radius }) GUI.DrawTexture(new Rect(x, y, 2f * radius, 2f * radius), Disc);
    GUI.color = tint;
   }
   Widgets.DrawBoxSolid(new Rect(r.x + radius, r.y, r.width - 2f * radius, r.height), color);
   Widgets.DrawBoxSolid(new Rect(r.x, r.y + radius, r.width, r.height - 2f * radius), color);
   return;
  }
  Widgets.DrawBoxSolid(new Rect(r.x + radius, r.y, r.width - 2f * radius, r.height), color);
  Widgets.DrawBoxSolid(new Rect(r.x, r.y + radius, radius, r.height - 2f * radius), color);
  Widgets.DrawBoxSolid(new Rect(r.xMax - radius, r.y + radius, radius, r.height - 2f * radius), color);
  if (Event.current.type != EventType.Repaint) return;
  var old = GUI.color; GUI.color = color;
  GUI.DrawTextureWithTexCoords(new Rect(r.x, r.y, radius, radius), Disc, new Rect(0f, 0.5f, 0.5f, 0.5f));
  GUI.DrawTextureWithTexCoords(new Rect(r.xMax - radius, r.y, radius, radius), Disc, new Rect(0.5f, 0.5f, 0.5f, 0.5f));
  GUI.DrawTextureWithTexCoords(new Rect(r.x, r.yMax - radius, radius, radius), Disc, new Rect(0f, 0f, 0.5f, 0.5f));
  GUI.DrawTextureWithTexCoords(new Rect(r.xMax - radius, r.yMax - radius, radius, radius), Disc, new Rect(0.5f, 0f, 0.5f, 0.5f));
  GUI.color = old;
 }

 /// <summary>The classic design's button: the game's own; switched on, it looks like the co-op window's chosen tab.
 /// The bright amber one is kept for main actions.</summary>
 internal static bool ClassicButton(Rect r, string label, bool on, bool enabled = true, Color? ink = null) {
  var anchor = Verse.Text.Anchor; var color = GUI.color; bool wrap = Verse.Text.WordWrap; var font = Verse.Text.Font;
  Verse.Text.Font = GameFont.Small;
  if (Verse.Text.CalcSize(label).x > r.width - 10f) Verse.Text.Font = GameFont.Tiny;
  Verse.Text.WordWrap = false;
  bool pressed;
  if (on) {
   bool over = enabled && Mouse.IsOver(r);
   var accent = Ui.Accent;
   Widgets.DrawBoxSolid(r, new Color(accent.r, accent.g, accent.b, over ? 0.24f : 0.16f));
   Widgets.DrawBoxSolid(new Rect(r.x, r.yMax - 3f, r.width, 3f), accent);
   GUI.color = Color.white;
   Verse.Text.Anchor = TextAnchor.MiddleCenter;
   Widgets.Label(r, label.Truncate(r.width - 8f));
   pressed = enabled && Widgets.ButtonInvisible(r);
  } else {
   GUI.color = enabled ? ink ?? Color.white : Ui.Subtle;
   pressed = Widgets.ButtonText(r, label.Truncate(r.width - 8f), active: enabled) && enabled;
  }
  Verse.Text.Anchor = anchor; GUI.color = color; Verse.Text.WordWrap = wrap; Verse.Text.Font = font;
  if (pressed) Ui.Click();
  return pressed;
 }

}
}
