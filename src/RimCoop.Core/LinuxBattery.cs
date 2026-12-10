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
 public static int ReadPercent(string root = PowerSupply) => Read(root).Percent;

 /// <summary>Level, power source and, when the kernel gives the figures, the time to empty or to full.</summary>
 public static PowerReading Read(string root = PowerSupply) {
  try {
   if (!Directory.Exists(root)) return PowerReading.None;
   foreach (var supply in Directory.GetDirectories(root).OrderBy(p => p, StringComparer.Ordinal)) {
    if (Value(supply, "type") != "Battery" || Value(supply, "scope") == "Device") continue;
    if (!int.TryParse(Value(supply, "capacity"), NumberStyles.None, CultureInfo.InvariantCulture, out int percent)) continue;
    string status = Value(supply, "status");
    var source = status == "Discharging" ? PowerSource.Battery : status == "Charging" ? PowerSource.Charging
     : status == "Full" ? PowerSource.Full : status == "Not charging" ? PowerSource.Plugged : PowerSource.Unknown;
    // a freshly calibrated battery can report slightly over 100
    return new PowerReading(Math.Min(percent, 100), source, Minutes(supply, source));
   }
  } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
  return PowerReading.None;
 }

 // Energy in µWh over power in µW, or charge in µAh over current in µA: either way, hours.
 static int Minutes(string supply, PowerSource source) {
  foreach (var (level, rate) in new[] { ("energy", "power_now"), ("charge", "current_now") }) {
   if (!Number(supply, level + "_now", out long now) || !Number(supply, rate, out long flow) || flow == 0) continue;
   long left = now;
   if (source == PowerSource.Charging) {
    if (!Number(supply, level + "_full", out long full)) continue;
    left = full - now;
   }
   return (int)Math.Min(left * 60 / Math.Abs(flow), int.MaxValue);
  }
  return -1;
 }

 static bool Number(string supply, string name, out long value) =>
  long.TryParse(Value(supply, name), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);

 static string Value(string supply, string name) {
  var file = Path.Combine(supply, name);
  try { return File.Exists(file) ? File.ReadAllText(file).Trim() : ""; }
  catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return ""; }
 }
}
}
