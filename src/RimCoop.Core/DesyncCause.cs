using System;
using System.Collections.Generic;
using System.Linq;

namespace RimCoop.Core {
/// <summary>
/// The first event of the object journal (ThingTrace: "mapN.trace.TTTTTTTT.SSS=+Def@x,z ... via A<B")
/// that happened differently on the host and on a guest. Found only when both breakdowns carry the
/// journal and it is complete; otherwise there is no exact cause and the window keeps the general advice.
/// </summary>
public sealed class DesyncCause {
 /// <summary>'+' appeared, '-' disappeared, '^' filth thickened, 'v' filth thinned.</summary>
 public char Op;
 public string Def = "", Map = "", Via = "";
 public int Tick, X, Z;
 /// <summary>"host" or "guest": the side the event happened on; "both" when each side had a different event.</summary>
 public string Side = "";
 /// <summary>The event ran outside the shared simulation (a window, the interface, a frame update).</summary>
 public bool OutsideSim;
 /// <summary>For Side "both": the other side's event at the same place in the journal.</summary>
 public string Other = "";

 const string Marker = ".trace.";

 public static DesyncCause? Find(string host, string guest) {
  if (string.IsNullOrEmpty(host) || string.IsNullOrEmpty(guest)) return null;
  var h = Trace(host, out bool hFull); var g = Trace(guest, out bool gFull);
  if (h == null || g == null) return null;
  // By tick (and the place within it) first: sorted as whole keys, map10 would come before map2 whatever the time.
  foreach (var key in h.Keys.Union(g.Keys).OrderBy(k => k.Substring(k.IndexOf(Marker, StringComparison.Ordinal)), StringComparer.Ordinal).ThenBy(k => k, StringComparer.Ordinal)) {
   h.TryGetValue(key, out var hv); g.TryGetValue(key, out var gv);
   // The method chain is left out of the comparison: the JIT may inline differently on another system.
   if (Event(hv) == Event(gv)) continue;
   // A cut-off journal cannot tell "missing" from "not recorded".
   if (hFull && hv == null || gFull && gv == null) return null;
   var c = hv != null ? Parse(key, hv) : Parse(key, gv!);
   if (c == null) return null;
   if (hv != null && gv != null) {
    var o = Parse(key, gv);
    c.Side = "both"; c.Other = gv;
    c.OutsideSim |= o != null && o.OutsideSim;
   } else c.Side = hv != null ? "host" : "guest";
   return c;
  }
  return null;
 }

 static string? Event(string? value) {
  if (value == null) return null;
  int via = value.IndexOf(" via ", StringComparison.Ordinal);
  return via < 0 ? value : value.Substring(0, via);
 }

 static Dictionary<string, string>? Trace(string detail, out bool full) {
  full = false;
  var map = new Dictionary<string, string>(StringComparer.Ordinal);
  foreach (var line in detail.Split('\n')) {
   if (line.StartsWith("trace.full=", StringComparison.Ordinal)) { full = true; continue; }
   if (line.StartsWith("trace.error=", StringComparison.Ordinal)) return null;
   int eq = line.IndexOf('=');
   if (eq < 0) continue;
   string key = line.Substring(0, eq);
   if (key.IndexOf(Marker, StringComparison.Ordinal) < 0) continue;
   map[key] = line.Substring(eq + 1);
  }
  return map;
 }

 /// <summary>key "map0.trace.00008012.003", value "+Filth_Blood@12,34 x1 OUTSIDE-SIM via A.B<C.D".</summary>
 public static DesyncCause? Parse(string key, string value) {
  try {
   int m = key.IndexOf(Marker, StringComparison.Ordinal);
   string map = key.Substring(0, m).Replace("map", "");
   string rest = key.Substring(m + Marker.Length);
   int tick = int.Parse(rest.Split('.')[0]);
   if (value.Length < 2) return null;
   char op = value[0];
   int at = value.IndexOf('@');
   if (at < 2) return null;
   string def = value.Substring(1, at - 1);
   int space = value.IndexOf(' ', at);
   string cell = space < 0 ? value.Substring(at + 1) : value.Substring(at + 1, space - at - 1);
   var xz = cell.Split(',');
   int via = value.IndexOf(" via ", StringComparison.Ordinal);
   return new DesyncCause {
    Op = op, Def = def, Map = map, Tick = tick, X = int.Parse(xz[0]), Z = int.Parse(xz[1]),
    OutsideSim = value.IndexOf(" OUTSIDE-SIM", StringComparison.Ordinal) >= 0,
    Via = via < 0 ? "" : value.Substring(via + 5),
   };
  } catch { return null; }
 }

 /// <summary>A plain English line for the log.</summary>
 public override string ToString() =>
  "first differing event: " + Def + " " + (Op == '+' ? "appeared" : Op == '-' ? "disappeared" : Op == '^' ? "thickened" : "thinned")
  + " on map " + Map + " at " + X + "," + Z + ", tick " + Tick + ", " + (Side == "both" ? "differently on each side (guest: " + Other + ")" : "only on the " + Side)
  + (OutsideSim ? ", outside the shared simulation" : "") + (Via.Length > 0 ? ", via " + Via : "");
}
}
