using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RimCoop.Core {
/// <summary>
/// The first event of the desync journal (TickTraceBuffer: "operation.TTTTTTTTTT.JJ=b12/c3 +Def#id m0@x,z")
/// that happened differently on the host and on a guest. An object that appeared or disappeared is named with
/// its place; any other first difference (a job, a step, a call) is given as the journal line itself.
/// </summary>
public sealed class DesyncCause {
 /// <summary>'+' appeared, '-' disappeared, '*' another step of the game differed.</summary>
 public char Op;
 /// <summary>Def and map of the object; empty for '*'. Via: the journal line for '*'.</summary>
 public string Def = "", Map = "", Via = "";
 public int Tick, X, Z;
 /// <summary>"host" or "guest": the side the event happened on; "both" when each side had a different event.</summary>
 public string Side = "";
 /// <summary>The event ran outside the shared simulation (a window, the interface, a frame update).</summary>
 public bool OutsideSim;
 /// <summary>For Side "both": the other side's event at the same place in the journal.</summary>
 public string Other = "";

 const string Prefix = "operation.";
 const int MaxVia = 200;

 public static DesyncCause? Find(string host, string guest) {
  if (string.IsNullOrEmpty(host) || string.IsNullOrEmpty(guest)) return null;
  var h = Trace(host, out bool hPartial); var g = Trace(guest, out bool gPartial);
  if (h.Count == 0 || g.Count == 0) return null;
  // The journals are built at different moments, so their oldest ticks differ: compare what both still have.
  int first = Math.Max(h.Keys.Min(), g.Keys.Min());
  // A journal cut to fit the wire may have lost the start of its oldest tick.
  if (hPartial) first = Math.Max(first, h.Keys.Min() + 1);
  if (gPartial) first = Math.Max(first, g.Keys.Min() + 1);
  foreach (int tick in h.Keys.Union(g.Keys).Where(t => t >= first).OrderBy(t => t)) {
   var a = h.TryGetValue(tick, out var av) ? av : new List<string>();
   var b = g.TryGetValue(tick, out var bv) ? bv : new List<string>();
   for (int i = 0; i < Math.Max(a.Count, b.Count); i++) {
    string? x = i < a.Count ? a[i] : null, y = i < b.Count ? b[i] : null;
    if (x == y) continue;
    // One extra event on one side shifts the rest of the tick: name that event, not the pair.
    if (x != null && y != null) {
     if (i + 1 < b.Count && b[i + 1] == x) x = null;
     else if (i + 1 < a.Count && a[i + 1] == y) y = null;
    }
    var cause = Parse(tick, (x ?? y)!);
    if (x != null && y != null) { cause.Side = "both"; cause.Other = y; cause.OutsideSim |= Outside(y); }
    else cause.Side = x != null ? "host" : "guest";
    return cause;
   }
  }
  return null;
 }

 static bool Outside(string value) => value.EndsWith(" OUTSIDE-SIM", StringComparison.Ordinal) || value.Contains(" OUTSIDE-SIM ");

 /// <summary>Events by tick, without the batch and checkpoint stamp (each game counts its own).</summary>
 static Dictionary<int, List<string>> Trace(string detail, out bool partial) {
  partial = false;
  var ticks = new Dictionary<int, List<string>>();
  foreach (var line in detail.Split('\n')) {
   if (line == "operation.partial=1") { partial = true; continue; }
   // "operation." + 10 digits of the tick + "." + index + "=" + value
   if (!line.StartsWith(Prefix, StringComparison.Ordinal) || line.Length < 22 || line[20] != '.' ||
       !int.TryParse(line.Substring(10, 10), NumberStyles.None, CultureInfo.InvariantCulture, out int tick)) continue;
   int eq = line.IndexOf('=', 21);
   if (eq < 0 || line.Substring(21, eq - 21) == "overflow") continue;
   string value = line.Substring(eq + 1);
   int space = value.IndexOf(' ');
   if (space > 0 && value[0] == 'b' && value.IndexOf("/c", 0, space, StringComparison.Ordinal) > 0) value = value.Substring(space + 1);
   if (!ticks.TryGetValue(tick, out var list)) ticks[tick] = list = new List<string>();
   list.Add(value);
  }
  return ticks;
 }

 /// <summary>value "+Filth_Blood#77 m0@12,34 x1 OUTSIDE-SIM", or any other journal line.</summary>
 static DesyncCause Parse(int tick, string value) {
  var cause = new DesyncCause { Op = '*', Tick = tick, OutsideSim = Outside(value) };
  var parts = value.Split(' ');
  int id = parts[0].IndexOf('#'), at = parts.Length > 1 ? parts[1].IndexOf('@') : -1;
  if ((value[0] == '+' || value[0] == '-') && id > 1 && at > 1 && parts[1][0] == 'm') {
   var xz = parts[1].Substring(at + 1).Split(',');
   if (xz.Length == 2 && int.TryParse(xz[0], out int x) && int.TryParse(xz[1], out int z)) {
    cause.Op = value[0]; cause.Def = parts[0].Substring(1, id - 1); cause.Map = parts[1].Substring(1, at - 1);
    cause.X = x; cause.Z = z;
    return cause;
   }
  }
  cause.Via = value.Length > MaxVia ? value.Substring(0, MaxVia) + "…" : value;
  return cause;
 }

 /// <summary>A plain English line for the log.</summary>
 public override string ToString() =>
  "first differing event: " + (Op == '*' ? Via : Def + " " + (Op == '+' ? "appeared" : "disappeared") + " on map " + Map + " at " + X + "," + Z)
  + ", tick " + Tick + ", " + (Side == "both" ? "differently on each side (guest: " + Other + ")" : "only on the " + Side)
  + (OutsideSim ? ", outside the shared simulation" : "");
}
}
