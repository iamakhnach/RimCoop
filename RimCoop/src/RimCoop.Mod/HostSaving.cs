using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// Saving on the host (autosave, or the player's own save from the menu) writes the shared game to disk
/// without changing it, so it must not be treated like a load: no world barrier, no new session scopes,
/// no checkpoint for the guests. The lockstep clock simply waits while the save runs and continues on the
/// same tick afterwards. Loads and every other long event still use the barrier.
/// </summary>
public static partial class Session {
 // Private RimWorld fields, resolved on first use; if a game update renames them, saving falls back to
 // the old behaviour (world barrier) instead of breaking the session class.
 static AccessTools.FieldRef<object?>? currentEventRef;
 static AccessTools.FieldRef<IEnumerable>? eventQueueRef;
 static AccessTools.FieldRef<object, string>? eventTextKeyRef;
 static bool longEventFieldsTried, hostSaveLogged;
 static volatile bool hostSavePublished, hostSaveAttempted;
 internal static void NoteProtectedHostSaveStarted() => hostSaveAttempted = true;
 static void ResetProtectedHostSave() { hostSaveLogged = hostSaveAttempted = hostSavePublished = false; }
 internal static void NoteProtectedHostSave(bool published) => hostSavePublished = published;
 internal static bool CooperativeSaveUnstable => ClockFaulted || worldBusy || lockHostReloadPending || lockClientPending
  || lockStepFailure.Length > 0 || lockResyncInProgress.Length > 0 || lockResyncDeferred.Length > 0
  || (lockClient != null && (lockClient == lockBrokenClient || lockClient.Phase == LockPhase.Resync))
  || pendingRepair != null || repairWatch.Count > 0;

 static bool ResolveLongEventFields() {
  if (longEventFieldsTried) return eventTextKeyRef != null;
  longEventFieldsTried = true;
  try {
   var queuedType = AccessTools.Inner(typeof(LongEventHandler), "QueuedLongEvent");
   currentEventRef = AccessTools.StaticFieldRefAccess<object?>(AccessTools.Field(typeof(LongEventHandler), "currentEvent"));
   eventQueueRef = AccessTools.StaticFieldRefAccess<IEnumerable>(AccessTools.Field(typeof(LongEventHandler), "eventQueue"));
   eventTextKeyRef = AccessTools.FieldRefAccess<string>(queuedType, "eventTextKey");
  } catch (Exception e) {
   currentEventRef = null; eventQueueRef = null; eventTextKeyRef = null;
   Log.Warning("[RimCoop] Long event fields not found; host saves will pause the session as a reload: " + e.Message);
  }
  return eventTextKeyRef != null;
 }

 /// <summary>True when the current and pending events match the specified kind.</summary>
 static bool HostHasOnlyLongEvents(Func<string, bool> matches) {
  if (Current.ProgramState != ProgramState.Playing || !ReferenceEquals(hostedGame, Current.Game) || !ResolveLongEventFields()) return false;
  try {
   if (currentEventRef!() is { } current && !matches(eventTextKeyRef!(current) ?? "")) return false;
   foreach (var queued in eventQueueRef!())
    if (queued != null && !matches(eventTextKeyRef!(queued) ?? "")) return false;
   return true;
  } catch (Exception e) {
   Log.Warning("[RimCoop] Could not inspect the pending long events: " + e.Message);
   return false;
  }
 }

 /// <summary>True while the only long events pending or running on the host are saves of the hosted game.</summary>
 static bool HostIsOnlySaving() =>
  (Scribe.mode == LoadSaveMode.Inactive || Scribe.mode == LoadSaveMode.Saving) &&
  HostHasOnlyLongEvents(key => key == "Autosaving" || key == "SavingLongEvent");

 /// <summary>Host frame during a save: keep the session, do not advance the shared clock.</summary>
 static void NoteHostSaving() {
  if (hostSaveLogged) return;
  hostSaveLogged = true;
  Log.Message("[RimCoop] Host is saving the game at tick " + Find.TickManager.TicksGame + "; the session waits without a reload.");
 }

 static void NoteHostSaveFinished() {
  if (!hostSaveLogged) return;
  hostSaveLogged = false;
  Log.Message("[RimCoop] Host save finished at tick " + Find.TickManager.TicksGame + "; the session continues.");
  // Saving is not read-only in RimWorld: while writing, many ExposeData methods drop stale entries
  // (invalid designations, expired memories, dead lord members, transporter and trader leftovers).
  // The guests must make the same changes at the same tick, so the next batch starts with SaveSync
  // and every guest runs the same save into a throwaway file before any further tick.
  if (hostSaveAttempted) QueueSaveSync(RimCoopSettings.Current.saveForEveryone && hostSavePublished);
  ResetProtectedHostSave();
 }

