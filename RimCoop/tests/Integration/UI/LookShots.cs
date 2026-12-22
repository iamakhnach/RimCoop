#if RIMCOOP_QA
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using LudeonTK;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// -rimcoopqalooks=&lt;folder&gt; (run.sh --looks, on the guest): in a running co-op game saves pictures of the
/// minimap in both themes, the console in both themes the map preview window, the open chat and
/// the loading screen with the list of mods. Ends with "[RimCoop QA LOOKS DONE]".
/// </summary>
[HarmonyPatch(typeof(Root), "Update")]
static class LookShots {
 static int step;
 static float at;

 static void Postfix() {
  if (step > 22 || !GenCommandLine.TryGetCommandLineArg("rimcoopqalooks", out string folder)) return;
  if (!CoopChat.Active || Find.CurrentMap == null) return;
  float now = Time.realtimeSinceStartup;
  if (at == 0f) { at = now + 25f; return; }
  if (now < at) return;
  at = now + 4f;
  var settings = RimCoopSettings.Current;
  void Shot(string name) {
   Directory.CreateDirectory(folder);
   ScreenCapture.CaptureScreenshot(Path.Combine(folder, name + ".png"));
   Log.Message("[RimCoop QA LOOKS] " + name);
  }
  switch (step++) {
   case 0: CloseAll(); settings.showMiniMap = true; settings.miniMapTheme = 0; break;
   case 1: Shot("1-minimap-classic"); break;
   case 2: settings.miniMapTheme = 1; break;
   case 3: Shot("2-minimap-tactical"); break;
   case 4:
    Log.Message("[RimCoop] QA: an ordinary line of the console");
    Log.Warning("[RimCoop] QA: a sample warning");
    Log.Error("[RimCoop] QA: a sample error, nothing is wrong");
    settings.prettyConsole = true; settings.consoleTheme = 0;
    CloseAll(); Find.WindowStack.Add(new EditWindow_Log()); break;
   case 5: Shot("3-console-game"); break;
   case 6: settings.consoleTheme = 1; break;
   case 7: Shot("4-console-themed"); break;
   case 8: {
    CloseAll();
    var near = new List<PlanetTile>();
    Find.WorldGrid.GetTileNeighbors(Find.CurrentMap.Tile, near);
    var tile = near.Find(t => !Find.WorldGrid[t].PrimaryBiome.impassable && !MapReroll.HasMap(t));
    Find.WindowStack.Add(new TilePreviewWindow(tile));
    at = now + 10f; break;
   }
   case 9: Shot("5-map-preview"); break;
   case 10: CloseAll(); CoopChat.Send("Иду к колонии"); CoopChat.OpenPanel(); break;
   case 11: Shot("6-chat"); break;
   case 12: CoopChat.ClosePanel(); CoopChat.Send("Встречаемся у склада"); break;
   case 13: Shot("7-chat-popup"); break;
   case 14: CoopChat.ClosePanel(); settings.modClassic = false; settings.modOurClassic = false; settings.modRound = true; Find.WindowStack.Add(new Page_ModsConfig()); break;
   case 15: Shot("8-mods-rimcoop"); break;
   case 16: settings.modOurClassic = true; break;
   case 17: Shot("9-mods-classic"); break;
   case 18: CloseAll(); Find.WindowStack.TryRemove(typeof(Page_ModsConfig), false); settings.modOurClassic = false; settings.miniMapTheme = 0; CoopChat.OpenPanel(); break;
   case 19: Shot("10-chat-classic"); break;
   case 20:
    // A long event that only waits: the game draws its loading screen over it, list of mods included.
    CoopChat.ClosePanel();
    LongEventHandler.QueueLongEvent(() => System.Threading.Thread.Sleep(9000), "GeneratingMap", true, null);
    at = now + 5f; break;
   case 21: Shot("11-loading"); at = now + 7f; break;
   case 22: Log.Message("[RimCoop QA LOOKS DONE]"); step = 100; break;
  }
 }

 static void CloseAll() {
  foreach (var w in new List<Window>(Find.WindowStack.Windows))
   if (w.layer == WindowLayer.Dialog || w is EditWindow) w.Close(false);
 }
}
}
#endif
