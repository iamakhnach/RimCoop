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
   case 11: CloseAll(); Session.QaShowPause("", "", -1f); Session.QaShowResync(); break;
   case 12: Shot("7-resync-cause"); break;
   case 13: CloseAll(); Session.QaShowPause("", "", -1f); ChatSample(); Find.WindowStack.Add(new Dialog_CoopChat()); break;
   case 14: Shot("8-chat"); break;
   case 15:
    CloseAll(); CoopChat.Clear();
    Session.DuplicateWarning = "QA: sample of the second-copy warning"; Session.DuplicateCount = 2; Session.DuplicateWorkshopId = "1";
    Find.WindowStack.Add(new CoopMenuWindow(join: true));
    break;
   case 16: Shot("9-join-two-copies"); break;
   case 17: CloseAll(); Session.DuplicateWarning = ""; Find.WindowStack.Add(new Page_ModsConfig()); break;
   case 18: Shot("10-mods"); break;
   case 19: CloseAll(); HostPeek.Sync("menu\nСообщество\nСурово\nЭкстремально трудно\nПотеря всего"); break;
   case 20: Shot("11-host-menu"); break;
   case 21: HostPeek.Close(); Log.Message("[RimCoop QA UITOUR DONE]"); step = 99; break;
  }
 }

 static void ChatSample() {
  bool ru = lang.StartsWith("Russian", StringComparison.Ordinal);
  string[] lines = ru ? new[] {
   "Ставлю турели у северных ворот", "Ок, я тогда на кухне", "Рейд через пару часов, всем в броню",
   "У меня опять рассинхрон был, но окно теперь пишет причину — кровь появилась только у хоста, это частицы от попаданий",
   "Отлично, значит не моды", "Кто взял медицину?", "Я, лечу Элиота", "Метку поставил у шахты, там серебро",
   "Иду туда", "Не забудьте разобрать завал у склада", "Готово", "Скорость на x3?" }
   : new[] { "Placing turrets by the north gate", "Ok, I'll take the kitchen", "Raid in a couple of hours, everyone gear up",
   "Had another desync, but the window now names the cause: blood appeared only on the host, hit particles", "Great, so not the mods",
   "Who took medicine?", "Me, treating Elliott", "Pinged the mine, there's silver", "On my way", "Don't forget the rubble by the storage", "Done", "Speed x3?" };
  for (int i = 0; i < lines.Length; i++) CoopChat.QaAddLine(i % 2 == 0 ? "Red Den" : "STICKEERS", lines[i], i % 2 == 0, "21:" + (10 + i * 2).ToString("D2"));
 }

 static void CloseAll() { foreach (var w in Find.WindowStack.Windows.ToList()) if (w.layer != WindowLayer.Super || w is CoopPauseWindow) w.Close(false); }
 static void Shot(string name) => QaDialogs.Shot("tour-" + (lang.StartsWith("Russian", StringComparison.Ordinal) ? "ru" : "en") + "-" + name, prefix: false);
}
}
#endif
