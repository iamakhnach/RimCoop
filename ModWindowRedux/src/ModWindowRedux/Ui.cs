using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace ModWindowRedux {
/// <summary>Texts (Languages/*/Keyed, key "ModWindow.&lt;name&gt;") and the few buttons of the window's own design.</summary>
internal static class Ui {
 internal static readonly Color Subtle = new Color(0.62f, 0.62f, 0.62f);
 internal static readonly Color Good = new Color(0.55f, 0.85f, 0.5f);
 internal static readonly Color Bad = new Color(0.95f, 0.45f, 0.4f);
 internal static readonly Color Accent = new Color(0.85f, 0.75f, 0.55f);
 static readonly Color CardFill = new Color(1f, 1f, 1f, 0.035f), CardEdge = new Color(1f, 1f, 1f, 0.11f);

 internal static string T(string key) => ("ModWindow." + key).Translate();
 internal static string T(string key, NamedArgument a) => ("ModWindow." + key).Translate(a);
 internal static string T(string key, NamedArgument a, NamedArgument b) => ("ModWindow." + key).Translate(a, b);
 internal static string T(string key, NamedArgument a, NamedArgument b, NamedArgument c) => ("ModWindow." + key).Translate(a, b, c);

 /// <summary>A card: a faint panel with a thin frame.</summary>
 internal static void Panel(Rect r) {
  Widgets.DrawBoxSolid(r, CardFill);
  GUI.color = CardEdge;
  Widgets.DrawBox(r);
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

 internal static void Click() => SoundDefOf.Click.PlayOneShotOnCamera();
}
}
