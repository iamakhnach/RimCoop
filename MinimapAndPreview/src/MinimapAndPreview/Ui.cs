using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace MinimapPreview {
/// <summary>Drawing helpers for the mod's windows. Every text comes from Languages/*/Keyed (key "MMP.&lt;name&gt;").</summary>
internal static class Ui {
 internal static readonly Color Subtle = new Color(0.62f, 0.62f, 0.62f);
 internal static readonly Color Good = new Color(0.55f, 0.85f, 0.5f);
 internal static readonly Color Warn = new Color(0.95f, 0.8f, 0.35f);
 internal static readonly Color Bad = new Color(0.95f, 0.45f, 0.4f);
 internal static readonly Color Accent = new Color(0.85f, 0.75f, 0.55f);

 internal static string T(string key) => ("MMP." + key).Translate();
 internal static string T(string key, NamedArgument a) => ("MMP." + key).Translate(a);
 internal static string T(string key, NamedArgument a, NamedArgument b) => ("MMP." + key).Translate(a, b);

 static readonly Color CardFill = new Color(1f, 1f, 1f, 0.035f), CardEdge = new Color(1f, 1f, 1f, 0.11f);
 internal const float CardPad = 12f, CardHead = 30f;

 /// <summary>A card: a faint panel with a thin frame.</summary>
 internal static void Panel(Rect r) {
  Widgets.DrawBoxSolid(r, CardFill);
  GUI.color = CardEdge;
  Widgets.DrawBox(r);
  GUI.color = Color.white;
 }

 /// <summary>The title line of a card whose top left corner is that of <paramref name="r"/>.</summary>
 internal static void CardTitle(Rect r, string header) {
  Text.Font = GameFont.Small;
  GUI.color = Accent;
  Widgets.Label(new Rect(r.x + CardPad, r.y + 6f, r.width - 2f * CardPad, 24f), header.Truncate(r.width - 2f * CardPad));
  GUI.color = CardEdge;
  Widgets.DrawLineHorizontal(r.x + CardPad, r.y + CardHead - 1f, r.width - 2f * CardPad);
  GUI.color = Color.white;
 }

 /// <summary>The window's main action: a warm filled button that is easy to find.</summary>
 internal static bool PrimaryButton(Rect r, string label, bool enabled = true) {
  bool over = enabled && Mouse.IsOver(r);
  Widgets.DrawBoxSolid(r, !enabled ? new Color(1f, 1f, 1f, 0.06f) : over ? new Color(0.68f, 0.51f, 0.24f) : new Color(0.55f, 0.40f, 0.18f));
  GUI.color = enabled ? new Color(0.93f, 0.80f, 0.52f, over ? 1f : 0.7f) : CardEdge;
  Widgets.DrawBox(r);
  GUI.color = enabled ? Color.white : Subtle;
  Text.Font = r.height < 34f ? GameFont.Small : GameFont.Medium;
  if (Text.CalcSize(label).x > r.width - 12f) Text.Font = GameFont.Small;
  Text.Anchor = TextAnchor.MiddleCenter;
  Widgets.Label(r, label);
  Text.Anchor = TextAnchor.UpperLeft;
  Text.Font = GameFont.Small;
  GUI.color = Color.white;
  if (!enabled) return false;
  MouseoverSounds.DoRegion(r);
  if (!Widgets.ButtonInvisible(r)) return false;
  Click();
  return true;
 }

 /// <summary>A plain button of the same shape as <see cref="PrimaryButton"/>, for the actions beside it.</summary>
 internal static bool SecondaryButton(Rect r, string label, bool enabled = true) {
  bool over = enabled && Mouse.IsOver(r);
  Widgets.DrawBoxSolid(r, over ? new Color(1f, 1f, 1f, 0.11f) : CardFill);
  GUI.color = over ? new Color(Accent.r, Accent.g, Accent.b, 0.8f) : CardEdge;
  Widgets.DrawBox(r);
  GUI.color = enabled ? Color.white : new Color(Subtle.r, Subtle.g, Subtle.b, 0.6f);
  Text.Anchor = TextAnchor.MiddleCenter;
  Widgets.Label(r, label);
  Text.Anchor = TextAnchor.UpperLeft;
  GUI.color = Color.white;
  if (!enabled) return false;
  MouseoverSounds.DoRegion(r);
  if (!Widgets.ButtonInvisible(r)) return false;
  Click();
  return true;
 }

 /// <summary>A button that ends something: red-tinted, so it is not pressed by habit.</summary>
 internal static bool DangerButton(Rect r, string label) {
  Widgets.DrawBoxSolid(r, new Color(Bad.r, Bad.g, Bad.b, Mouse.IsOver(r) ? 0.34f : 0.2f));
  var color = GUI.color;
  GUI.color = new Color(Bad.r, Bad.g, Bad.b, 0.8f);
  Widgets.DrawBox(r);
  GUI.color = color;
  var anchor = Text.Anchor;
  Text.Anchor = TextAnchor.MiddleCenter;
  Widgets.Label(r, label);
  Text.Anchor = anchor;
  MouseoverSounds.DoRegion(r);
  if (!Widgets.ButtonInvisible(r)) return false;
  Click();
  return true;
 }

 /// <summary>Equal-width tabs with the chosen one underlined; returns the index clicked, or -1.</summary>
 internal static int Tabs(Rect r, string[] labels, int chosen) {
  int clicked = -1;
  float w = r.width / labels.Length;
  Text.Anchor = TextAnchor.MiddleCenter;
  for (int i = 0; i < labels.Length; i++) {
   var tab = new Rect(r.x + w * i, r.y, w - (i == labels.Length - 1 ? 0f : 4f), r.height);
   bool on = i == chosen;
   Widgets.DrawBoxSolid(tab, on ? new Color(0.85f, 0.75f, 0.55f, 0.16f) : Mouse.IsOver(tab) ? new Color(1f, 1f, 1f, 0.07f) : CardFill);
   Widgets.DrawBoxSolid(new Rect(tab.x, tab.yMax - 3f, tab.width, 3f), on ? Accent : CardEdge);
   GUI.color = on ? Color.white : Subtle;
   Widgets.Label(tab, labels[i]);
   GUI.color = Color.white;
   MouseoverSounds.DoRegion(tab);
   if (Widgets.ButtonInvisible(tab) && !on) { clicked = i; Click(); }
  }
  Text.Anchor = TextAnchor.UpperLeft;
  return clicked;
 }

 /// <summary>Grey explanatory text; returns its height.</summary>
 internal static float Hint(Rect r, string text) {
  GUI.color = Subtle;
  float h = Text.CalcHeight(text, r.width);
  Widgets.Label(new Rect(r.x, r.y, r.width, h), text);
  GUI.color = Color.white;
  return h;
 }

 internal static void Click() => SoundDefOf.Click.PlayOneShotOnCamera();
}
}
