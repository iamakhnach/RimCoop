using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RimCoop.Core {
/// <summary>
/// What differs between the host's and a guest's state breakdown, and whether all of it can be copied from
/// the host without a resync. Anything not named here blocks the repair: an unknown difference means the two
/// simulations went apart in a way that copying values does not undo.
/// </summary>
public sealed class DesyncClass {
 public bool Repairable;
 /// <summary>Why not, in one word for the statistics ("" when repairable).</summary>
 public string Blocker = "";
 /// <summary>Kinds of state that differ, for the statistics.</summary>
 public readonly SortedSet<string> Parts = new SortedSet<string>(StringComparer.Ordinal);
 public bool Research;
 /// <summary>Breakdown keys ("settings.…") of the setting objects that differ.</summary>
 public readonly List<string> Settings = new List<string>();
 /// <summary>Maps (uniqueID) whose filth layer or designations differ.</summary>
 public readonly SortedSet<int> Filth = new SortedSet<int>(), Designations = new SortedSet<int>();
 /// <summary>Zones and areas that differ: (map uniqueID, zone or area ID).</summary>
 public readonly SortedSet<(int map, int id)> Zones = new SortedSet<(int, int)>(), Areas = new SortedSet<(int, int)>();

 public static DesyncClass Of(string host, string guest, Func<string, bool> isFilth) {
  var result = new DesyncClass();
  if (string.IsNullOrEmpty(host) || string.IsNullOrEmpty(guest)) { result.Block("no-breakdown"); return result; }
  var h = Lines(host); var g = Lines(guest);
  if (h.ContainsKey("digest.partial") || g.ContainsKey("digest.partial") || h.ContainsKey("detail.error") || g.ContainsKey("detail.error")) result.Block("partial-breakdown");
  bool rand = false, otherIds = false, thingId = false;
  var changedMaps = new SortedSet<int>(); var explained = new HashSet<int>();
  foreach (var key in h.Keys.Union(g.Keys).OrderBy(k => k, StringComparer.Ordinal)) {
   h.TryGetValue(key, out var hv); g.TryGetValue(key, out var gv);
   if (hv == gv || Diagnostic(key)) continue;
   if (key == "colony.rand") { rand = true; result.Parts.Add("rand"); continue; }
   if (key == "colony.research") { result.Research = true; result.Parts.Add("research"); continue; }
   if (key == "colony.settings") continue;
   if (key == "colony.ids") {
    var hi = Ids(hv); var gi = Ids(gv);
    foreach (var name in hi.Keys.Union(gi.Keys)) {
     // Each player can receive local notices between shared ticks. Their IDs are only for the message UI.
     if (name == "Message") continue;
     hi.TryGetValue(name, out var a); gi.TryGetValue(name, out var b);
     if (a == b) continue;
     if (name == "Thing") thingId = true; else otherIds = true;
    }
    continue;
   }
   if (key.StartsWith("settings.", StringComparison.Ordinal)) {
    result.Parts.Add("settings");
    if (hv == null || gv == null) result.Block("settings-object"); else result.Settings.Add(key);
    continue;
   }
   if (!MapKey(key, out int map, out string rest)) { result.Parts.Add(key); result.Block("state"); continue; }
   if (rest == "hash" || rest == "hash.things") { changedMaps.Add(map); continue; }
   if (rest.StartsWith("things.", StringComparison.Ordinal)) {
    if (isFilth(rest.Substring(7))) { result.Parts.Add("filth"); result.Filth.Add(map); explained.Add(map); }
    else { result.Parts.Add("things"); result.Block("things"); }
    continue;
   }
   if (rest.StartsWith("designations.", StringComparison.Ordinal)) { result.Parts.Add("designations"); result.Designations.Add(map); explained.Add(map); continue; }
   bool zone = rest.StartsWith("zone.", StringComparison.Ordinal);
   if (zone || rest.StartsWith("area.", StringComparison.Ordinal)) {
    result.Parts.Add(zone ? "zones" : "areas");
    string id = zone ? rest.Substring(5) : rest.Substring(rest.LastIndexOf('/') + 1);
    // A zone or an area that exists on one side only is not created by the repair.
    if (hv == null || gv == null || !int.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number)) { result.Block(zone ? "zone-missing" : "area-missing"); continue; }
    (zone ? result.Zones : result.Areas).Add((map, number)); explained.Add(map);
    continue;
   }
   result.Parts.Add(rest.Split('.')[0]); result.Block(rest.StartsWith("pawn.", StringComparison.Ordinal) || rest == "hash.pawns" ? "pawns" : "state");
  }
  // A map whose hash differs with nothing in the breakdown to copy.
  if (changedMaps.Any(map => !explained.Contains(map))) result.Block("unexplained-map");
  // Another counter moved on one side only: something ran there that the digest does not see.
  if (otherIds) { result.Parts.Add("ids"); result.Block("ids"); }
  if (thingId && result.Filth.Count == 0) { result.Parts.Add("ids"); result.Block("ids"); }
  bool anything = result.Research || result.Settings.Count > 0 || result.Filth.Count > 0 || result.Designations.Count > 0 || result.Zones.Count > 0 || result.Areas.Count > 0;
  if (!anything) result.Block(rand ? "rand-only" : "nothing-to-copy");
  result.Repairable = result.Blocker.Length == 0;
  return result;
 }

 void Block(string why) { if (Blocker.Length == 0) Blocker = why; }

 // The journals of past events say how the games went apart; they are not state.
 static bool Diagnostic(string key) => key.StartsWith("operation.", StringComparison.Ordinal) || key.StartsWith("trace.", StringComparison.Ordinal)
  || key.Contains(".trace.") || key.Contains(".state.");

 static bool MapKey(string key, out int map, out string rest) {
  map = 0; rest = "";
  int dot = key.IndexOf('.');
  if (dot < 4 || !key.StartsWith("map", StringComparison.Ordinal) || !int.TryParse(key.Substring(3, dot - 3), NumberStyles.Integer, CultureInfo.InvariantCulture, out map)) return false;
  rest = key.Substring(dot + 1);
  return true;
 }

 static Dictionary<string, string> Ids(string? value) {
  var result = new Dictionary<string, string>(StringComparer.Ordinal);
  foreach (var part in (value ?? "").Split(' ')) { int colon = part.LastIndexOf(':'); if (colon > 0) result[part.Substring(0, colon)] = part.Substring(colon + 1); }
  return result;
 }

 static Dictionary<string, string> Lines(string detail) {
  var map = new Dictionary<string, string>(StringComparer.Ordinal);
  foreach (var line in detail.Split('\n')) { if (line.Length == 0) continue; int eq = line.IndexOf('='); map[eq < 0 ? line : line.Substring(0, eq)] = eq < 0 ? "" : line.Substring(eq + 1); }
  return map;
 }
}
}
