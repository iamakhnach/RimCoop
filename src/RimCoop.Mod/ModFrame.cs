using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// The frame of the mod window: a rounded near-black panel with a thin edge, and a quiet
/// round close button in the corner that turns red under the pointer. With the game's own window chosen, the game draws both.
/// </summary>
internal sealed class ModFrame : IWindowDrawing {
 static readonly Color Edge = new Color(0.22f, 0.25f, 0.28f);
 readonly IWindowDrawing game;
 internal ModFrame(IWindowDrawing game) => this.game = game;

 public GUIStyle EmptyStyle => game.EmptyStyle;
 public bool DoCloseButton(Rect rect, string text) => game.DoCloseButton(rect, text);
 public void DoGrayOut(Rect rect) => game.DoGrayOut(rect);
 public void BeginGroup(Rect rect) => game.BeginGroup(rect);
 public void EndGroup() => game.EndGroup();

 public void DoWindowBackground(Rect rect) {
  if (ModClassic.On) { game.DoWindowBackground(rect); return; }
  if (Event.current.type != EventType.Repaint) return;
  ModTheme.Fill(rect, Edge, 14f);
  ModTheme.Fill(rect.ContractedBy(1f), ModTheme.Back, 13f);
 }

 public bool DoClostButtonSmall(Rect rect) {
  if (ModClassic.On) return game.DoClostButtonSmall(rect);
  var button = new Rect(rect.xMax - 32f, rect.y + 7f, 24f, 24f);
  bool over = Mouse.IsOver(button);
  ModTheme.Fill(button, over ? ModTheme.Red : ModTheme.Button, 12f);
  var ink = over ? Color.white : ModTheme.Muted;
  var middle = button.center;
  Widgets.DrawLine(middle + new Vector2(-4.5f, -4.5f), middle + new Vector2(4.5f, 4.5f), ink, 1.6f);
  Widgets.DrawLine(middle + new Vector2(-4.5f, 4.5f), middle + new Vector2(4.5f, -4.5f), ink, 1.6f);
  if (!Widgets.ButtonInvisible(button)) return false;
  CoopUi.Click();
  return true;
 }
}
}
