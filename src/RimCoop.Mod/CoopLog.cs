using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using RimCoop.Core;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// RimCoop's own log, one file per game launch in &lt;save data&gt;/RimCoop/Logs, written so a person can follow it:
/// every line has the time, the game tick, this player's role and a category. It gets
///  - what the session does: hosting, joining, players arriving and leaving, loading, pauses, resyncs;
///  - every order as every computer applied it (who, what, on which pawn/thing, where) and how it ended;
///  - every refusal a player saw, with its reason;
///  - every warning, error and exception of the game or any mod, with its stack and what was happening;
///  - desyncs with the breakdown of what differed;
///  - a summary at the end of each session (orders, failures, refusals, errors, desyncs).
/// Player.log stays as it is; this file is the short, readable version to send when something goes wrong.
/// </summary>
internal static class CoopLog {
 static readonly object gate = new object();
 static StreamWriter? writer;
 static string folder = "", path = "";
 const int KeepFiles = 20;

 // Read on any thread (Unity log callbacks, the Steam thread): plain fields set on the main thread.
 static volatile int tick = -1;
 static volatile string role = "MENU";
 static volatile string lastOrder = "";

 // Counters of the current session.
 static int orders, failedOrders, refusals, warnings, errors, desyncs, resyncs;
 static DateTime sessionStart;
 static string sessionRole = "";

 // A message repeated every frame is written once, then "repeated N times".
 static string lastLine = "";
 static int repeats;
 static DateTime repeatSince;

 internal static string Folder => folder;
 internal static string FilePath => path;
 internal static (int desyncs, int resyncs) SyncCounts { get { lock (gate) return (desyncs, resyncs); } }

