using System;
using System.Globalization;
using System.IO;
using System.Linq;

namespace RimCoop.Core {
/// <summary>The computer's battery on Linux (Steam Deck among them), read from sysfs.</summary>
public static class LinuxBattery {
 public const string PowerSupply = "/sys/class/power_supply";

 /// <summary>0..100, or -1 when there is no battery. Batteries of connected devices (a gamepad, a mouse)
 /// say "Device" in their scope and are skipped.</summary>
 public static int ReadPercent(string root = PowerSupply) {
  try {
   if (!Directory.Exists(root)) return -1;
   foreach (var supply in Directory.GetDirectories(root).OrderBy(p => p, StringComparer.Ordinal)) {
    if (Value(supply, "type") != "Battery" || Value(supply, "scope") == "Device") continue;
    if (int.TryParse(Value(supply, "capacity"), NumberStyles.None, CultureInfo.InvariantCulture, out int percent))
     return Math.Min(percent, 100);   // a freshly calibrated battery can report slightly over 100
   }
  } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
  return -1;
 }

 static string Value(string supply, string name) {
  var file = Path.Combine(supply, name);
  try { return File.Exists(file) ? File.ReadAllText(file).Trim() : ""; }
  catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return ""; }
 }
}
}
