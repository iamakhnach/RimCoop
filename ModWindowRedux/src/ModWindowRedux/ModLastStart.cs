using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;

using RimWorld;
using Verse;

namespace ModWindowRedux {
/// <summary>
/// The lists the game last started with, to go back to after a change broke something; and, before any saved list is
/// loaded, what it would change.
/// </summary>
internal static class ModLastStart {
 static string Path_ => Path.Combine(GenFilePaths.ConfigFolderPath, "ModWindowRedux_ModStarts.txt");
 static List<string> Lines() { try { return File.Exists(Path_) ? File.ReadAllLines(Path_).ToList() : new List<string>(); } catch { return new List<string>(); } }
 static List<string> Current() => ModsConfig.ActiveModsInLoadOrder.Select(m => m.PackageId).ToList();

 [StaticConstructorOnStartup]
 static class Started {
  static Started() {
   if (!ReduxMod.Running) return;
   // The game has loaded: this list starts.
   try { File.WriteAllLines(Path_, ModStarts.Add(Lines(), DateTime.Now.ToString("dd.MM.yyyy HH:mm"), Current())); }
   catch (Exception e) { Log.Warning("[Mod Window Redux] Could not note the mods of this start: " + e.Message); }
  }
 }

 internal static ModStarts.Start? Previous => ModStarts.Other(Lines(), Current());

 /// <summary>What turning "before" into "after" does, in words; missing names mods that are not installed.</summary>
 static string Describe(IReadOnlyList<string> before, IReadOnlyList<string> after) {
  var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
  foreach (var mod in ModLister.AllInstalledMods) names[mod.PackageId] = mod.Name;
  string Name(string id) => names.TryGetValue(id, out var name) ? name : id;
  var changes = ModListChanges.Between(before, after);
  var text = new List<string>();
  void Part(string key, List<string> ids) {
   if (ids.Count == 0) return;
   var shown = string.Join(", ", ids.Take(12).Select(Name));
   if (ids.Count > 12) shown += "…";
   text.Add(Ui.T("ModList." + key, ids.Count.ToString()) + ": " + shown);
  }
  var missing = changes.Enabled.Where(id => !names.ContainsKey(id)).ToList();
  Part("ChangesEnabled", changes.Enabled.Except(missing).ToList());
  Part("ChangesDisabled", changes.Disabled);
  Part("ChangesMoved", changes.Moved);
  Part("NotInstalled", missing);
  return string.Join("\n\n", text);
 }

 internal static void Restore(Page_ModsConfig page) {
  if (Previous is not ModStarts.Start start) return;
  Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(Ui.T("ModList.RestoreAsk", start.When) + "\n\n" + Describe(Current(), start.Ids), () => {
   var installed = new HashSet<string>(ModLister.AllInstalledMods.Select(m => m.PackageId), StringComparer.OrdinalIgnoreCase);
   ModsConfig.SetActiveToList(start.Ids.Where(installed.Contains).ToList());
   AccessTools.Field(typeof(Page_ModsConfig), "modListsDirty")?.SetValue(page, true);
  }));
 }

 /// <summary>Loading a saved list shows what it will change and asks first.</summary>
 [HarmonyPatch(typeof(Page_ModsConfig), "LoadModList")]
 static class Compare {
  static bool agreed;
  static bool Prefix(Page_ModsConfig __instance, RimWorld.ModList modList) {
   if (agreed || ModClassic.On || modList?.ids == null) return true;
   var before = Current();
   if (ModListChanges.Between(before, modList.ids).Count == 0) return true;
   Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(Ui.T("ModList.LoadAsk") + "\n\n" + Describe(before, modList.ids), () => {
    agreed = true;
    try { AccessTools.Method(typeof(Page_ModsConfig), "LoadModList").Invoke(__instance, new object[] { modList }); }
    finally { agreed = false; }
   }));
   return false;
  }
 }
}
}
