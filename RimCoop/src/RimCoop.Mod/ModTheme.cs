using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// The look of the mod window: flat near-black panels without frames, a header band over each list, mods as cards
/// with a status stripe, and RimCoop's amber for the one main action.
/// </summary>
internal static class ModTheme {
 static readonly Color back = Hex(0x14, 0x17, 0x1a), panel = Hex(0x1b, 0x1f, 0x23), head = Hex(0x10, 0x13, 0x15),
  card = Hex(0x22, 0x27, 0x2c), button = Hex(0x26, 0x2c, 0x31), hover = Hex(0x31, 0x39, 0x40),
  amber = Hex(0xe6, 0xb4, 0x5c), onAmber = Hex(0x1c, 0x14, 0x06), text = Hex(0xee, 0xea, 0xe2), muted = Hex(0x8d, 0x8b, 0x84),
  red = Hex(0xd9, 0x68, 0x5c);
 // The colours of the co-op window, for the mod window in its classic design.
 static readonly Color plainBack = Hex(0x15, 0x19, 0x1d), plainPanel = Hex(0x1d, 0x20, 0x23), plainCard = Hex(0x22, 0x25, 0x28),
  plainHover = Hex(0x38, 0x3b, 0x3e), edge = new Color(1f, 1f, 1f, 0.11f);

 /// <summary>True while the mod window draws in the classic design. Elsewhere the colours stay RimCoop's own.</summary>
 static bool Classic => Skinned && RimCoopSettings.Current.modOurClassic;

 internal static Color Back => Classic ? plainBack : back;
 internal static Color Panel => Classic ? plainPanel : panel;
 internal static Color Head => Classic ? plainPanel : head;
 internal static Color Card => Classic ? plainCard : card;
 internal static Color Button => Classic ? plainCard : button;
 internal static Color Hover => Classic ? plainHover : hover;
 internal static Color Amber => Classic ? CoopUi.Accent : amber;
 internal static Color OnAmber => Classic ? Color.white : onAmber;
 internal static Color Text => Classic ? Color.white : text;
 internal static Color Muted => Classic ? CoopUi.Subtle : muted;
 internal static Color Red => Classic ? CoopUi.Bad : red;
 static Color Hex(int r, int g, int b) => new Color(r / 255f, g / 255f, b / 255f);

 /// <summary>True while the mod window draws: the game's own buttons on it take the flat look.</summary>
 internal static bool Skinned;

 /// <summary>Whether the window has rounded corners (a choice in the settings); square otherwise.</summary>
 internal static bool Round => RimCoopSettings.Current.modRound;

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

 /// <summary>A filled circle with a dark rim, readable on snow and on rock alike.</summary>
 internal static void Dot(Vector2 center, float size, Color color) {
  var before = GUI.color;
  GUI.color = new Color(0f, 0f, 0f, 0.85f * color.a);
  GUI.DrawTexture(new Rect(center.x - size / 2f - 1.5f, center.y - size / 2f - 1.5f, size + 3f, size + 3f), Disc);
  GUI.color = color;
  GUI.DrawTexture(new Rect(center.x - size / 2f, center.y - size / 2f, size, size), Disc);
  GUI.color = before;
 }