 /// <summary>Host, after any save of the running colony: the guests repeat it before the next tick or command.
 /// keep: the host's choice "save for everyone" — the guests keep their copy as their own autosave.</summary>
 static void QueueSaveSync(bool keep) {
  if (lockHost != null && guests.Any(p => p.Connected))
   lockQueue.Insert(0, (LockstepLocalIntent(ActionKind.SaveSync, 0, 0, 0, Find.TickManager.TicksGame, "", "", keep ? 1 : 0, "", 0, 0, ""), null));
 }


 /// <summary>
 /// Guest: repeats the host's save (and its side effects) at the same tick. Normally into a temporary file
 /// deleted at once; when the host chose "save for everyone" the file is kept as this player's next
 /// autosave (RimCoop Autosave-N, rotated separately from solo saves).
 /// </summary>
 static string? GuestRepeatHostSave(Intent c) {
  if (lockHost != null) return null;
  bool keep = c.Target == 1;
  string name = "RimCoopSaveSync-" + Guid.NewGuid().ToString("N");
  if (keep) {
   try { name = CoopSaveProtection.NextAutosave(); }
   catch (Exception e) { keep = false; Log.Warning("[RimCoop] No autosave name for the host's save, it is not kept: " + e.Message); }
  }
  // The save may draw Rand; the host's draws happened before its next batch recorded the Rand state.
  Rand.PushState();
  try {
   CoopSaveProtection.SaveChecked(name);
   Log.Message("[RimCoop] Repeated the host's save at tick " + Find.TickManager.TicksGame + " (host saved at " + c.Value + ")" + (keep ? "; kept as " + name + "." : "."));
   if (keep) Messages.Message(CoopUi.T("SavedForEveryone", name), MessageTypeDefOf.SilentInput, false);
  } catch (Exception e) {
   Log.Warning("[RimCoop] Could not repeat the host's save: " + e.Message);
   return "Could not repeat the host's save: " + e.Message;
  } finally {
   Rand.PopState();
   if (!keep) try { var file = GenFilePaths.AllSavedGameFiles.FirstOrDefault(f => Path.GetFileNameWithoutExtension(f.Name) == name); file?.Delete(); }
   catch (Exception e) { Log.Warning("[RimCoop] Could not remove the repeated save: " + e.Message); }
  }
  return null;
 }

#if RIMCOOP_QA
 // -rimcoopqaautosave: the host autosaves once in the middle of the scenario and checks that the
 // session survived it (same lockstep instance, no checkpoint for the guests).
 static bool qaAutosaveQueued, qaAutosaveDone, qaAutosaveChecked;
 static object? qaAutosaveHost;
 static bool qaProtectedAutosave;
 static void QaHostAutosave() {
  if (qaAutosaveChecked || !GenCommandLine.CommandLineArgPassed("rimcoopqaautosave")) return;
  if (GenCommandLine.CommandLineArgPassed("rimcoopqasaveforeveryone")) RimCoopSettings.Current.saveForEveryone = true;
  if (lockHost == null || guests.Count == 0 || Current.ProgramState != ProgramState.Playing) return;
  if (!qaAutosaveQueued) {
   if (lockHost.Phase != LockPhase.Running || checkpointWaiting.Count > 0) return;
   if (qaAutosaveAt < 0) { qaAutosaveAt = Find.TickManager.TicksGame + 700; return; }
   if (Find.TickManager.TicksGame < qaAutosaveAt) return;
   qaAutosaveQueued = true;
   qaAutosaveHost = lockHost;
   Log.Message("[RimCoop QA AUTOSAVE] queued at tick " + Find.TickManager.TicksGame);
   qaAutosaveQueuedAt = UnityEngine.Time.realtimeSinceStartup;
   LongEventHandler.QueueLongEvent(() => {
    Log.Message("[RimCoop QA AUTOSAVE] long event running at tick " + Find.TickManager.TicksGame);
    var target = GenFilePaths.FilePathForSavedGame(CoopSaveProtection.NextAutosave());
    var solo = Directory.GetFiles(GenFilePaths.SavedGamesFolderPath, "Autosave-*.rws")
     .ToDictionary(path => path, path => new FileInfo(path).Length + ":" + File.GetLastWriteTimeUtc(path).Ticks);
    Find.Autosaver.DoAutosave(); qaAutosaveDone = true;
    try {
     ProtectedColonySave.Validate(target);
     var after = Directory.GetFiles(GenFilePaths.SavedGamesFolderPath, "Autosave-*.rws")
      .ToDictionary(path => path, path => new FileInfo(path).Length + ":" + File.GetLastWriteTimeUtc(path).Ticks);
     qaProtectedAutosave = hostSavePublished && solo.Count == after.Count && solo.All(pair => after.TryGetValue(pair.Key, out var value) && value == pair.Value);
    } catch (Exception e) { Log.Warning("[RimCoop QA AUTOSAVE] protected save invalid: " + e.Message); }
    Log.Message("[RimCoop QA AUTOSAVE] DoAutosave returned at tick " + Find.TickManager.TicksGame);
   }, "Autosaving", false, null);
   return;
  }
  // A save that does not finish is a hang, not a desync: say what the long event handler is doing.
  if (!qaAutosaveDone && UnityEngine.Time.realtimeSinceStartup - qaAutosaveQueuedAt > 20f && UnityEngine.Time.realtimeSinceStartup - qaAutosaveStuckLogged > 20f) {
   qaAutosaveStuckLogged = UnityEngine.Time.realtimeSinceStartup;
   string current = "none";
   try { if (currentEventRef != null && currentEventRef() is { } ev) current = eventTextKeyRef!(ev) ?? "?"; } catch (Exception e) { current = "unreadable: " + e.Message; }
   Log.Warning("[RimCoop QA AUTOSAVE] not finished after " + (UnityEngine.Time.realtimeSinceStartup - qaAutosaveQueuedAt).ToString("0") + " s: currentEvent=" + current + " anyEvent=" + LongEventHandler.AnyEventNowOrWaiting + " scribe=" + Scribe.mode + " tick=" + Find.TickManager.TicksGame);
  }
  if (!qaAutosaveDone || LongEventHandler.AnyEventNowOrWaiting) return;
  qaAutosaveChecked = true;
  bool same = ReferenceEquals(qaAutosaveHost, lockHost) && !worldBusy && checkpointWaiting.Count == 0 && !lockHostReloadPending && qaProtectedAutosave;
  Log.Message("[RimCoop QA HOSTCHECK] host-autosave " + (same ? "PASS" : "FAIL") + " tick=" + Find.TickManager.TicksGame + " sameSession=" + ReferenceEquals(qaAutosaveHost, lockHost) + " barrier=" + worldBusy + " reload=" + lockHostReloadPending + " protected=" + qaProtectedAutosave);
 }
 static int qaAutosaveAt = -1;
 static float qaAutosaveQueuedAt, qaAutosaveStuckLogged;
#endif
}

