using System;
using System.Collections.Generic;
using System.Linq;
using RimCoop.Core;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// The minimap's second theme, "Tactical": a rounded near-black panel in the mod window's colours, flat buttons, the figures in one
/// low line, and the players as chips in two columns. It shows and does the same as the classic one in less height.
/// </summary>
internal static partial class MiniMap {
 internal const int Classic = 0, TacticalTheme = 1;
 internal static readonly string[] Themes = { "Classic", "Tactical" };
 internal static bool Tactical => Settings.miniMapTheme == TacticalTheme;

 // The colours of the mod window.
 static readonly Color Slate = ModTheme.Back, SlateEdge = ModTheme.Hover, SlateCard = ModTheme.Card, SlateHover = ModTheme.Hover,
  Highlight = ModTheme.Amber, OnHighlight = ModTheme.OnAmber, Ink = ModTheme.Text, Mist = ModTheme.Muted, Alarm = ModTheme.Red;

 const float SlateHeader = 34f, SlateLine = 26f, SlateChip = 26f, SlateGap = 6f;

 // Room under the list for the resize corner, so it does not sit on a player's chip.
 static float BottomPad => Tactical ? 22f : Pad;

 static float Gap => Tactical ? SlateGap : Space;
 static float StatsHeight => Tactical ? SlateLine : Tiles;
 static float ToolsHeight => Tactical ? 28f : Bar;

 // Two columns only where "Name (2) (you)" still fits next to its dot.
 static int ChipColumns(float side, int players) => players > 1 && side >= 300f ? 2 : 1;

 static float PlayersHeight(float side, int players) {
  if (!Tactical) return CoopUi.CardHead + 4f + players * Chip + 6f;
  int columns = ChipColumns(side, players);
  return (players + columns - 1) / columns * (SlateChip + 4f) - 4f;
 }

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
  CoopUi.Click();
  return true;
 }

 /// <summary>The same button for RimCoop's other windows in the RimCoop style.</summary>
 internal static bool ThemeButton(Rect r, string label, bool on) => FlatButton(r, label, on ? Look.On : Look.Plain);

 /// <summary>The chat's button, in the look of the minimap it stands under; lit while something is unread.</summary>
 internal static bool ChatButton(Rect r, string label, bool unread) {
  if (!Tactical) return CoopUi.PrimaryButton(r, label);
  ModTheme.Rounded(r, ModTheme.Back, 5f);
  return FlatButton(r, label, unread ? Look.On : Look.Plain);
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

 /// <summary>A player's chip: their colour, the name, and a dot for what they are doing (in words in the tip).</summary>
 static void SlatePlayer(Rect r, RosterEntry player, Color color, string state, Color tint, bool followed, bool away, string? tip) {
  if (followed) ModTheme.Rounded(r.ExpandedBy(1f), Highlight, 6f);
  ModTheme.Rounded(r, tip != null && Mouse.IsOver(r) ? SlateHover : SlateCard, 5f);
  GUI.color = color;
  GUI.DrawTexture(new Rect(r.x + 8f, r.center.y - 5f, 10f, 10f), Circle(false));
  GUI.color = tint;
  GUI.DrawTexture(new Rect(r.xMax - 13f, r.center.y - 3f, 6f, 6f), Circle(false));
  Text.Font = GameFont.Small;
  Text.Anchor = TextAnchor.MiddleLeft;
  bool wrap = Text.WordWrap;
  Text.WordWrap = false;
  GUI.color = away ? Mist : Ink;
  float width = r.width - 42f;
  Widgets.Label(new Rect(r.x + 24f, r.y, width, r.height), (player.Name + (player.You ? " " + CoopUi.T("You") : "")).Truncate(width));
  GUI.color = Color.white;
  Text.WordWrap = wrap;
  Text.Anchor = TextAnchor.UpperLeft;
  TooltipHandler.TipRegion(r, player.Name + ": " + state + (tip == null ? "" : "\n" + tip));
 }

 /// <summary>Where a player's line goes in the list, in either theme.</summary>
 static Rect PlayerRow(Rect r, int i, int players) {
  if (!Tactical) return new Rect(r.x, r.y + i * Chip, r.width, Chip - 3f);
  int columns = ChipColumns(r.width, players);
  float w = (r.width - (columns - 1) * 4f) / columns;
  return new Rect(r.x + i % columns * (w + 4f), r.y + i / columns * (SlateChip + 4f), w, SlateChip);
 }
}
}