 /// <summary>A filled box: with the corners rounded to the radius when the rounded design is chosen, else square.</summary>
 internal static void Fill(Rect r, Color color, float radius = 6f) {
  if (Classic) {
   // The classic design frames its cards with a thin line.
   Widgets.DrawBoxSolid(r, color);
   var tint = GUI.color; GUI.color = edge; Widgets.DrawBox(r); GUI.color = tint;
  } else if (Round) Rounded(r, color, radius); else Widgets.DrawBoxSolid(r, color);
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
   var accent = CoopUi.Accent;
   Widgets.DrawBoxSolid(r, new Color(accent.r, accent.g, accent.b, over ? 0.24f : 0.16f));
   Widgets.DrawBoxSolid(new Rect(r.x, r.yMax - 3f, r.width, 3f), accent);
   GUI.color = Color.white;
   Verse.Text.Anchor = TextAnchor.MiddleCenter;
   Widgets.Label(r, label.Truncate(r.width - 8f));
   pressed = enabled && Widgets.ButtonInvisible(r);
  } else {
   GUI.color = enabled ? ink ?? Color.white : CoopUi.Subtle;
   pressed = Widgets.ButtonText(r, label.Truncate(r.width - 8f), active: enabled) && enabled;
  }
  Verse.Text.Anchor = anchor; GUI.color = color; Verse.Text.WordWrap = wrap; Verse.Text.Font = font;
  if (pressed) CoopUi.Click();
  return pressed;
 }

 /// <summary>A flat button; "on" paints it amber (the main action or a chosen filter).</summary>
 internal static bool Flat(Rect r, string label, bool on = false, bool enabled = true, Color? ink = null, float radius = 6f) {
  if (Classic) return ClassicButton(r, label, on, enabled, ink);
  bool over = enabled && Mouse.IsOver(r);
  Fill(r, on ? over ? Color.Lerp(Amber, Color.white, 0.12f) : Amber : over ? Hover : Button, radius);
  var anchor = Verse.Text.Anchor; var color = GUI.color; bool wrap = Verse.Text.WordWrap; var font = Verse.Text.Font;
  Verse.Text.Font = GameFont.Small;
  if (Verse.Text.CalcSize(label).x > r.width - 10f) Verse.Text.Font = GameFont.Tiny;
  Verse.Text.Anchor = TextAnchor.MiddleCenter; Verse.Text.WordWrap = false;
  GUI.color = on ? OnAmber : enabled ? ink ?? Text : new Color(Muted.r, Muted.g, Muted.b, 0.6f);
  Widgets.Label(r, label.Truncate(r.width - 8f));
  Verse.Text.Anchor = anchor; GUI.color = color; Verse.Text.WordWrap = wrap; Verse.Text.Font = font;
  if (!enabled || !Widgets.ButtonInvisible(r)) return false;
  CoopUi.Click();
  return true;
 }

 /// <summary>A button that has to be found at a glance without looking like the main action or a switch that is on:
 /// an amber frame and amber words on a faintly tinted face, in every design of RimCoop's window.</summary>
 internal static bool Framed(Rect r, string label) {
  bool over = Mouse.IsOver(r);
  var face = Color.Lerp(Button, Amber, over ? 0.30f : 0.14f);
  var color = GUI.color;
  if (!Classic && Round) { Rounded(r, Amber); Rounded(r.ContractedBy(2f), face, 4f); }
  else { Widgets.DrawBoxSolid(r, face); GUI.color = Amber; Widgets.DrawBox(r, 2); }
  var anchor = Verse.Text.Anchor; bool wrap = Verse.Text.WordWrap; var font = Verse.Text.Font;
  Verse.Text.Font = GameFont.Small; Verse.Text.Anchor = TextAnchor.MiddleCenter; Verse.Text.WordWrap = false;
  GUI.color = Amber;
  Widgets.Label(r, label);
  Verse.Text.Anchor = anchor; GUI.color = color; Verse.Text.WordWrap = wrap; Verse.Text.Font = font;
  if (!Widgets.ButtonInvisible(r)) return false;
  CoopUi.Click();
  return true;
 }

 [HarmonyPatch(typeof(Widgets), "ButtonTextWorker")]
 static class Buttons {
  static void Prefix(Rect rect, string label, ref bool drawBackground, ref Color textColor, ref TextAnchor? overrideTextAnchor) {
   if (!Skinned || !drawBackground) return;
   bool main = label == "SaveModChanges".Translate().ToString(), over = Mouse.IsOver(rect);
   if (Classic) {
    // The classic design keeps the game's buttons, and gives the main one the co-op window's amber.
    if (!main) return;
    Widgets.DrawBoxSolid(rect, over ? new Color(0.68f, 0.51f, 0.24f) : new Color(0.55f, 0.40f, 0.18f));
    var tint = GUI.color; GUI.color = new Color(0.93f, 0.80f, 0.52f, over ? 1f : 0.7f); Widgets.DrawBox(rect); GUI.color = tint;
    textColor = Color.white; overrideTextAnchor = TextAnchor.MiddleCenter; drawBackground = false;
    return;
   }
   Fill(rect, main ? over ? Color.Lerp(Amber, Color.white, 0.12f) : Amber : over ? Hover : Button);
   textColor = main ? OnAmber : Text;
   overrideTextAnchor = TextAnchor.MiddleCenter;
   drawBackground = false;
  }
 }

 /// <summary>Whatever happens while the page draws, other windows keep the game's buttons.</summary>
 [HarmonyPatch(typeof(Page_ModsConfig), nameof(Page_ModsConfig.DoWindowContents))]
 static class Off {
  static void Finalizer() => Skinned = false;
 }
}
}
