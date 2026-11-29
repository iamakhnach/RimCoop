using HarmonyLib;
using LudeonTK;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
[HarmonyPatch(typeof(DebugWindowsOpener), nameof(DebugWindowsOpener.DevToolStarterOnGUI))]
static class DevToolbar {
 const float Width = 5 * WidgetRow.IconSize;
 static readonly System.Action Draw = DrawButtons;
 static readonly WidgetRow Row = new WidgetRow();

 static void Postfix() {
  if (Current.ProgramState != ProgramState.Playing || !DebugSettings.godMode || !DevTools.CanUse || Prefs.DevMode)
   return;
  Find.WindowStack.ImmediateWindow(839125624, new Rect((UI.screenWidth - Width) / 2f, 3f, Width, 25f),
   WindowLayer.GameUI, Draw, doBackground: false, absorbInputAroundWindow: false);
 }

 static void DrawButtons() {
  Row.Init(0f, 0f);
  if (Row.ButtonIcon(TexButton.ToggleLog, CoopUi.T("Dev.GameLog")) &&
      !Find.WindowStack.TryRemove(typeof(EditWindow_Log)))
   Find.WindowStack.Add(new EditWindow_Log());
  if (Row.ButtonIcon(TexButton.OpenDebugActionsMenu, CoopUi.T("Dev.Open")))
   DevToolsWindow.Open();
  if (Row.ButtonIcon(TexButton.OpenInspector, CoopUi.T("Dev.Tab.Diagnostics")))
   DevToolsWindow.OpenPage(DevToolsWindow.Page.Diagnostics);
  if (Row.ButtonIcon(TexButton.ToggleDevPalette, CoopUi.T("Dev.Tab.Journal")))
   DevToolsWindow.OpenPage(DevToolsWindow.Page.Journal);
  if (Row.ButtonIcon(TexButton.GodModeEnabled, CoopUi.T("Dev.GodMode")))
   DevTools.SetGodMode(false);
 }
}
}
