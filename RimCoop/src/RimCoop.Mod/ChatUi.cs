using System;
using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// The look of every chat of the mod (lobby, setup bar, the in-game window and the lines over the map): messages
/// as bubbles with a stripe in the author's colour, the name once per run of messages, this player's own tinted.
/// </summary>
internal static class ChatUi {
 internal struct Message { public string Author, Text, Clock; public bool Mine; }

 static readonly Color[] Palette = {
  new Color(0.55f, 0.78f, 1f), new Color(0.62f, 0.88f, 0.55f), new Color(0.86f, 0.65f, 1f),
  new Color(1f, 0.66f, 0.55f), new Color(0.5f, 0.88f, 0.84f), new Color(1f, 0.74f, 0.88f),
 };

 /// <summary>The same colour for the same name on this computer.</summary>
 internal static Color ColorOf(string author, bool mine) {
  if (mine) return CoopUi.Accent;
  int sum = 0;
  foreach (char c in author) sum = (sum * 31 + c) & 0x7fffff;
  return Palette[sum % Palette.Length];
 }

 /// <summary>Set while a chat in the RimCoop style draws: rounded cards on a dark ground.</summary>
 internal static bool Firm;

 static void Ground(Rect r, Color color) { if (Firm) ModTheme.Rounded(r, color, 6f); else Widgets.DrawBoxSolid(r, color); }

 const float Stripe = 3f, PadX = 10f, PadY = 5f, Head = 20f, ClockW = 42f, Indent = 22f;

 static bool Starts(IList<Message> m, int i) => i == 0 || m[i - 1].Author != m[i].Author || m[i - 1].Mine != m[i].Mine;

 /// <summary>
 /// The history on a dark ground. It follows new messages only while it is at the bottom; otherwise a button
 /// takes it there. <paramref name="stamp"/> changes with every new message.
 /// </summary>
 internal static void History(Rect r, IList<Message> messages, ref Vector2 scroll, ref bool follow, ref string seen, string stamp) {
  var font = Text.Font; var anchor = Text.Anchor; var wrap = Text.WordWrap;
  Text.Font = GameFont.Small; Text.Anchor = TextAnchor.UpperLeft; Text.WordWrap = true;
  Ground(r, Firm ? ModTheme.Head : new Color(0f, 0f, 0f, 0.28f));
  var area = r.ContractedBy(5f);
  float width = area.width - 16f;
  var heights = new float[messages.Count];
  float total = 0f;
  for (int i = 0; i < messages.Count; i++) {
   heights[i] = Text.CalcHeight(messages[i].Text, width - Indent - Stripe - 2f * PadX - ClockW) + 2f * PadY + (Starts(messages, i) ? Head : 0f);
   total += heights[i] + (i == 0 ? 0f : Starts(messages, i) ? 9f : 2f);
  }
  float height = Math.Max(area.height, total), bottom = Math.Max(0f, height - area.height);
  if (follow) { scroll.y = bottom; seen = stamp; }
  Widgets.BeginScrollView(area, ref scroll, new Rect(0f, 0f, width, height));
  if (messages.Count == 0) {
   GUI.color = CoopUi.Subtle; Text.Anchor = TextAnchor.MiddleCenter;
   Widgets.Label(new Rect(0f, 0f, width, area.height), CoopUi.T("ChatEmpty"));
   GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft;
  }
  float y = height - total;
  for (int i = 0; i < messages.Count; i++) {
   bool starts = Starts(messages, i);
   if (i > 0) y += starts ? 9f : 2f;
   var row = messages[i].Mine ? new Rect(Indent, y, width - Indent, heights[i]) : new Rect(0f, y, width - Indent, heights[i]);
   y += heights[i];
   // Only the rows in view are drawn: the history keeps hundreds of messages.
   if (row.yMax < scroll.y || row.y > scroll.y + area.height) continue;
   var m = messages[i];
   var color = ColorOf(m.Author, m.Mine);
   Ground(row, Firm ? ModTheme.Card : m.Mine ? new Color(color.r, color.g, color.b, 0.13f) : new Color(1f, 1f, 1f, 0.055f));
   Widgets.DrawBoxSolid(new Rect(row.x, row.y, Stripe, row.height), color);
   float x = row.x + Stripe + PadX, inner = row.width - Stripe - 2f * PadX, top = row.y + PadY;
   if (m.Clock.Length > 0) {
    // The time is on every message, not only on the first of a run.
    Text.Font = GameFont.Tiny; GUI.color = CoopUi.Subtle; Text.Anchor = TextAnchor.UpperRight;
    Widgets.Label(new Rect(x, top + (starts ? 2f : 0f), inner, 18f), m.Clock);
    Text.Font = GameFont.Small; Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white;
   }
   if (starts) {
    GUI.color = color;
    Widgets.Label(new Rect(x, top, inner - ClockW, 22f), m.Author.Truncate(inner - ClockW));
    GUI.color = Color.white;
    top += Head;
   }
   Widgets.Label(new Rect(x, top, inner - ClockW, row.yMax - top), m.Text);
  }
  Widgets.EndScrollView();
  follow = scroll.y >= bottom - 4f;
  if (follow) seen = stamp;
  else if (stamp != seen) {
   var jump = new Rect(r.center.x - Math.Min(90f, r.width / 2f), r.yMax - 30f, Math.Min(180f, r.width), 26f);
   if (CoopUi.PrimaryButton(jump, CoopUi.T("ChatNewBelow"))) { scroll.y = bottom; follow = true; seen = stamp; }
  }
  Text.Font = font; Text.Anchor = anchor; Text.WordWrap = wrap;
 }
}
}
