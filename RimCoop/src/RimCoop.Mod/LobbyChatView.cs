using System;
using System.Collections.Generic;
using RimCoop.Core;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// The lobby chat as drawn in the lobby window, the host's co-op lobby panel and the guest's bar on the setup
/// pages (the look is ChatUi's), with Enter or the button to send.
/// </summary>
internal sealed class LobbyChatView {
 Vector2 scroll;
 bool follow = true;
 string seen = "";
 readonly string control;
 readonly List<ChatUi.Message> messages = new List<ChatUi.Message>();
 // The lobby wire has no times: each line gets the time this window first saw it.
 readonly List<(string author, string text, string clock)> known = new List<(string, string, string)>();

 internal LobbyChatView(string controlName) { control = controlName; }

 static string Signature(IList<LobbyLine> lines) =>
  lines.Count == 0 ? "" : lines.Count + "\u001f" + lines[lines.Count - 1].Author + "\u001f" + lines[lines.Count - 1].Text;

 void Stamp(IList<LobbyLine> lines) {
  // The window of lines slides: the old ones that remain are a prefix of the new list.
  int drop = 0;
  for (; drop <= known.Count; drop++) {
   bool match = true;
   for (int i = drop; i < known.Count && match; i++) {
    int j = i - drop;
    match = j < lines.Count && known[i].author == lines[j].Author && known[i].text == lines[j].Text;
   }
   if (match) break;
  }
  if (drop > known.Count) { known.Clear(); drop = 0; }
  else known.RemoveRange(0, drop);
  string now = DateTime.Now.ToString("HH:mm");
  while (known.Count < lines.Count) { var l = lines[known.Count]; known.Add((l.Author, l.Text, now)); }
  while (known.Count > lines.Count) known.RemoveAt(known.Count - 1);
 }

 /// <summary>History in <paramref name="history"/>; when <paramref name="inputRow"/> has a height, the input line and Send.</summary>
 internal void Draw(Rect history, Rect inputRow, IList<LobbyLine> lines, ref string input) {
  var font = Text.Font;
  Text.Font = GameFont.Small;
  string me = Session.PlayerName;
  Stamp(lines);
  messages.Clear();
  for (int i = 0; i < lines.Count; i++) messages.Add(new ChatUi.Message { Author = lines[i].Author, Text = lines[i].Text, Clock = known[i].clock, Mine = lines[i].Author == me });
  ChatUi.History(history, messages, ref scroll, ref follow, ref seen, Signature(lines));
  if (inputRow.height > 0f) {
   // Enter is read before the field is drawn: the field would otherwise take the key first.
   var ev = Event.current;
   bool enter = ev.type == EventType.KeyDown && (ev.keyCode == KeyCode.Return || ev.keyCode == KeyCode.KeypadEnter) && GUI.GetNameOfFocusedControl() == control;
   if (enter) ev.Use();
   GUI.SetNextControlName(control);
   input = Widgets.TextField(new Rect(inputRow.x, inputRow.y, inputRow.width - 84f, inputRow.height), input);
   if (CoopUi.PrimaryButton(new Rect(inputRow.xMax - 78f, inputRow.y, 78f, inputRow.height), CoopUi.T("Send"), input.Trim().Length > 0) || enter) {
    if (input.Trim().Length > 0) { Session.SendLobbyChat(input); follow = true; }
    input = "";
    if (enter) GUI.FocusControl(control);
   }
  }
  Text.Font = font;
 }
}
}