/// <summary>
/// Temporary co-op checkpoints are normal save files in the player's save folder while they exist.
/// If the game stops between writing and deleting one (crash, force quit), it would stay in the save list,
/// so leftovers from earlier sessions are removed when the game reaches the main menu with no session.
/// Only files named exactly like the mod's own checkpoints are touched.
/// </summary>
internal static class CheckpointCleanup {
 static readonly Regex OwnCheckpoint = new Regex("^RimCoop(Sync|Host|Client|SaveSync)-[0-9a-f]{32}$", RegexOptions.CultureInvariant);
 static bool done;
 internal static bool IsOwnCheckpoint(string name) => OwnCheckpoint.IsMatch(name);

 internal static void RunOnce() {
  if (done || Current.ProgramState != ProgramState.Entry || Session.Hosting || Session.Connected) return;
  done = true;
  int removed = 0;
  try {
   foreach (var file in GenFilePaths.AllSavedGameFiles.ToList()) {
    if (!IsOwnCheckpoint(Path.GetFileNameWithoutExtension(file.Name))) continue;
    try { file.Delete(); removed++; } catch (Exception e) { Log.Warning("[RimCoop] Could not remove leftover checkpoint " + file.Name + ": " + e.Message); }
   }
  } catch (Exception e) { Log.Warning("[RimCoop] Checkpoint cleanup failed: " + e.Message); }
  if (removed > 0) Log.Message("[RimCoop] Removed " + removed + " leftover co-op checkpoint file(s) from the save folder.");
  try { ProtectedColonySave.CleanStages(GenFilePaths.SavedGamesFolderPath); } catch (Exception e) { Log.Warning("[RimCoop] Could not clean unfinished save files: " + e.Message); }
 }
}
}
