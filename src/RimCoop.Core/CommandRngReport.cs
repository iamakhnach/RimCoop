using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace RimCoop.Core {
 /// <summary>The first command whose random-number use differs between the host's and the guest's desync traces.
 /// Each shared command is journalled twice ("command #id … rng=before" and "command-done #id … rng=after draws=n");
 /// this reads both journals and names the command, so a desync points at one order, not at a window of ticks.</summary>
 public sealed class CommandRngVerdict {
  public bool Found;
  public int Tick;
  public long Id;
  public string Action = "";
  public string Def = "";
  /// <summary>True when the streams already differed before the command started (it is a victim, not the cause).</summary>
  public bool DifferedBefore;
  public string Summary = "";
 }

 public static class CommandRngReport {
  static readonly Regex Start = new Regex(@"^operation\.(\d{10})\.\d+=\S+ command #(\d+) (\S+) .*?rng=(\d+:\d+)", RegexOptions.CultureInvariant);
  static readonly Regex Done = new Regex(@"^operation\.\d{10}\.\d+=\S+ command-done #(\d+) def=(\S*) rng=(\d+:\d+) draws=(-?\d+)", RegexOptions.CultureInvariant);

  sealed class Entry { internal int Tick; internal long Id; internal string Action = "", Def = "", Before = "", After = ""; internal long Draws; internal bool HasAfter; }

  static Dictionary<long, Entry> Parse(string trace) {
   var map = new Dictionary<long, Entry>();
   foreach (var line in trace.Split('\n')) {
    var s = Start.Match(line);
    if (s.Success) {
     long id = long.Parse(s.Groups[2].Value, CultureInfo.InvariantCulture);
     map[id] = new Entry { Tick = int.Parse(s.Groups[1].Value, CultureInfo.InvariantCulture), Id = id, Action = s.Groups[3].Value, Before = s.Groups[4].Value };
     continue;
    }
    var d = Done.Match(line);
    if (!d.Success) continue;
    long doneId = long.Parse(d.Groups[1].Value, CultureInfo.InvariantCulture);
    if (!map.TryGetValue(doneId, out var e)) continue;
    e.Def = d.Groups[2].Value; e.After = d.Groups[3].Value; e.HasAfter = true;
    e.Draws = long.Parse(d.Groups[4].Value, CultureInfo.InvariantCulture);
   }
   return map;
  }

  /// <summary>Compares the commands both traces hold, oldest first.</summary>
  public static CommandRngVerdict Analyze(string hostTrace, string guestTrace) {
   var host = Parse(hostTrace ?? ""); var guest = Parse(guestTrace ?? "");
   var shared = host.Keys.Where(guest.ContainsKey).OrderBy(id => host[id].Tick).ThenBy(id => id).ToList();
   if (shared.Count == 0)
    return new CommandRngVerdict { Summary = "No command appears in both traces (the trace window held none): the RNG use of commands cannot be compared." };
   foreach (var id in shared) {
    Entry h = host[id], g = guest[id];
    string what = "command #" + id + " " + h.Action + (h.Def.Length > 0 ? " " + h.Def : "") + " at tick " + h.Tick;
    if (h.Before != g.Before)
     return new CommandRngVerdict { Found = true, Tick = h.Tick, Id = id, Action = h.Action, Def = h.Def, DifferedBefore = true,
      Summary = what + ": the RNG already differed before it started (host " + h.Before + ", guest " + g.Before + "). The cause is earlier, in the ticks or commands before it." };
    if (h.HasAfter && g.HasAfter && (h.After != g.After || h.Draws != g.Draws))
     return new CommandRngVerdict { Found = true, Tick = h.Tick, Id = id, Action = h.Action, Def = h.Def,
      Summary = what + " is the first to use the RNG differently: host drew " + h.Draws + " (to " + h.After + "), guest drew " + g.Draws + " (to " + g.After + ")." };
   }
   return new CommandRngVerdict { Summary = "The RNG agrees across all " + shared.Count + " commands both traces hold (ticks " + host[shared[0]].Tick + " to " + host[shared[shared.Count - 1]].Tick + "): the difference is not in how commands use the RNG." };
  }
 }
}
