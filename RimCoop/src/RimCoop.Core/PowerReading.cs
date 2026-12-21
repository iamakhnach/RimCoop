using System.Globalization;
using System.Text.RegularExpressions;

namespace RimCoop.Core {
/// <summary>Where the computer's power comes from.</summary>
public enum PowerSource { Unknown, Battery, Charging, Plugged, Full }

/// <summary>What the operating system says about the battery.</summary>
public readonly struct PowerReading {
 /// <summary>0..100, or -1 when there is no battery or no level.</summary>
 public readonly int Percent;
 public readonly PowerSource Source;
 /// <summary>Minutes until empty (on battery) or until full (charging); -1 when the system gives no estimate.</summary>
 public readonly int Minutes;

 public PowerReading(int percent, PowerSource source = PowerSource.Unknown, int minutes = -1) {
  Percent = percent >= 0 && percent <= 100 ? percent : -1;
  Source = Percent < 0 ? PowerSource.Unknown : source;
  Minutes = Source == PowerSource.Battery || Source == PowerSource.Charging ? (minutes > 0 && minutes < 100 * 60 ? minutes : -1) : -1;
 }

 public static PowerReading None => new PowerReading(-1);

 static readonly Regex MacBattery = new Regex(@"(?m)^\s*-InternalBattery[^\r\n]*?\s(\d{1,3})%;([^\r\n]*)");
 static readonly Regex MacTime = new Regex(@"(\d{1,2}):(\d{2}) remaining");

 /// <summary>The output of macOS "pmset -g batt".</summary>
 public static PowerReading FromPmset(string output) {
  var battery = MacBattery.Match(output);
  if (!battery.Success) return None;
  int percent = int.Parse(battery.Groups[1].Value, CultureInfo.InvariantCulture);
  string rest = battery.Groups[2].Value.Trim();
  string state = rest.Split(';')[0].Trim();
  var source = state == "discharging" ? PowerSource.Battery
   : state == "charging" || state == "finishing charge" ? PowerSource.Charging
   : state == "charged" ? PowerSource.Full
   : output.Contains("'AC Power'") ? PowerSource.Plugged
   : PowerSource.Unknown;
  var time = MacTime.Match(rest);
  int minutes = time.Success ? int.Parse(time.Groups[1].Value, CultureInfo.InvariantCulture) * 60 + int.Parse(time.Groups[2].Value, CultureInfo.InvariantCulture) : -1;
  return new PowerReading(percent, source, minutes);
 }

 /// <summary>The fields of Windows' SYSTEM_POWER_STATUS.</summary>
 public static PowerReading FromWindows(byte acLine, byte flags, byte percent, uint secondsLeft) {
  // 128: "no system battery"; 255: the flags are unknown.
  if (flags != 255 && (flags & 128) != 0) return None;
  bool charging = flags != 255 && (flags & 8) != 0;
  var source = charging ? PowerSource.Charging
   : acLine == 1 ? (percent == 100 ? PowerSource.Full : PowerSource.Plugged)
   : acLine == 0 ? PowerSource.Battery
   : PowerSource.Unknown;
  // Windows only estimates the time to empty; unknown is all bits set.
  int minutes = source == PowerSource.Battery && secondsLeft != uint.MaxValue ? (int)(secondsLeft / 60) : -1;
  return new PowerReading(percent, source, minutes);
 }
}
}
