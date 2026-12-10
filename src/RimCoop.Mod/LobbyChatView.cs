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

 internal LobbyChatView(string controlName) { control = controlName; }

 static string Signature(IList<LobbyLine> lines) =>
  lines.Count == 0 ? "" : lines.Count + "\u001f" + lines[lines.Count - 1].Author + "\u001f" + lines[lines.Count - 1].Text;

 /// <summary>History in <paramref name="history"/>; when <paramref name="inputRow"/> has a height, the input line and Send.</summary>
 internal void Draw(Rect history, Rect inputRow, IList<LobbyLine> lines, ref string input) {
  var font = Text.Font;
  Text.Font = GameFont.Small;
  string me = Session.PlayerName;
  messages.Clear();
  foreach (var line in lines) messages.Add(new ChatUi.Message { Author = line.Author, Text = line.Text, Clock = "", Mine = line.Author == me });
  ChatUi.History(history, messages, ref scroll, ref follow, ref seen, Signature(lines));
  if (inputRow.height > 0f) {
   GUI.SetNextControlName(control);
   input = Widgets.TextField(new Rect(inputRow.x, inputRow.y, inputRow.width - 84f, inputRow.height), input);
   var ev = Event.current;
   bool enter = ev.type == EventType.KeyDown && (ev.keyCode == KeyCode.Return || ev.keyCode == KeyCode.KeypadEnter) && GUI.GetNameOfFocusedControl() == control;
   if (CoopUi.PrimaryButton(new Rect(inputRow.xMax - 78f, inputRow.y, 78f, inputRow.height), CoopUi.T("Send"), input.Trim().Length > 0) || enter) {
    if (input.Trim().Length > 0) { Session.SendLobbyChat(input); follow = true; }
    input = "";
    if (enter) ev.Use();
   }
  }
  Text.Font = font;
 }
}
}
