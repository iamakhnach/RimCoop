#if RIMCOOP_QA
using System;
using System.Linq;
using RimCoop.Core;
using Verse;

namespace RimCoop {
/// <summary>
/// QA (-rimcoopqamodscan): the automatic compatibility scan of every running mod, logged at startup next to
/// the verdict from RimCoop's list of checked mods, so the scan can be compared with the hand-checked ones.
/// </summary>
[StaticConstructorOnStartup]
static class ModScanReport {
 static ModScanReport() {
  if (!GenCommandLine.CommandLineArgPassed("rimcoopqamodscan")) return;
  foreach (var pack in LoadedModManager.RunningModsListForReading) {
   if (pack.IsOfficialMod || pack.PackageId.StartsWith("stickeers.rimcoop", StringComparison.OrdinalIgnoreCase)) continue;
   if (pack.assemblies.loadedAssemblies.Count == 0) continue;
   var listed = ModCompatBook.Table.Find(pack.PackageIdPlayerFacing, null);
   try {
    var clock = System.Diagnostics.Stopwatch.StartNew();
    var scan = ModScanner.Scan(pack);
    var verdict = ModCompatRules.Evaluate(null, false, true, scan);
    Log.Message("[RimCoop QA MODSCAN] " + pack.PackageIdPlayerFacing + " scan=" + verdict + " listed=" + (listed?.Status.ToString() ?? "-") +
     " roots=" + scan.Roots + " reached=" + scan.Reached + "/" + scan.Methods + " patches=" + scan.Patches + " windows=" + scan.Windows +
     " complete=" + scan.Complete + " fixed=" + scan.Fixed.Count + " risky=" + scan.Risky.Count + " ms=" + clock.ElapsedMilliseconds);
    foreach (var line in scan.Risky.Take(40)) Log.Message("[RimCoop QA MODSCAN]   " + pack.PackageIdPlayerFacing + " " + line);
   } catch (Exception e) {
    Log.Warning("[RimCoop QA MODSCAN] " + pack.PackageIdPlayerFacing + " failed: " + e);
   }
  }
 }
}
}
#endif
