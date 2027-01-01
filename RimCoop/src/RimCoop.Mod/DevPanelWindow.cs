using System;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// The cheat panel on the screen, like the game's developer palette: the button of the full window and the pinned
/// cheats under it. This player only; switched on in the co-op tab or the mod settings, shown to whoever may cheat.
/// </summary>
internal sealed class DevPanelWindow : Window {
 const float Width = 236f, Header = 30f, Row = 28f, Pad = 6f;
 Vector2 scroll;

 public DevPanelWindow() {
  layer = WindowLayer.GameUI;
  draggable = true;
  doCloseX = false;
  closeOnCancel = false;
  closeOnAccept = false;
  closeOnClickedOutside = false;
  absorbInputAroundWindow = false;
  preventCameraMotion = false;
  focusWhenOpened = false;
  soundAppear = null;
  soundClose = null;
  onlyOneOfTypeAllowed = true;
 }

 protected override float Margin => Pad;
 public override Vector2 InitialSize => new Vector2(Width, Height);

 static float Rows => RimCoopSettings.Current.devPanelFolded ? 0f : Math.Max(1, RimCoopSettings.Current.devPins.Count) * Row + 4f;
 static float Height => Math.Min(Header + Rows + 2f * Pad, UI.screenHeight - 80f);

 protected override void SetInitialSizeAndPosition() {
  var settings = RimCoopSettings.Current;
  windowRect = new Rect(settings.devPanelX, settings.devPanelY, Width, Height);
  Clamp();
 }

 void Clamp() {
  windowRect.x = Mathf.Clamp(windowRect.x, 0f, Math.Max(0f, UI.screenWidth - windowRect.width));
  windowRect.y = Mathf.Clamp(windowRect.y, 0f, Math.Max(0f, UI.screenHeight - windowRect.height));
 }

 public override void WindowUpdate() {
  base.WindowUpdate();
  windowRect.height = Height;
  Clamp();
  var settings = RimCoopSettings.Current;
  // The place is saved once the dragging ends.
  if (!Input.GetMouseButton(0) && (Math.Abs(windowRect.x - settings.devPanelX) > 1f || Math.Abs(windowRect.y - settings.devPanelY) > 1f)) {
   settings.devPanelX = windowRect.x;
   settings.devPanelY = windowRect.y;
   settings.Write();
  }
 }

 public override void DoWindowContents(Rect r) {
  var settings = RimCoopSettings.Current;
  var font = Text.Font; var anchor = Text.Anchor; var wrap = Text.WordWrap;
  Text.Font = GameFont.Small;
  Text.WordWrap = false;
  var fold = new Rect(r.xMax - 30f, r.y, 30f, Header - 2f);
  var open = new Rect(r.x, r.y, r.width - 34f, Header - 2f);
  if (Widgets.ButtonText(open, CoopUi.T("Dev.PanelOpen"))) DevToolsWindow.Open();
  TooltipHandler.TipRegion(fold, CoopUi.T("Dev.PanelFold"));
  if (Widgets.ButtonText(fold, settings.devPanelFolded ? "▸" : "▾")) {
   settings.devPanelFolded = !settings.devPanelFolded;
   settings.Write();
  }
  if (!settings.devPanelFolded) {
   var area = new Rect(r.x, r.y + Header + 2f, r.width, r.height - Header - 2f);
   var pins = settings.devPins;
   if (pins.Count == 0) {
    Text.Font = GameFont.Tiny;
    Text.Anchor = TextAnchor.MiddleCenter;
    GUI.color = CoopUi.Subtle;
    Widgets.Label(new Rect(area.x, area.y, area.width, Row), CoopUi.T("Dev.PanelEmpty"));
    GUI.color = Color.white;
    TooltipHandler.TipRegion(new Rect(area.x, area.y, area.width, Row), CoopUi.T("Dev.PanelEmptyTip"));
   } else {
    bool scrolls = pins.Count * Row > area.height + 1f;
    var view = new Rect(0f, 0f, area.width - (scrolls ? 16f : 0f), pins.Count * Row);
    Widgets.BeginScrollView(area, ref scroll, view, scrolls);
    // Changes of the list wait until every row is drawn.
    Action? change = null;
    for (int i = 0; i < pins.Count; i++) {
     string id = pins[i];
     int index = i;
     var row = new Rect(0f, i * Row, view.width, Row - 2f);
     string label = DevToolsWindow.PinLabel(id);
     bool over = Mouse.IsOver(row);
     var main = new Rect(row.x, row.y, row.width - (over ? 48f : 0f), row.height);
     Text.Anchor = TextAnchor.MiddleLeft;
     if (DevToolsWindow.PinState(id) is { } on) {
      bool value = on;
      Widgets.DrawBoxSolid(main, new Color(0f, 0f, 0f, 0.24f));
      Widgets.DrawHighlightIfMouseover(main);
      Widgets.CheckboxLabeled(main.ContractedBy(6f, 1f), label.Truncate(main.width - 40f), ref value);
      if (value != on) change = () => DevToolsWindow.RunPinned(id);
     } else if (Widgets.ButtonText(main, label.Truncate(main.width - 10f))) change = () => DevToolsWindow.RunPinned(id);
     TooltipHandler.TipRegion(main, label);
     if (over) {
      Text.Anchor = TextAnchor.UpperLeft;
      var up = new Rect(row.xMax - 46f, row.y, 22f, row.height);
      var remove = new Rect(row.xMax - 22f, row.y, 22f, row.height);
      TooltipHandler.TipRegion(up, CoopUi.T("Dev.PinUp"));
      TooltipHandler.TipRegion(remove, CoopUi.T("Dev.PinRemove"));
      if (Widgets.ButtonText(up, "▲")) change = () => DevToolsWindow.MovePinUp(index);
      if (Widgets.ButtonText(remove, "×")) change = () => DevToolsWindow.Unpin(id);
     }
    }
    Widgets.EndScrollView();
    change?.Invoke();
   }
  }
  Text.Font = font; Text.Anchor = anchor; Text.WordWrap = wrap;
 }

 /// <summary>Every frame of a running game: the panel is there while it is switched on and the player may cheat.</summary>
 internal static void Update() {
  if (Current.ProgramState != ProgramState.Playing) return;
  bool show = RimCoopSettings.Current.devPanel && DevTools.CanUse;
  var panel = Find.WindowStack.WindowOfType<DevPanelWindow>();
  if (show && panel == null) Find.WindowStack.Add(new DevPanelWindow());
  else if (!show && panel != null) panel.Close(false);
  if (show) DevToolsWindow.ShowQuestion();
 }
}

[HarmonyPatch(typeof(UIRoot_Play), nameof(UIRoot_Play.UIRootUpdate))]
static class DevPanelUpdatePatch {
 static void Postfix() => DevPanelWindow.Update();
}
}
