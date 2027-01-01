using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using Verse;

namespace ModWindowRedux {
/// <summary>
/// Changes that add or remove no code can be applied by loading the game's data again, as a change of language does,
/// without starting the game anew. Assemblies cannot be unloaded, so anything else still restarts.
/// </summary>
[HarmonyPatch(typeof(ModsConfig), "RestartFromChangedMods")]
internal static class ModQuickApply {
 static bool HasCode(string root) {
  try { return Directory.EnumerateFiles(root, "*.dll", SearchOption.AllDirectories).Any(f => Path.GetFileName(Path.GetDirectoryName(f)) == "Assemblies"); }
  catch { return true; }
 }

 /// <summary>The loaded mods with code are the chosen ones, in the same order, and no expansion comes or goes.</summary>
 static bool Possible() {
  if (Current.Game != null) return false;
  var loaded = LoadedModManager.RunningModsListForReading;
  var chosen = ModsConfig.ActiveModsInLoadOrder.ToList();
  var code = loaded.Where(m => HasCode(m.RootDir)).Select(m => m.RootDir);
  var wanted = chosen.Where(m => HasCode(m.RootDir.FullName)).Select(m => m.RootDir.FullName);
  return code.SequenceEqual(wanted, StringComparer.OrdinalIgnoreCase)
   && new HashSet<string>(loaded.Where(m => m.IsOfficialMod).Select(m => m.PackageIdPlayerFacing), StringComparer.OrdinalIgnoreCase)
    .SetEquals(chosen.Where(m => m.Official).Select(m => m.PackageIdPlayerFacing));
 }

 static bool Prefix() {
  bool possible;
  try { possible = !ModClassic.On && Possible(); }
  catch (Exception e) { Log.Warning("[Mod Window Redux] Could not tell whether the mods can be applied at once: " + e.Message); return true; }
  if (!possible) return true;
  Find.WindowStack.Add(new Dialog_MessageBox(Ui.T("ModList.ApplyAsk"), Ui.T("ModList.ApplyNow"), Apply,
   Ui.T("ModList.ApplyRestart"), GenCommandLine.Restart));
  return false;
 }

 static void Apply() {
  Log.Message("[Mod Window Redux] Applying the mod list without a restart.");
  LongEventHandler.QueueLongEvent(() => { PlayDataLoader.ClearAllPlayData(); PlayDataLoader.LoadAllPlayData(); }, "LoadingLongEvent", true, null);
 }
}
}
