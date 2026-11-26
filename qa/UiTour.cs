#if RIMCOOP_QA
using System;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// -rimcoopuitour (qa/run.sh --ui): opens every window of the mod in the main menu, one after another,
/// and saves a screenshot of each next to the log (tour-*.png). Ends with "[RimCoop QA UITOUR DONE]".
/// </summary>
static class UiTour {
 static int step = -1;
 static float at;
 static string lang = "";

 internal static void Update() {
  if (step >= 99 || !GenCommandLine.CommandLineArgPassed("rimcoopuitour")) return;
  if (Current.ProgramState != ProgramState.Entry || Find.WindowStack == null) return;
  float now = Time.realtimeSinceStartup;
  if (step < 0) { step = 0; at = now + 6f; lang = LanguageDatabase.activeLanguage?.folderName ?? "?"; Log.Message("[RimCoop QA UITOUR] language " + lang); return; }
  if (now < at) return;
  at = now + 2f;
  switch (step++) {
   // The QA copy is not started from Steam: close the "Steam API" message before the first shot.
   case 0: CloseAll(); Shot("1-main-menu"); break;
   case 1: CloseAll(); Find.WindowStack.Add(new CoopMenuWindow(join: false)); break;
   case 2: Shot("2-host-tab"); break;
   case 3: CloseAll(); RimCoopSettings.Current.lastAddress = "192.168.1.20"; Find.WindowStack.Add(new CoopMenuWindow(join: true)); break;
   case 4: Shot("3-join-tab"); break;
   case 5:
    CloseAll();
    try { Session.Host("0.0.0.0", 30599, "482913"); } catch (Exception e) { Log.Message("[RimCoop QA UITOUR] host failed: " + e.Message); }
    Session.SendLobbyChat("Hello! This is the UI tour.");
    Find.WindowStack.Add(new CoopMenuWindow());
    break;
   case 6: Shot("4-lobby"); break;
   case 7: {
    CloseAll(); Session.Stop();
    var mod = LoadedModManager.ModHandles.FirstOrDefault(m => m is CoopMod);
    if (mod != null) Find.WindowStack.Add(new Dialog_ModSettings(mod));
    break;
   }
   case 8: Shot("5-settings"); break;
   case 9: CloseAll(); Session.QaShowPause("A player is joining", "Sending the colony to 1 player: 42% (3.1 / 7.4 MB)", 0.42f); break;
   case 10: Shot("6-pause"); break;
   case 11: CloseAll(); Session.QaShowPause("", "", -1f); Log.Message("[RimCoop QA UITOUR DONE]"); step = 99; break;
  }
 }

 static void CloseAll() { foreach (var w in Find.WindowStack.Windows.ToList()) if (w.layer != WindowLayer.Super || w is CoopPauseWindow) w.Close(false); }
 static void Shot(string name) => QaDialogs.Shot("tour-" + (lang.StartsWith("Russian", StringComparison.Ordinal) ? "ru" : "en") + "-" + name, prefix: false);
}
}
#endif
