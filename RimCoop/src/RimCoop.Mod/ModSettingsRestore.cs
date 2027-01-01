using System;
using System.IO;
using System.Linq;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {

/// <summary>A guest can return to their own settings after taking a host's settings. The restore point
/// is kept in the local profile, not in the compatibility list or in anything sent across the network.</summary>
internal static class ModSettingsRestore {
 internal static string HugsLibPath => Path.Combine(GenFilePaths.SaveDataFolderPath, "HugsLib", "ModSettings.xml");
 static SettingsRestorePoint Point => new SettingsRestorePoint(
  Path.Combine(GenFilePaths.ConfigFolderPath, "RimCoop_SettingsRestore.xml"), AllowedPath);

 static bool AllowedPath(string path) {
  var name = Path.GetFileName(path);
  return path == Path.GetFullPath(HugsLibPath) ||
   (Path.GetDirectoryName(path) == Path.GetFullPath(GenFilePaths.ConfigFolderPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
    && name.StartsWith("Mod_", StringComparison.Ordinal) && name.EndsWith(".xml", StringComparison.Ordinal));
 }

 internal static void Capture(string path) => Point.Capture(path);
 internal static bool Available => Point.Exists;
 internal static bool CanRestore => Current.ProgramState == ProgramState.Entry
  && Session.CurrentStage == Session.Stage.Offline && !LongEventHandler.AnyEventNowOrWaiting
  && string.IsNullOrEmpty(RimCoopSettings.Current.pendingJoin) && Available;

 static bool offered, restoring;

 internal static void Update() {
  // A fresh session earns a fresh offer; a reconnect (including settings sync) must finish first.
  if (Session.Connected && !Session.Hosting) offered = false;
  if (offered || restoring || !CanRestore || Find.WindowStack == null) return;
  if (Find.WindowStack.IsOpen<Dialog_MessageBox>() || Find.WindowStack.IsOpen<Dialog_ModSync>()
   || Find.WindowStack.IsOpen<CoopMenuWindow>()) return;
  offered = true;
  Ask();
 }

 internal static void Ask() {
  if (!CanRestore || restoring) return;
  offered = true;
  Find.WindowStack.Add(new Dialog_MessageBox(CoopUi.T("ModSettings.RestoreAsk"),
   CoopUi.T("ModSettings.RestoreNow"), Restore, CoopUi.T("ModSettings.KeepHost"), null,
   CoopUi.T("ModSettings.RestoreTitle")));
 }

 static void Restore() {
  if (!CanRestore || restoring) return;
  restoring = true;
  try {
   // Closing the mod settings window writes the currently loaded settings. Do it BEFORE restoring.
   foreach (var window in Find.WindowStack.Windows.Where(w => w is Dialog_ModSettings || ModSettingsWindows.IsForeign(w)).ToList())
    window.Close(false);
   Point.Restore();
   Log.Message("[RimCoop] Restored the mod settings from before co-op; restarting.");
   // A data-only reload cannot reload ModSettings instances held by mods.
   GenCommandLine.Restart();
  } catch (Exception e) {
   restoring = false;
   Log.Error("[RimCoop] Could not restore the mod settings: " + e);
   Find.WindowStack.Add(new Dialog_MessageBox(CoopUi.T("ModSettings.RestoreFailed")));
  }
 }

 // Reserve a separate footer in the actual game-wide mod settings window, not just RimCoop's page.
 internal static void DrawButton(ref Rect inRect) {
  const float row = 36f;
  var button = new Rect(inRect.xMax - Math.Min(290f, inRect.width), inRect.yMax - row, Math.Min(290f, inRect.width), 32f);
  inRect.height -= row + 6f;
  bool enabled = CanRestore && !restoring;
  if (Widgets.ButtonText(button, CoopUi.T("ModSettings.Restore"), active: enabled)) Ask();
  TooltipHandler.TipRegion(button, CoopUi.T(!Available ? "ModSettings.RestoreNone" :
   !enabled ? "ModSettings.RestoreMenuOnly" : "ModSettings.RestoreTip"));
 }
}

// The vanilla menu exit must end the guest session; automatic reconnect paths explicitly set returningToMenu.
[HarmonyPatch(typeof(GenScene), nameof(GenScene.GoToMainMenu))]
static class ModSettingsMainMenuExitPatch {
 static void Prefix() => Session.BeforeMainMenuExit();
}

}
