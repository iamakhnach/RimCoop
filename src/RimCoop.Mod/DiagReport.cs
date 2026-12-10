using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using RimCoop.Core;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// Everything the mod knows about the situation, for the Diagnostics page and for sending to whoever looks
/// into a problem: findings first, then the build, the session, the players, the settings, the mods and the
/// end of the log. Addresses, room codes and the list of hosts are left out.
/// </summary>
internal static class DiagReport {
 internal struct Line { public string Text; public Color Color; public bool Head; }

 internal static List<Line> Build(string? inspected) {
  var lines = new List<Line>();
  void Head(string key) => lines.Add(new Line { Text = CoopUi.T("Report." + key), Color = CoopUi.Accent, Head = true });
  void Add(string text, Color? color = null) { foreach (var part in text.Replace("\r", "").Split('\n')) if (part.Length > 0) lines.Add(new Line { Text = part, Color = color ?? Color.white }); }
  void Part(string key, Action body) {
   Head(key);
   try { body(); } catch (Exception e) { Add(e.GetType().Name + ": " + e.Message, CoopUi.Bad); }
  }

  Part("Findings", () => Findings(Add));
  Part("Build", () => {
   Add("RimCoop " + Session.OwnVersion() + " · protocol " + Wire.Version);
   Add("RimWorld " + VersionControl.CurrentVersionStringWithRev);
   Add(SystemInfo.operatingSystem + " · " + SystemInfo.processorType);
   Add("language " + (LanguageDatabase.activeLanguage?.FriendlyNameEnglish ?? "?") + " · Steam " + (SteamTransport.Available ? "on" : "off"));
   Add("patch classes applied " + CoopMod.PatchesApplied + ", empty " + CoopMod.PatchesEmpty + ", failed " + CoopMod.PatchesFailed);
  });
  Part("Session", () => {
   var (desyncs, resyncs) = CoopLog.SyncCounts;
   Add("role " + (Session.Hosting ? "host" : Session.InCoopSession ? "guest" : "none") + " · desyncs " + desyncs + " · resyncs " + resyncs);
   if (Current.ProgramState == ProgramState.Playing && Find.TickManager != null) {
    var map = Find.CurrentMap;
    Add("tick " + Find.TickManager.TicksGame + " · speed " + Find.TickManager.CurTimeSpeed + (map == null ? "" : " · map " + map.uniqueID + " (" + map.Size.x + "×" + map.Size.z + "), pawns " + map.mapPawns.AllPawnsSpawned.Count + ", things " + map.listerThings.AllThings.Count));
   }
   Add("memory " + (GC.GetTotalMemory(false) / 1048576) + " MB");
   if (Session.LockstepActive) Add(Session.ClockDiagnostic());
   Add(Session.NetStats());
   if (Session.PauseTitle.Length > 0) Add("held: " + Session.PauseTitle + " — " + Session.PauseStage, CoopUi.Warn);
   if (Session.LastDesyncCause.Length > 0) Add(Session.LastDesyncCause, CoopUi.Warn);
   if (Session.JoinDetail.Length > 0) Add(Session.JoinDetail);
   if (inspected != null) Add("inspected: " + inspected);
  });
  Part("Players", () => {
   var players = Session.Players;
   if (players.Count == 0) Add("—", CoopUi.Subtle);
   foreach (var p in players) Add(p.Name + (p.Host ? " (host)" : "") + " · " + p.State + (p.Host ? "" : " · ping " + p.Link.PingMs + " ms, jitter " + p.Link.JitterMs + " ms, ticks behind " + p.Link.TickBacklog + ", lost probes " + p.Link.ProbesTimedOut));
  });
  Part("Settings", () => {
   var s = RimCoopSettings.Current;
   Add("pauseForDecisions=" + s.pauseForDecisions + " saveForEveryone=" + s.saveForEveryone + " frameTickBudgetMs=" + s.frameTickBudgetMs.ToString("F0", CultureInfo.InvariantCulture));
   Add("cheats=" + s.cheats + " devTools=" + s.devTools + " allowSteam=" + s.allowSteam + " allowIp=" + s.allowIp + " steamVisibility=" + s.steamVisibility);
   Add("autoAdmitKnown=" + s.autoAdmitKnown + " askNewGuests=" + s.askNewGuests + " hideSetup=" + s.hideSetup);
   if (Session.Hosting) Add("guests may: speed=" + Session.AllowControl + " orders=" + Session.AllowOrders + " colony=" + Session.AllowBuild);
  });
  Part("Mods", () => {
   int i = 0;
   foreach (var mod in LoadedModManager.RunningModsListForReading) {
    var meta = mod.ModMetaData;
    var status = meta == null ? (ModCompatStatus?)null : ModCompatBook.InfoOf(meta).Status;
    Add(++i + ". " + mod.Name + " [" + mod.PackageId + "]" + (string.IsNullOrEmpty(meta?.ModVersion) ? "" : " " + meta!.ModVersion) + (status == null ? "" : " — " + status),
     status == null ? Color.white : ModCompatBook.ColorOf(status.Value));
   }
  });
  Part("Events", () => {
   var events = CoopConsole.Snapshot(1);
   if (events.Count == 0) Add("—", CoopUi.Subtle);
   foreach (var e in events.Skip(Math.Max(0, events.Count - 60)))
    Add(Private(e.Time.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " " + e.Category + ": " + e.Text + (e.Count > 1 ? " (×" + e.Count + ")" : "")),
     e.Level >= 3 ? CoopUi.Bad : e.Level == 2 ? CoopUi.Warn : Color.white);
  });
  Part("Log", () => {
   Add(Private(CoopLog.FilePath), CoopUi.Subtle);
   foreach (var line in Tail(CoopLog.FilePath, 80)) Add(line);
  });
  return lines;
 }

