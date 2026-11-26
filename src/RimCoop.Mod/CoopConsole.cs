using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace RimCoop {
/// <summary>
/// What the "Console" tab of the co-op window shows: every line RimCoop writes to its own log (the file
/// stays the full record), plus advice in plain words ("your connection is too slow: …") that the mod
/// adds when it recognises a known cause. Kept in memory only, newest last.
/// </summary>
internal static class CoopConsole {
 internal sealed class Entry {
  public DateTime Time;
  public string Category = "", Text = "";
  /// <summary>0 detail (orders, chat), 1 what happens (session, network, pauses), 2 problem or advice, 3 error.</summary>
  public int Level;
  public int Count = 1;
 }

 const int Max = 800;
 static readonly object gate = new object();
 static readonly List<Entry> entries = new List<Entry>();
 static readonly Dictionary<string, DateTime> adviceAt = new Dictionary<string, DateTime>();

 /// <summary>Raised on every change, so the window knows to scroll down.</summary>
 internal static volatile int Version;

 static int LevelOf(string category) {
  switch (category) {
   case "ERROR": return 3;
   case "WARN": case "HINT": case "REFUSED": case "DESYNC": return 2;
   case "SESSION": case "NET": case "PAUSE": return 1;
   default: return 0;
  }
 }

 /// <summary>Any thread. Called by the RimCoop log for each line it writes.</summary>
 internal static void Add(string category, string text) {
  if (string.IsNullOrWhiteSpace(text)) return;
  lock (gate) {
   string body = text.TrimEnd();
   var last = entries.Count > 0 ? entries[entries.Count - 1] : null;
   if (last != null && last.Category == category && last.Text == body) { last.Count++; last.Time = DateTime.Now; Version++; return; }
   entries.Add(new Entry { Time = DateTime.Now, Category = category, Text = body, Level = LevelOf(category) });
   if (entries.Count > Max) entries.RemoveRange(0, entries.Count - Max);
   Version++;
  }
 }

 /// <summary>
 /// Advice in plain words. The same advice (same code) is shown again only after the cooldown, so a problem
 /// that keeps happening does not bury the console.
 /// </summary>
 internal static void Advise(string code, string text, double cooldownSeconds = 60) {
  lock (gate) {
   if (adviceAt.TryGetValue(code, out var at) && (DateTime.Now - at).TotalSeconds < cooldownSeconds) return;
   adviceAt[code] = DateTime.Now;
  }
  CoopLog.Write("HINT", text);
 }

 internal static List<Entry> Snapshot(int minLevel) {
  lock (gate) return entries.Where(e => e.Level >= minLevel).Select(e => new Entry { Time = e.Time, Category = e.Category, Text = e.Text, Level = e.Level, Count = e.Count }).ToList();
 }

 internal static void Clear() { lock (gate) { entries.Clear(); Version++; } }

 internal static string AsText(IEnumerable<Entry> list) {
  var sb = new StringBuilder();
  foreach (var e in list) sb.Append(e.Time.ToString("HH:mm:ss", CultureInfo.InvariantCulture)).Append(' ').Append(e.Category).Append(": ").Append(e.Text).Append(e.Count > 1 ? " (×" + e.Count + ")" : "").Append('\n');
  return sb.ToString();
 }
}
}
