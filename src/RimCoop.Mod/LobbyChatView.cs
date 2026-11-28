using System;
using System.Collections.Generic;
using RimCoop.Core;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// The lobby chat as drawn in the lobby window, the host's co-op lobby panel and the guest's bar on the setup
/// pages: "Name: text" on one line that wraps, a history that scrolls freely (wheel or bar) and follows new
/// messages only while it is at the bottom (otherwise a "new messages" button), this player's own lines on a
/// light background, Enter or the button to send.
/// </summary>
internal sealed class LobbyChatView {
 Vector2 scroll;
 bool follow = true;
 string seen = "";
 readonly string control;

 internal LobbyChatView(string controlName) { control = controlName; }

 static string Signature(IList<LobbyLine> lines) =>
  lines.Count == 0 ? "" : lines.Count + "\u001f" + lines[lines.Count - 1].Author + "\u001f" + lines[lines.Count - 1].Text;

 static string Format(LobbyLine l) => l.Author.Colorize(ColoredText.NameColor) + ": " + l.Text;

 /// <summary>History in <paramref name="history"/>; when <paramref name="inputRow"/> has a height, the input line and Send.</summary>
 internal void Draw(Rect history, Rect inputRow, IList<LobbyLine> lines, ref string input) {
  var font = Text.Font;
  Text.Font = GameFont.Small;
  float width = history.width - 16f;
  var heights = new float[lines.Count];
  float total = 0f;
  for (int i = 0; i < lines.Count; i++) { heights[i] = Text.CalcHeight(Format(lines[i]), width) + 2f; total += heights[i]; }
  float height = Math.Max(history.height, total), bottom = Math.Max(0f, height - history.height);
  string signature = Signature(lines);
  if (follow) { scroll.y = bottom; seen = signature; }
  Widgets.BeginScrollView(history, ref scroll, new Rect(0f, 0f, width, height));
  if (lines.Count == 0) { GUI.color = CoopUi.Subtle; Widgets.Label(new Rect(0f, 0f, width, 40f), CoopUi.T("ChatEmpty")); GUI.color = Color.white; }
  string me = Session.PlayerName;
  float y = height - total;
  for (int i = 0; i < lines.Count; i++) {
   var row = new Rect(0f, y, width, heights[i]);
   if (row.yMax >= scroll.y && row.y <= scroll.y + history.height) {
    if (lines[i].Author == me) Widgets.DrawBoxSolid(row, new Color(1f, 1f, 1f, 0.05f));
    Widgets.Label(row, Format(lines[i]));
   }
   y += heights[i];
  }
  Widgets.EndScrollView();
  follow = scroll.y >= bottom - 4f;
  if (follow) seen = signature;
  else if (signature != seen) {
   var jump = new Rect(history.center.x - 85f, history.yMax - 28f, 170f, 24f);
   if (Widgets.ButtonText(jump, CoopUi.T("ChatNewBelow"))) { scroll.y = bottom; follow = true; seen = signature; }
  }
  if (inputRow.height > 0f) {
   GUI.SetNextControlName(control);
   input = Widgets.TextField(new Rect(inputRow.x, inputRow.y, inputRow.width - 84f, inputRow.height), input);
   var ev = Event.current;
   bool enter = ev.type == EventType.KeyDown && (ev.keyCode == KeyCode.Return || ev.keyCode == KeyCode.KeypadEnter) && GUI.GetNameOfFocusedControl() == control;
   if (Widgets.ButtonText(new Rect(inputRow.xMax - 78f, inputRow.y, 78f, inputRow.height), CoopUi.T("Send")) || enter) {
    if (input.Trim().Length > 0) { Session.SendLobbyChat(input); follow = true; }
    input = "";
    if (enter) ev.Use();
   }
  }
  Text.Font = font;
 }
}
}
