using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// Mod settings change what the game does, so they must be the same for everyone. While a session runs, only the host
/// may open the mod settings, and only after confirming that the guests will be sent back to the menu to take the new ones.
/// When the settings window closes the host's compatibility fingerprint is recomputed (off the main thread: it reads all
/// mod files); if it changed, the listener starts using the new one and every guest is told to leave and join again,
/// which brings up the usual mod sync window with the host's settings.
/// </summary>
public static partial class Session {
 static bool modSettingsConfirmed;
 static double settingsRecheckAt;
 static Task<string>? refreshTask;
 static List<string> refreshReport = new List<string>();
 static List<KeyValuePair<string, string>> refreshSettings = new List<KeyValuePair<string, string>>(), refreshValues = new List<KeyValuePair<string, string>>();

 /// <summary>Called before the mod settings window opens; false keeps it closed (a guest, or the host's confirmation first).</summary>
 internal static bool ModSettingsOpenAllowed(Window window) {
  if (!InCoopSession) return true;
  if (modSettingsConfirmed) { modSettingsConfirmed = false; return true; }
  if (!Hosting) {
   Find.WindowStack.Add(new Dialog_MessageBox(CoopUi.T("ModSettings.GuestBlocked")));
   return false;
  }
  if (!guests.Any(g => g.Connected)) return true;
  Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(CoopUi.T("ModSettings.HostAsk"), () => { modSettingsConfirmed = true; Find.WindowStack.Add(window); }, true));
  return false;
 }

 internal static void ModSettingsClosed() {
  if (Hosting && fingerprint != null) settingsRecheckAt = Time.realtimeSinceStartup + 1.5;
 }

 /// <summary>Every frame (Root.Update).</summary>
 internal static void UpdateModSettingsGuard() {
  if (settingsRecheckAt > 0 && Time.realtimeSinceStartup >= settingsRecheckAt && refreshTask == null) {
   settingsRecheckAt = 0;
   try {
    CollectSettings(out refreshSettings, out refreshValues);
    var packs = LoadedModManager.RunningModsListForReading.Select(m => new ContentPack { Id = m.PackageId, Root = m.RootDir, Official = m.IsOfficialMod || m.PackageId.StartsWith("ludeon.rimworld", StringComparison.OrdinalIgnoreCase) }).ToList();
    string assembly = typeof(Game).Assembly.Location, config = GenFilePaths.ConfigFolderPath, version = VersionControl.CurrentVersionString;
    var report = refreshReport = new List<string>();
    var settings = refreshSettings; var values = refreshValues;
    refreshTask = Task.Run(() => CompatibilityHash.Compute(assembly, packs, config, version, report, settings, values));
   } catch (Exception e) { Log.Warning("[RimCoop] Could not recheck the mod settings: " + e.Message); refreshTask = null; }
  }
  if (refreshTask != null && refreshTask.IsCompleted) {
   var task = refreshTask; refreshTask = null;
   if (task.IsFaulted) { Log.Warning("[RimCoop] Could not recompute the compatibility fingerprint: " + task.Exception?.GetBaseException().Message); return; }
   FinishRefresh(task.Result);
  }
 }

 static void FinishRefresh(string newHash) {
  bool changed = newHash != fingerprint;
  fingerprint = newHash;
  compatibilityReport = refreshReport;
  try { BuildModList(refreshReport, refreshSettings, refreshValues); } catch (Exception e) { Log.Warning("[RimCoop] Could not list the mods for other players: " + e.Message); }
  if (server != null) {
   server.UpdateFingerprint(newHash);
   server.ModList = LocalModList != null ? ModListWire.Encode(LocalModList) : Array.Empty<byte>();
   server.ModSettingsFrames = SettingsFrames();
  }
  if (!changed || !Hosting) return;
  CoopLog.Write("SESSION", "Mod settings changed by the host (compatibility " + newHash.Substring(0, 12) + ").");
  int told = 0;
  foreach (var g in guests.ToArray()) {
   if (!g.Connected) continue;
   try { g.Send(Kind.ModSettings, Wire.Payload(w => Wire.Text(w, "changed"))); told++; } catch { }
  }
  Messages.Message(CoopUi.T(told > 0 ? "ModSettings.HostChanged" : "ModSettings.HostChangedAlone"), MessageTypeDefOf.NeutralEvent, false);
 }

 /// <summary>Guest: the host changed its mod settings. The game returns to the menu and joins again, which shows the mod sync.</summary>
 internal static bool ClientHandleSettingsChanged(RimCoop.Core.Frame frame) {
  if (frame.Kind != Kind.ModSettings) return false;
  CoopLog.Write("SESSION", "The host changed its mod settings; leaving the session to take them.");
  bool inSharedGame = nativeClientLoaded || LockstepIsGuest;
  client?.Dispose(); client = null;
  LockstepReset(); nativeClientLoaded = false;
  retryingSince = -1; retryDelay = 1; retryAt = Time.realtimeSinceStartup + 2;
  ClearClientWorld();
  Status = "Offline";
  pendingNotice = CoopUi.T("ModSettings.Changed");
  pendingNoticeTitle = CoopUi.T("ModSettings.ChangedTitle");
  if (inSharedGame && Current.ProgramState == ProgramState.Playing) { returningToMenu = true; GenScene.GoToMainMenu(); }
  return true;
 }
}

[HarmonyPatch(typeof(WindowStack), nameof(WindowStack.Add))]
static class ModSettingsOpenPatch {
 static bool Prefix(Window window) => window is not Dialog_ModSettings || Session.ModSettingsOpenAllowed(window);
}

[HarmonyPatch(typeof(Dialog_ModSettings), "PostClose")]
static class ModSettingsClosePatch {
 static void Postfix() => Session.ModSettingsClosed();
}
}
