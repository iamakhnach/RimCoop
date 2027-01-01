using System;
using System.IO;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using Verse;

namespace RimCoop {

/// <summary>SafeSaver is the actual writer of savegame documents; GameDataSaveLoader catches
/// exceptions, so callers needing a real success result use SaveChecked instead.</summary>
internal static class CoopSaveProtection {
 internal sealed class Request {
  internal string Path = "";
  internal bool Recovery, NewOnly, Published;
 }
 internal sealed class Transaction {
  internal ProtectedColonySave File = null!;
  internal Request? Request;
  internal bool Error, PublishAllowed, AllowUnstable, AllowOverwrite, HostPlayerSave;
  internal Transaction? Previous;
 }
 [ThreadStatic] static Request? request;
 [ThreadStatic] static Transaction? active;
 [ThreadStatic] internal static bool Autosaving;
 static System.WeakReference<Game>? lastCoopGame;
 static bool? patchReady;
 static bool lastGameUnstable;

 internal static void MarkGame() {
  if (!Session.InCoopSession || Current.ProgramState != ProgramState.Playing || Current.Game is not { } game) return;
  if (lastCoopGame == null || !lastCoopGame.TryGetTarget(out var old) || !ReferenceEquals(game, old))
   lastCoopGame = new System.WeakReference<Game>(game);
  lastGameUnstable = Session.CooperativeSaveUnstable;
 }
 // Also protect the same loaded colony after a disconnect or stopping hosting. A newly loaded solo game is unaffected.
 internal static bool ProtectGame => Session.InCoopSession ||
  (Current.Game != null && lastCoopGame != null && lastCoopGame.TryGetTarget(out var game) && ReferenceEquals(game, Current.Game));
 internal static void NoteSessionEnding() {
  bool wasUnstable = Current.Game != null && lastCoopGame != null && lastCoopGame.TryGetTarget(out var old) && ReferenceEquals(Current.Game, old) && lastGameUnstable;
  MarkGame();
  lastGameUnstable |= wasUnstable;
 }
 internal static void NoteFault() { MarkGame(); if (ProtectGame) lastGameUnstable = true; }
 static bool IsUnstable => Session.InCoopSession ? Session.CooperativeSaveUnstable : ProtectGame && lastGameUnstable;
 internal static bool Ready {
  get {
   if (patchReady.HasValue) return patchReady.Value;
   bool HasPatch(Type owner, string methodName, Type[] args, Type patchType, bool finalizer = false) {
    var method = AccessTools.Method(owner, methodName, args);
    var info = method == null ? null : Harmony.GetPatchInfo(method);
    return info != null && System.Linq.Enumerable.Any(finalizer ? info.Finalizers : info.Prefixes, p => p.PatchMethod.DeclaringType == patchType);
   }
   var saveArgs = new[] { typeof(string), typeof(string), typeof(Action), typeof(bool) };
   return (patchReady =
    HasPatch(typeof(SafeSaver), nameof(SafeSaver.Save), saveArgs, typeof(CoopSafeSaverPatch)) &&
    HasPatch(typeof(SafeSaver), nameof(SafeSaver.Save), saveArgs, typeof(CoopSafeSaverPatch), finalizer: true) &&
    HasPatch(typeof(Log), nameof(Log.Error), new[] { typeof(string) }, typeof(CoopSaveErrorPatch)) &&
    HasPatch(typeof(Log), nameof(Log.ErrorOnce), new[] { typeof(string), typeof(int) }, typeof(CoopSaveErrorOncePatch)) &&
    HasPatch(typeof(Autosaver), nameof(Autosaver.DoAutosave), Type.EmptyTypes, typeof(CoopAutosaveScopePatch)) &&
    HasPatch(typeof(Autosaver), nameof(Autosaver.DoAutosave), Type.EmptyTypes, typeof(CoopAutosaveScopePatch), finalizer: true) &&
    HasPatch(typeof(GameDataSaveLoader), nameof(GameDataSaveLoader.SaveGame), new[] { typeof(string) }, typeof(CoopSaveEntryPatch))).Value;
  }
 }

 internal static string NextAutosave() => ProtectedColonySave.NextAutosave(GenFilePaths.SavedGamesFolderPath, Prefs.AutosavesCount);

 internal static void SaveChecked(string name, bool recovery = false, bool newOnly = false) {
  if (!Ready) throw new InvalidOperationException("RimCoop save protection is unavailable");
  var previous = request;
  var current = new Request { Path = Path.GetFullPath(GenFilePaths.FilePathForSavedGame(name)), Recovery = recovery, NewOnly = recovery || newOnly };
  request = current;
  try {
   GameDataSaveLoader.SaveGame(name);
   if (!current.Published) throw new IOException("RimCoop did not publish the save: " + name);
  } finally { request = previous; }
 }

 // Recovery snapshots must be fresh files even if the player leaves twice within one second.
 internal static string UniqueRecoveryName(string prefix) {
  var time = DateTime.Now;
  string name;
  do {
   name = GenFile.SanitizedFileName(prefix + " " + time.ToString("yyyy-MM-dd HH-mm-ss", System.Globalization.CultureInfo.InvariantCulture));
   time = time.AddSeconds(1);
  } while (File.Exists(GenFilePaths.FilePathForSavedGame(name)));
  return name;
 }