 internal static void Init() {
  try {
   folder = Path.Combine(GenFilePaths.SaveDataFolderPath, "RimCoop", "Logs");
   Directory.CreateDirectory(folder);
   foreach (var old in new DirectoryInfo(folder).GetFiles("RimCoop *.log").OrderByDescending(f => f.LastWriteTimeUtc).Skip(KeepFiles - 1)) { try { old.Delete(); } catch { } }
   path = Path.Combine(folder, "RimCoop " + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture) + ".log");
   writer = new StreamWriter(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite), new UTF8Encoding(false)) { AutoFlush = true };
   Application.logMessageReceivedThreaded += OnUnityLog;
   Raw("RimCoop log — " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
   Raw("Format: time | game tick | role (HOST, GUEST, MENU) | category | message");
   Raw("Categories: SESSION, NET, ORDER, REFUSED, PAUSE, DESYNC, CHAT, MOD (other RimCoop notes), WARN, HINT (advice), ERROR");
   Raw(new string('-', 100));
  } catch (Exception e) { writer = null; Log.Warning("[RimCoop] Could not open the RimCoop log file: " + e.Message); }
 }

 /// <summary>Main thread, every frame: the tick and role the other threads stamp on their lines.</summary>
 static float nextStats;

 internal static void Frame() {
  try {
   if (Time.realtimeSinceStartup >= nextStats) { nextStats = Time.realtimeSinceStartup + 60f; Stats(); }
   tick = Current.ProgramState == ProgramState.Playing && Find.TickManager != null ? Find.TickManager.TicksGame : -1;
   role = Session.Hosting ? "HOST" : Session.Connected || Session.LockstepIsGuest ? "GUEST" : "MENU";
  } catch { }
  lock (gate) { if (repeats > 0 && (DateTime.Now - repeatSince).TotalSeconds > 10) FlushRepeats(); }
 }

 static void Raw(string line) { try { writer?.WriteLine(line); } catch { } }

 static void FlushRepeats() {
  if (repeats > 0) Raw("                                   … the line above repeated " + repeats + " more time" + (repeats == 1 ? "" : "s"));
  repeats = 0;
 }

 /// <summary>Writes one line (or a block: further lines are indented under the first).</summary>
 internal static void Write(string category, string text) => Write(category, text, true);

 static void Write(string category, string text, bool toConsole) {
  if (writer == null || string.IsNullOrEmpty(text)) return;
  lock (gate) {
   string body = text.TrimEnd();
   if (body == lastLine) { if (repeats == 0) repeatSince = DateTime.Now; repeats++; return; }
   FlushRepeats();
   lastLine = body;
   string t = tick >= 0 ? tick.ToString(CultureInfo.InvariantCulture) : "-";
   string head = DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + " | " + t.PadLeft(8) + " | " + role.PadRight(5) + " | " + category.PadRight(8) + " | ";
   var lines = body.Replace("\r", "").Split('\n');
   Raw(head + lines[0]);
   if (toConsole) CoopConsole.Add(category, body);
   string indent = new string(' ', head.Length);
   for (int i = 1; i < lines.Length; i++) Raw(indent + lines[i]);
  }
 }

 // ---- everything Unity logs ----

 static void OnUnityLog(string condition, string stack, LogType type) {
  if (string.IsNullOrEmpty(condition)) return;
  if (condition.StartsWith("[RimCoop QA", StringComparison.Ordinal)) return;
  bool ours = condition.StartsWith("[RimCoop]", StringComparison.Ordinal);
  string text = ours ? condition.Substring(9).TrimStart() : condition;
  if (type == LogType.Log) {
   if (!ours) return;   // the game's own notes stay in Player.log
   Write(Category(text), text);
   return;
  }
  bool error = type == LogType.Error || type == LogType.Exception || type == LogType.Assert;
  if (error && !ours && Session.InSimulation) ThingTrace.RecordError(condition);
  lock (gate) { if (error) errors++; else warnings++; if (text.StartsWith("DESYNC", StringComparison.Ordinal)) desyncs++; }
  var sb = new StringBuilder(text);
  if (error) {
   if (!string.IsNullOrEmpty(stack)) sb.Append('\n').Append(Trim(stack, 12));
   string order = lastOrder;
   if (order.Length > 0) sb.Append("\nlast order applied: ").Append(order);
   sb.Append("\nin shared simulation: ").Append(Session.InSimulation ? "yes" : "no");
  }
  bool desync = ours && IsDesyncText(text);
  // The file keeps everything; the console tab shows only what RimCoop itself said or threw, so other
  // mods' and the game's own warnings (translations, missing attributes…) do not look like RimCoop problems.
  Write(desync ? "DESYNC" : error ? "ERROR" : "WARN", sb.ToString(), ours || ThrownByRimCoop(stack));
 }

 /// <summary>True when the first real frame of the stack (past the logging calls) is RimCoop code.</summary>
 static bool ThrownByRimCoop(string stack) {
  if (string.IsNullOrEmpty(stack)) return false;
  foreach (var raw in stack.Replace("\r", "").Split('\n')) {
   string l = raw.Trim();
   if (l.Length == 0 || l.StartsWith("UnityEngine.", StringComparison.Ordinal) || l.StartsWith("Verse.Log", StringComparison.Ordinal) || l.StartsWith("System.Environment", StringComparison.Ordinal) || l.StartsWith("RimCoop.CoopLog", StringComparison.Ordinal)) continue;
   if (l.StartsWith("at ", StringComparison.Ordinal)) l = l.Substring(3);
   return l.StartsWith("RimCoop.", StringComparison.Ordinal) || l.StartsWith("Multiplayer.", StringComparison.Ordinal);
  }
  return false;
 }

 /// <summary>A line about a desync or the stop that follows it: the console shows these together, in purple.</summary>
 internal static bool IsDesyncText(string text) =>
  text.StartsWith("DESYNC", StringComparison.Ordinal) || text.StartsWith("Desync", StringComparison.Ordinal) || text.StartsWith("Resync", StringComparison.Ordinal) || text.StartsWith("No desync", StringComparison.Ordinal)
  || text.StartsWith("Lockstep fault", StringComparison.Ordinal) || text.Contains("mismatch at tick") || text.Contains("Shared simulation is stopped");

 static string Category(string text) {
  if (IsDesyncText(text)) return "DESYNC";
  if (text.StartsWith("Refused:", StringComparison.Ordinal)) { lock (gate) refusals++; return "REFUSED"; }
  if (text.StartsWith("Chat ", StringComparison.Ordinal)) return "CHAT";
  if (text.StartsWith("Game held", StringComparison.Ordinal) || text.StartsWith("Game no longer held", StringComparison.Ordinal) || text.StartsWith("Lockstep paused", StringComparison.Ordinal) || text.StartsWith("Lockstep resumed", StringComparison.Ordinal)) return "PAUSE";
  if (text.StartsWith("Resync", StringComparison.Ordinal) || text.StartsWith("Desync", StringComparison.Ordinal) || text.StartsWith("No desync", StringComparison.Ordinal)) return "DESYNC";
  if (text.StartsWith("Compatibility", StringComparison.Ordinal) || text.StartsWith("Steam", StringComparison.Ordinal) || text.StartsWith("Could not connect", StringComparison.Ordinal) || text.StartsWith("Host compatibility", StringComparison.Ordinal)) return "NET";
  return "MOD";
 }

 static string Trim(string stack, int maxLines) {
  var lines = stack.Replace("\r", "").Split('\n').Where(l => l.Trim().Length > 0).ToList();
  if (lines.Count <= maxLines) return string.Join("\n", lines.Select(l => "  " + l.Trim()));
  return string.Join("\n", lines.Take(maxLines).Select(l => "  " + l.Trim())) + "\n  … " + (lines.Count - maxLines) + " more frames in Player.log";
 }

 /// <summary>Once a minute in a session: traffic and queues per connection, game speed.</summary>
 static void Stats() {
  string net = Session.NetStats();
  if (net.Length > 0) Write("NET", net);
 }

 /// <summary>Appends only confirmed digest mismatches, independently of Unity's log callback.</summary>
 internal static void RecordDesync(int gameTick, long checkpoint, string peer, string hostDigest,
  string guestDigest, IReadOnlyList<string> details) {
  if (path.Length == 0) return;
  string reportPath = Path.Combine(folder, Path.GetFileNameWithoutExtension(path) + " Desyncs.md");
  try {
   lock (gate) {
    bool first = !File.Exists(reportPath);
    using (var report = new StreamWriter(new FileStream(reportPath, FileMode.Append, FileAccess.Write, FileShare.Read), new UTF8Encoding(false))) {
     if (report.BaseStream.Length == 0) report.WriteLine("# RimCoop — рассинхроны");
     report.WriteLine();
     report.WriteLine("## Тик " + gameTick + " · checkpoint " + checkpoint + " · " + peer);
     report.WriteLine();
     report.WriteLine(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
     report.WriteLine();
     report.WriteLine("    host  " + hostDigest);
     report.WriteLine("    guest " + guestDigest);
     foreach (var detail in details)
      foreach (var line in detail.Replace("\r", "").Split('\n')) report.WriteLine("    " + line);
    }
    if (first)
     foreach (var old in new DirectoryInfo(folder).GetFiles("RimCoop * Desyncs.md")
      .Where(file => file.FullName != reportPath).OrderByDescending(file => file.LastWriteTimeUtc).Skip(KeepFiles - 1)) {
      try { old.Delete(); } catch { }
     }
   }
  } catch (Exception e) { Log.Warning("[RimCoop] Could not write the desync report: " + e.Message); }
 }

 internal static void ResyncCompleted(int checkpointTick, int peers, string reason) {
  lock (gate) resyncs++;
  Write("DESYNC", "Resync completed at tick " + checkpointTick + " with " + peers + " client(s): " + reason);
 }

 // ---- sessions ----

 internal static void SessionStarted(string role, string detail) {
  DevJournal.Reset();
  lock (gate) { orders = failedOrders = refusals = warnings = errors = desyncs = resyncs = 0; }
  sessionStart = DateTime.Now; sessionRole = role;
  Raw(new string('=', 100));
  Write("SESSION", role + " — " + detail);
  Write("SESSION", Machine());
 }

 internal static void SessionEnded(string why) {
  if (sessionRole.Length == 0) return;
  var span = DateTime.Now - sessionStart;
  Write("SESSION", "Session ended (" + why + ") after " + (int)span.TotalMinutes + " min " + span.Seconds + " s.\n"
   + "orders applied: " + orders + ", did not apply: " + failedOrders + ", refusals shown: " + refusals + "\n"
   + "desyncs: " + desyncs + ", resyncs: " + resyncs + ", errors: " + errors + ", warnings: " + warnings);
  Raw(new string('=', 100));
  sessionRole = "";
 }

 /// <summary>Every launch, not only a session: a log with a mod error must say which mods ran.</summary>
 internal static void ModList() {
  try {
   var mods = LoadedModManager.RunningModsListForReading;
   Write("MOD", "Mods in load order (" + mods.Count + "): " + string.Join(", ", mods.Select(m => m.PackageId)));
  } catch (Exception e) { Write("MOD", "Mods in load order: not read (" + e.GetType().Name + ")"); }
 }

 static string Machine() {
  var sb = new StringBuilder();
  try {
   sb.Append("RimCoop protocol ").Append(Wire.Version);
   var mod = LoadedModManager.RunningModsListForReading.FirstOrDefault(m => m.PackageId.Equals("stickeers.rimcoop", StringComparison.OrdinalIgnoreCase));
   if (mod != null) sb.Append(", mod ").Append(mod.ModMetaData?.ModVersion ?? "?");
   sb.Append("\ngame ").Append(VersionControl.CurrentVersionStringWithRev).Append(", ").Append(SystemInfo.operatingSystem).Append(", ").Append(SystemInfo.processorType);
   sb.Append("\nlanguage ").Append(LanguageDatabase.activeLanguage?.FriendlyNameEnglish ?? "?").Append(", player name \"").Append(Session.PlayerName).Append('"');
   sb.Append(", Steam ").Append(SteamTransport.Available ? "on" : "off");
   sb.Append("\nmods: ").Append(string.Join(", ", LoadedModManager.RunningModsListForReading.Select(m => m.PackageId)));
  } catch (Exception e) { sb.Append(" (" + e.GetType().Name + ")"); }
  return sb.ToString();
 }

 // ---- orders ----

 /// <summary>An order as this computer applied it, and how it ended.</summary>
 internal static void Order(Intent c, string? result) {
  string text;
  try { text = Describe(c); } catch (Exception e) { text = c.Action + " (" + e.GetType().Name + ")"; }
  lastOrder = text;
  lock (gate) { orders++; if (result != null) failedOrders++; }
  Write("ORDER", text + (result == null ? " → ok" : " → DID NOT APPLY: " + result));
 }

 internal static string Describe(Intent c) {
  var sb = new StringBuilder();
  sb.Append(Session.ScopeName(c.Scope)).Append(": ").Append(c.Action);
  if (c.Action == ActionKind.Dialog) { try { sb.Append(' ').Append(((DialogSync.Op)c.Value).ToString()); } catch { sb.Append(" op ").Append(c.Value); } }
  else if (c.Value != 0) sb.Append(" value=").Append(c.Value);
  if (c.Pawn > 0) sb.Append(" | ").Append(Thing(c.Pawn));
  if (c.Def.Length > 0) sb.Append(" | ").Append(Short(c.Def, 80));
  if (c.Stuff.Length > 0) sb.Append(" / ").Append(Short(c.Stuff, 60));
  if (c.X != 0 || c.Z != 0) sb.Append(" | at ").Append(c.X).Append(',').Append(c.Z);
  if (c.Target > 0) sb.Append(" | target ").Append(Thing(c.Target));
  if (c.Map.Length > 0) sb.Append(" | map ").Append(c.Map);
  // A chat message is its option: the log is handed to other people, what players say stays out of it.
  if (c.Option.Length > 0 && !(c.Action == ActionKind.Dialog && c.Value == (int)DialogSync.Op.Chat)) sb.Append(" | ").Append(Short(c.Option, 120));
  return sb.ToString();
 }

 static string Thing(int id) {
  try {
   var t = EditAddress.FindThing(id);
   return t == null ? "#" + id : t.LabelShortCap + " #" + id;
  } catch { return "#" + id; }
 }

 static string Short(string text, int max) {
  var clean = new string(text.Select(ch => char.IsControl(ch) ? '·' : ch).ToArray());
  return clean.Length <= max ? clean : clean.Substring(0, max) + "…(" + clean.Length + ")";
 }

 internal static void OpenFolder() {
  try { Application.OpenURL("file://" + folder.Replace('\\', '/')); } catch (Exception e) { Messages.Message(e.Message, MessageTypeDefOf.RejectInput, false); }
 }
}
}
