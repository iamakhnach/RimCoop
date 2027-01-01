using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// The frame of the mod window and of the console's own theme: a near-black panel (rounded or square, as chosen) with a thin edge, and a red
/// corner bracket that closes it. With the game's own window chosen, the game draws both.
/// </summary>
internal sealed class ModFrame : IWindowDrawing {
 static readonly Color Edge = new Color(0.22f, 0.25f, 0.28f);
 readonly IWindowDrawing game;
 readonly System.Func<bool> plain;
 readonly bool closeInContents;
 /// <param name="plain">While true the game draws the frame; by default while the game's own mod window is chosen.</param>
 /// <param name="closeInContents">The window draws the bracket itself, over a header of its own.</param>
 internal ModFrame(IWindowDrawing game, System.Func<bool>? plain = null, bool closeInContents = false) { this.game = game; this.plain = plain ?? (() => ModClassic.On || RimCoopSettings.Current.modOurClassic); this.closeInContents = closeInContents; }

 public GUIStyle EmptyStyle => game.EmptyStyle;
 public bool DoCloseButton(Rect rect, string text) => game.DoCloseButton(rect, text);
 public void DoGrayOut(Rect rect) => game.DoGrayOut(rect);
 public void BeginGroup(Rect rect) => game.BeginGroup(rect);
 public void EndGroup() => game.EndGroup();

 public void DoWindowBackground(Rect rect) {
  if (plain()) { game.DoWindowBackground(rect); return; }
  if (Event.current.type != EventType.Repaint) return;
  ModTheme.Fill(rect, Edge, 14f);
  ModTheme.Fill(rect.ContractedBy(1f), ModTheme.Back, 13f);
 }

 public bool DoClostButtonSmall(Rect rect) {
  if (plain()) return game.DoClostButtonSmall(rect);
  if (closeInContents) return false;
  return Bracket(new Rect(rect.xMax - Window.StandardMargin - 34f, rect.y + Window.StandardMargin, 34f, 34f));
 }

 /// <summary>A corner bracket instead of a cross: the whole square it spans closes the window. True when pressed.</summary>
 internal static bool Bracket(Rect button) {
  var ink = Mouse.IsOver(button) ? Color.Lerp(ModTheme.Red, Color.white, 0.3f) : ModTheme.Red;
  ModTheme.Fill(new Rect(button.x, button.y, button.width, 7f), ink, 3f);
  ModTheme.Fill(new Rect(button.xMax - 7f, button.y, 7f, button.height), ink, 3f);
  if (!Widgets.ButtonInvisible(button)) return false;
  CoopUi.Click();
  return true;
 }
}
}