 internal static Transaction? Begin(ref string path, string element) {
  if (element != "savegame" || (!ProtectGame && request == null)) return null;
  if (!Ready) throw new InvalidOperationException("RimCoop save protection is unavailable");
  string full = Path.GetFullPath(path);
  if (request != null && request.Path != full) throw new IOException("Unexpected save destination");
  string directory = Path.GetFullPath(GenFilePaths.SavedGamesFolderPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
  if (Path.GetDirectoryName(full) != directory || !string.Equals(Path.GetExtension(full), ".rws", StringComparison.OrdinalIgnoreCase))
   throw new IOException("Invalid co-op save destination");
  string name = Path.GetFileNameWithoutExtension(full);
  if (request == null && ProtectGame && name.StartsWith("Autosave-", StringComparison.OrdinalIgnoreCase)
   && int.TryParse(name.Substring("Autosave-".Length), out int slot) && slot > 0)
   full = Path.GetFullPath(GenFilePaths.FilePathForSavedGame(NextAutosave()));
  bool scratch = CheckpointCleanup.IsOwnCheckpoint(Path.GetFileNameWithoutExtension(full));
  bool recovery = request?.Recovery == true;
  bool newOnly = scratch || request?.NewOnly == true;
  if (newOnly && File.Exists(full)) throw new IOException("Recovery or checkpoint destination already exists");
  var transaction = new Transaction {
   File = new ProtectedColonySave(full), Request = request, Previous = active,
   AllowUnstable = scratch || recovery, AllowOverwrite = !newOnly,
   PublishAllowed = scratch || recovery || !IsUnstable,
   HostPlayerSave = Session.Hosting && request == null && !scratch
  };
  if (transaction.HostPlayerSave) Session.NoteProtectedHostSaveStarted();
  active = transaction;
  path = transaction.File.StagePath;
  return transaction;
 }

 internal static void RecordError() { if (active != null) active.Error = true; }

 internal static Exception? Finish(Transaction? transaction, Exception? error) {
  if (transaction == null) return error;
  active = transaction.Previous;
  try {
   if (error == null) {
    if (!transaction.PublishAllowed || (!transaction.AllowUnstable && IsUnstable)) throw new InvalidDataException("Co-op world is being repaired or has a simulation error");
    if (Scribe.mode != LoadSaveMode.Inactive) throw new InvalidDataException("The serializer did not finish");
    transaction.File.Publish(!transaction.Error, transaction.AllowOverwrite);
    if (transaction.Request != null) transaction.Request.Published = true;
   }
  } catch (Exception e) {
   error = e;
   if (transaction.Request == null) {
    try { GenUI.ErrorDialog(CoopUi.T("SaveProtection.Failed")); } catch { }
   }
  } finally {
   if (transaction.HostPlayerSave) Session.NoteProtectedHostSave(transaction.File.Published);
   transaction.File.Dispose();
  }
  if (error != null) Log.Warning("[RimCoop] Protected save rejected; previous version retained when available: " + error.Message);
  return error;
 }
}

[HarmonyPatch(typeof(SafeSaver), nameof(SafeSaver.Save), new[] { typeof(string), typeof(string), typeof(Action), typeof(bool) })]
static class CoopSafeSaverPatch {
 [HarmonyPriority(Priority.Last)]
 static void Prefix(ref string __0, string __1, out CoopSaveProtection.Transaction? __state) {
  __state = null;
  __state = CoopSaveProtection.Begin(ref __0, __1);
 }
 [HarmonyPriority(Priority.First)]
 static Exception? Finalizer(CoopSaveProtection.Transaction? __state, Exception? __exception) => CoopSaveProtection.Finish(__state, __exception);
}

// A serializer that logs and swallows an error must not publish a superficially valid XML file.
[HarmonyPatch(typeof(Log), nameof(Log.Error), new[] { typeof(string) })]
static class CoopSaveErrorPatch { static void Prefix() => CoopSaveProtection.RecordError(); }
[HarmonyPatch(typeof(Log), nameof(Log.ErrorOnce), new[] { typeof(string), typeof(int) })]
static class CoopSaveErrorOncePatch { static void Prefix() => CoopSaveProtection.RecordError(); }

// The vanilla permadeath autosaver also goes through SaveGame, but bypasses NewAutosaveFileName.
[HarmonyPatch(typeof(Autosaver), nameof(Autosaver.DoAutosave))]
static class CoopAutosaveScopePatch {
 static void Prefix(out bool __state) { __state = CoopSaveProtection.Autosaving; CoopSaveProtection.Autosaving = CoopSaveProtection.ProtectGame; }
 static void Finalizer(bool __state) => CoopSaveProtection.Autosaving = __state;
}

[HarmonyPatch(typeof(GameDataSaveLoader), nameof(GameDataSaveLoader.SaveGame), new[] { typeof(string) })]
static class CoopSaveEntryPatch {
 [HarmonyPriority(Priority.First)]
 static bool Prefix(ref string __0) {
  if (!CoopSaveProtection.ProtectGame) return true;
  if (!CoopSaveProtection.Ready) {
   Log.Error("[RimCoop] Refused to save a co-op colony without working save protection.");
   try { GenUI.ErrorDialog(CoopUi.T("SaveProtection.Unavailable")); } catch { }
   return false;
  }
  if (CoopSaveProtection.Autosaving) __0 = CoopSaveProtection.NextAutosave();
  return true;
 }
}
}
