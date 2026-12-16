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
 internal static readonly Color Back = Hex(0x14, 0x17, 0x1a), Panel = Hex(0x1b, 0x1f, 0x23), Head = Hex(0x10, 0x13, 0x15),
  Card = Hex(0x22, 0x27, 0x2c), Button = Hex(0x26, 0x2c, 0x31), Hover = Hex(0x31, 0x39, 0x40),
  Amber = Hex(0xe6, 0xb4, 0x5c), OnAmber = Hex(0x1c, 0x14, 0x06), Text = Hex(0xee, 0xea, 0xe2), Muted = Hex(0x8d, 0x8b, 0x84),
  Red = Hex(0xd9, 0x68, 0x5c);
 static Color Hex(int r, int g, int b) => new Color(r / 255f, g / 255f, b / 255f);

 /// <summary>True while the mod window draws: the game's own buttons on it take the flat look.</summary>
 internal static bool Skinned;

 /// <summary>A filled box. Square corners, as everything in the game.</summary>
 internal static void Fill(Rect r, Color color) => Widgets.DrawBoxSolid(r, color);

 /// <summary>A flat button; "on" paints it amber (the main action or a chosen filter).</summary>
 internal static bool Flat(Rect r, string label, bool on = false, bool enabled = true, Color? ink = null) {
  bool over = enabled && Mouse.IsOver(r);
  Fill(r, on ? over ? Color.Lerp(Amber, Color.white, 0.12f) : Amber : over ? Hover : Button);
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

 [HarmonyPatch(typeof(Widgets), "ButtonTextWorker")]
 static class Buttons {
  static void Prefix(Rect rect, string label, ref bool drawBackground, ref Color textColor, ref TextAnchor? overrideTextAnchor) {
   if (!Skinned || !drawBackground) return;
   bool main = label == "SaveModChanges".Translate().ToString(), over = Mouse.IsOver(rect);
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
