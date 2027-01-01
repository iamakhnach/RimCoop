using System;
using System.Collections.Generic;
using System.Linq;
using RimCoop.Core;
using Verse;

namespace RimCoop {
/// <summary>Local developer-command history. Nothing here feeds back into the simulation.</summary>
internal static class DevJournal {
 internal const int Capacity = 120;

 internal sealed class Entry {
  internal readonly int Tick;
  internal readonly string Actor;
  internal readonly string Command;
  internal readonly string Detail;
  internal readonly string Result;
  internal readonly bool Failed;

  internal Entry(int tick, string actor, string command, string detail, string result, bool failed) {
   Tick = tick;
   Actor = actor;
   Command = command;
   Detail = detail;
   Result = result;
   Failed = failed;
  }
 }

 static readonly List<Entry> entries = new List<Entry>(Capacity);
 static readonly SortedDictionary<long, Intent> awaitingAdmission = new SortedDictionary<long, Intent>();
 static string admissionScope = "";
 static Game? soloGame;
 static string? summary;
 static int desyncTick = -1;
 static string firstDifference = "";

 internal static IReadOnlyList<Entry> Entries { get { EnsureSoloGame(); return entries; } }
 internal static string DesyncSummary => desyncTick < 0 ? "" : firstDifference.Length == 0
  ? CoopUi.T("Dev.JournalDesyncNoDetails", desyncTick)
  : CoopUi.T("Dev.JournalDesync", desyncTick, firstDifference);

 internal static void Reset() {
  entries.Clear();
  awaitingAdmission.Clear();
  admissionScope = "";
  soloGame = null;
  desyncTick = -1;
  firstDifference = "";
 }

 static void EnsureSoloGame() {
  if (Session.InCoopSession || ReferenceEquals(soloGame, Current.Game)) return;
  Reset();
  soloGame = Current.Game;
 }

 internal static void NoteDesync(int tick, string? difference) {
  desyncTick = tick;
  firstDifference = Short(difference ?? "", 512);
 }

 internal static string? Apply(Intent intent, Func<Intent, string?> apply) {
  string? previous = summary;
  summary = null;
  try {
   var error = apply(intent);
   Record(intent, CurrentTick(), error != null, error ?? summary ?? CoopUi.T("Dev.JournalApplied"));
   return error;
  } catch (Exception error) {
   Record(intent, CurrentTick(), true, error.GetBaseException().Message);
   throw;
  } finally {
   summary = previous;
  }
 }

 internal static void Summary(string value) => summary = value;

 internal static void TrackAdmission(Intent intent) {
  if (!DevTools.IsDevCommand(intent)) return;
  if (admissionScope != intent.Scope) {
   awaitingAdmission.Clear();
   admissionScope = intent.Scope;
  }
  if (awaitingAdmission.Count >= Capacity) awaitingAdmission.Remove(awaitingAdmission.Keys.First());
  awaitingAdmission[intent.Id] = intent;
 }

 internal static void GuestAdmission(Outcome outcome) {
  if (outcome.Scope != admissionScope || !awaitingAdmission.TryGetValue(outcome.Id, out var intent)) return;
  awaitingAdmission.Remove(outcome.Id);
  if (!outcome.Accepted && !outcome.Replayed) Record(intent, outcome.Tick, true, outcome.Reason);
 }

 internal static void HostAdmission(Intent intent, Outcome outcome, string scope) {
  if (intent.Scope == scope && !outcome.Accepted && !outcome.Replayed && DevTools.IsDevCommand(intent))
   Record(intent, outcome.Tick, true, outcome.Reason);
 }

 static void Record(Intent intent, int tick, bool failed, string result) {
  EnsureSoloGame();
  string actor = intent.Scope.Length == 0 || Session.IsLocalScope(intent.Scope)
   ? Session.PlayerName
   : Session.IsHostScope(intent.Scope) ? CoopUi.T("Dev.RoleHost") : Session.ScopeName(intent.Scope);
  string detail = intent.Map.Length > 0 ? CoopUi.T("Dev.MapId") + " " + Short(intent.Map, 20) : "—";
  if (intent.Target > 0) detail += " · #" + intent.Target;
  if (intent.Option.Length > 0) detail += " · " + Short(intent.Option, 140);
  if (intent.Z != 0) detail += " · " + intent.Z;
  if (entries.Count >= Capacity) entries.RemoveAt(entries.Count - 1);
  entries.Insert(0, new Entry(tick, Short(actor, 80), Short(intent.Def, 70), detail, Short(result, 300), failed));
 }

 static int CurrentTick() => Current.Game == null ? -1 : Find.TickManager.TicksGame;

 static string Short(string value, int limit) {
  int length = Math.Min(value.Length, limit);
  var text = new string(value.Take(length).Select(ch => char.IsControl(ch) ? ' ' : ch).ToArray());
  return value.Length > limit ? text + "…" : text;
 }
}
}
