using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace MinimapPreview {
/// <summary>
/// The minimap's second theme, "Tactical": a rounded near-black panel in the mod window's colours, flat buttons, the figures in one
/// low line. It shows and does the same as the classic one in less height.
/// </summary>
internal static partial class MiniMap {
 internal const int Classic = 0, TacticalTheme = 1;
 internal static readonly string[] Themes = { "Classic", "Tactical" };
 internal static bool Tactical => Settings.miniMapTheme == TacticalTheme;

 // The colours of the mod window.
 static readonly Color Slate = ModTheme.Back, SlateEdge = ModTheme.Hover, SlateCard = ModTheme.Card, SlateHover = ModTheme.Hover,
  Highlight = ModTheme.Amber, OnHighlight = ModTheme.OnAmber, Ink = ModTheme.Text, Mist = ModTheme.Muted, Alarm = ModTheme.Red;

 const float SlateHeader = 34f, SlateLine = 26f, SlateGap = 6f;

 // Room under the list for the resize corner.
 static float BottomPad => Tactical ? 22f : Pad;

 static float Gap => Tactical ? SlateGap : Space;
 static float StatsHeight => Tactical ? SlateLine : Tiles;
 static float ToolsHeight => Tactical ? 28f : Bar;

 static void SlateBackground(Rect r) {
  float a = Mathf.Clamp(Settings.mmPanelAlpha, 0.2f, 1f);
  ModTheme.Rounded(r.ExpandedBy(1f), new Color(SlateEdge.r, SlateEdge.g, SlateEdge.b, a), 11f);
  ModTheme.Rounded(r, new Color(Slate.r, Slate.g, Slate.b, a), 10f);
 }

 /// <summary>What a flat button says: an ordinary one, one that is switched on, or a warning.</summary>
 enum Look { Plain, On, Alarm }

 static bool FlatButton(Rect r, string label, Look look, bool bare = false) {
  bool over = Mouse.IsOver(r);
  if (look == Look.On) ModTheme.Rounded(r, over ? Color.Lerp(Highlight, Color.white, 0.15f) : Highlight, 5f);
  else if (look == Look.Alarm) ModTheme.Rounded(r, new Color(Alarm.r, Alarm.g, Alarm.b, over ? 0.45f : 0.28f), 5f);
  else if (over || !bare) ModTheme.Rounded(r, over ? SlateHover : SlateCard, 5f);
  Text.Font = GameFont.Small;
  if (Text.CalcSize(label).x > r.width - 6f) Text.Font = GameFont.Tiny;
  Text.Anchor = TextAnchor.MiddleCenter;
  bool wrap = Text.WordWrap;
  Text.WordWrap = false;
  GUI.color = look == Look.On ? OnHighlight : bare && !over ? Mist : Ink;
  Widgets.Label(r, label);
  GUI.color = Color.white;
  Text.WordWrap = wrap;
  Text.Anchor = TextAnchor.UpperLeft;
  Text.Font = GameFont.Small;
  if (!Widgets.ButtonInvisible(r)) return false;
  Ui.Click();
  return true;
 }

 /// <summary>Corner brackets around the picture, red and pulsing while enemies are in sight.</summary>
 static void Brackets(Rect r) {
  Color color = Highlight;
  if (enemyCount > 0) { color = Alarm; color.a = 0.45f + 0.55f * Mathf.PingPong(Time.realtimeSinceStartup * 1.6f, 1f); }
  GUI.color = SlateEdge;
  Widgets.DrawBox(r.ExpandedBy(1f));
  GUI.color = Color.white;
  const float arm = 16f, thick = 2f;
  var o = r.ExpandedBy(2f);
  foreach (float x in new[] { o.x, o.xMax - arm })
   foreach (float y in new[] { o.y, o.yMax - thick }) Widgets.DrawBoxSolid(new Rect(x, y, arm, thick), color);
  foreach (float x in new[] { o.x, o.xMax - thick })
   foreach (float y in new[] { o.y + thick, o.yMax - arm }) Widgets.DrawBoxSolid(new Rect(x, y, thick, arm - thick), color);
 }

 /// <summary>One figure of the low line: the map's own mark (or none), the number, and the word when there is no mark to tell.</summary>
 static bool Figure(Rect r, string label, string value, Color color, Texture2D? mark, string tip) {
  ModTheme.Rounded(r, Mouse.IsOver(r) ? SlateHover : SlateCard, 5f);
  Text.Font = GameFont.Small;
  float number = Text.CalcSize(value).x;
  Text.Font = GameFont.Tiny;
  float word = Text.CalcSize(label).x, icon = mark == null ? 0f : 14f, all = icon + number + 5f + word;
  bool fits = mark == null && all <= r.width - 8f;
  float x = r.x + (r.width - (fits ? all : icon + number)) / 2f;
  if (mark != null) {
   GUI.color = color;
   GUI.DrawTexture(new Rect(x, r.center.y - 5f, 10f, 10f), mark);
  }
  bool wrap = Text.WordWrap;
  Text.WordWrap = false;
  Text.Anchor = TextAnchor.MiddleLeft;
  Text.Font = GameFont.Small;
  GUI.color = color;
  Widgets.Label(new Rect(x + icon, r.y, number + 4f, r.height), value);
  if (fits) {
   Text.Font = GameFont.Tiny;
   GUI.color = Mist;
   Widgets.Label(new Rect(x + icon + number + 5f, r.y, word + 4f, r.height), label);
  }
  GUI.color = Color.white;
  Text.WordWrap = wrap;
  Text.Font = GameFont.Small;
  Text.Anchor = TextAnchor.UpperLeft;
  TooltipHandler.TipRegion(r, value + " " + label + "\n" + tip);
  var ev = Event.current;
  if (ev.type != EventType.MouseDown || ev.button != 0 || !Mouse.IsOver(r)) return false;
  ev.Use();
  return true;
 }
}
}