 /// <summary>What in the data above looks like the cause of trouble.</summary>
 static void Findings(Action<string, Color?> add) {
  int found = 0;
  void Say(string text, Color color) { found++; add("• " + text, color); }
  if (CoopMod.PatchesFailed > 0) Say(CoopUi.T("Report.PatchesFailed", CoopMod.PatchesFailed), CoopUi.Bad);
  if (Session.DuplicateWarning.Length > 0) Say(Session.DuplicateWarning, CoopUi.Bad);
  if (Session.ClockFaulted) Say(CoopUi.T("Report.ClockFaulted"), CoopUi.Bad);
  var (desyncs, _) = CoopLog.SyncCounts;
  if (desyncs > 0) Say(CoopUi.T("Report.Desyncs", desyncs), CoopUi.Warn);
  foreach (var p in Session.Players.Where(p => !p.Host && (p.Link.PingMs >= 300 || p.Link.JitterMs >= 100 || p.Link.ProbesTimedOut > 0)))
   Say(CoopUi.T("Report.BadLink", p.Name), CoopUi.Warn);
  var risky = new List<string>();
  foreach (var mod in LoadedModManager.RunningModsListForReading) {
   if (mod.ModMetaData == null) continue;
   var status = ModCompatBook.InfoOf(mod.ModMetaData).Status;
   if (status == ModCompatStatus.NeedsWork || status == ModCompatStatus.Unsupported || status == ModCompatStatus.Suspicious || status == ModCompatStatus.Unchecked) risky.Add(mod.Name);
  }
  if (risky.Count > 0) Say(CoopUi.T("Report.RiskyMods", string.Join(", ", risky)), CoopUi.Warn);
  int errors = CoopConsole.Snapshot(3).Count;
  if (errors > 0) Say(CoopUi.T("Report.Errors", errors), CoopUi.Warn);
  if (found == 0) add(CoopUi.T("Report.Clean"), CoopUi.Good);
 }

 /// <summary>The last lines of a file that is still being written.</summary>
 static IEnumerable<string> Tail(string path, int count) {
  if (path.Length == 0 || !File.Exists(path)) return Array.Empty<string>();
  using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
  bool cut = stream.Length > 64 * 1024;
  if (cut) stream.Seek(-64 * 1024, SeekOrigin.End);
  using var reader = new StreamReader(stream, Encoding.UTF8);
  var all = reader.ReadToEnd().Replace("\r", "").Split('\n').Skip(cut ? 1 : 0).Where(l => l.Length > 0).ToList();
  return all.Skip(Math.Max(0, all.Count - count)).Select(Private);
 }

 static string Private(string line) {
  line = Regex.Replace(line, @"\b\d{1,3}(\.\d{1,3}){3}(:\d+)?\b", "<address>");
  line = Regex.Replace(line, @"(?i)(code\D{0,4})\d{6}\b", "$1<code>");
  string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
  return home.Length > 0 ? line.Replace(home, "~") : line;
 }

 internal static string AsText(List<Line> lines) {
  var text = new StringBuilder();
  foreach (var line in lines) text.Append(line.Head ? "\n== " + line.Text + " ==" : line.Text).Append('\n');
  return text.ToString().Trim();
 }
}
}
