using System;
using System.Collections.Generic;
using System.Linq;
using RimCoop.Core;
using Verse;

namespace RimCoop {
/// <summary>
/// Editing pawns with an editor mod (Character Editor) in a running game. Every player, the host included,
/// edits a copy of a pawn while the game runs on (CharacterEditorDraft in the Connector). "Done" sends the
/// draft to the host, which pauses the game, puts what was changed onto the real pawn and restarts the
/// guests from the result, like any resync. The game stays paused.
/// </summary>
public static partial class Session {
 // Host: finished drafts waiting for a moment when the colony can be restarted.
 static readonly List<(Peer? From, PawnPatch Patch)> editPending = new List<(Peer?, PawnPatch)>();
 static bool editPauseAfterReload;

 /// <summary>Inside the editor's windows while they work on a draft: nothing done there is an order to the colony.</summary>
 internal static int DraftDepth;

 /// <summary>In a running shared colony, editors work on drafts.</summary>
 internal static bool DraftsActive => Current.ProgramState == ProgramState.Playing && LockstepInputActive;

 static void ResetGuestEdit() { editPending.Clear(); editPauseAfterReload = false; }

 /// <summary>This player finished a draft. False when it could not be sent, and the draft is kept.</summary>
 internal static bool SubmitPawnPatch(PawnPatch patch) {
  byte[] data;
  try { data = patch.Encode(); }
  catch (Exception e) { Log.Warning("[RimCoop] The draft of " + patch.Label + " could not be encoded: " + e.Message); return false; }
  if (Hosting) { editPending.Add((null, patch)); return true; }
  if (client == null || !client.Connected || lockClient == null || !lockClientCheckpointVerified) return false;
  client.Send(Kind.EditPatch, data);
  return true;
 }

 static bool HostHandleEditFrame(Peer peer, Frame frame) {
  if (frame.Kind != Kind.EditPatch) return false;
  var patch = PawnPatch.Decode(frame.Payload);
  if (!RimCoopSettings.Current.guestEditors || ModHooks.EditorPresent?.Invoke() != true) SendEditAnswer(peer, patch, "Off", "");
  else if (editPending.Count >= 64) SendEditAnswer(peer, patch, "Busy", "");
  else editPending.Add((peer, patch));
  return true;
 }

 /// <summary>Tells every player what became of a draft; <paramref name="problem"/> is empty when it is in.</summary>
 static void SendEditAnswer(Peer? from, PawnPatch patch, string problem, string skipped) {
  string author = from == null ? CoopUi.T("Edit.TheHost") : NameOf(from);
  foreach (var guest in guests.ToArray()) {
   bool mine = ReferenceEquals(guest, from);
   if (!guest.Connected || problem.Length > 0 && !mine) continue;
   guest.Send(Kind.EditAnswer, Wire.Payload(w => { w.Write(mine); w.Write(patch.PawnId); Wire.Text(w, patch.Label); Wire.Text(w, author); Wire.Text(w, problem); Wire.Text(w, skipped); }));
  }
  if (from == null || problem.Length == 0) ShowEditAnswer(from == null, patch.PawnId, patch.Label, author, problem, skipped);
 }

 static void GuestEditAnswer(Frame frame) {
  var a = Wire.Decode(frame.Payload, r => (Mine: r.ReadBoolean(), Id: r.ReadInt32(), Label: Wire.Text(r), Author: Wire.Text(r), Problem: Wire.Text(r), Skipped: Wire.Text(r)));
  ShowEditAnswer(a.Mine, a.Id, a.Label, a.Author, a.Problem, a.Skipped);
 }

 static void ShowEditAnswer(bool mine, int pawnId, string label, string author, string problem, string skipped) {
  if (mine) ModHooks.DraftAnswered?.Invoke(pawnId, problem.Length == 0);
  if (problem.Length > 0) { Notify(CoopUi.T("Edit.Refused." + problem, label)); return; }
  Inform(CoopUi.T("Edit.Applied", author, label));
  if (mine && skipped.Length > 0) Notify(CoopUi.T("Edit.Skipped", label, string.Join(", ", skipped.Split(',').Select(s => CoopUi.T("Edit.Part." + s)))));
 }

 // ---- every frame ----

 internal static void UpdateGuestEdit() {
  if (lockHost == null) return;
  bool ready = lockHost.Phase == LockPhase.Running && !worldBusy && !lockAwaitingCheckpointReady && lockWaiting.Count == 0
   && checkpointWaiting.Count == 0 && !checkpointCaptureQueued && !lockHostReloadPending && !HostOnlyWindows.AnyOpen && !GravshipCutscene.Running
   && Current.ProgramState == ProgramState.Playing && !LongEventHandler.AnyEventNowOrWaiting;
  if (!ready) return;
  if (editPauseAfterReload) {
   editPauseAfterReload = false;
   Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
  }
  if (editPending.Count == 0) return;
  Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
  var batch = editPending.ToArray(); editPending.Clear();
  // The colony as it was stays in the host's saves; without that copy nothing is applied.
  if (!SaveBeforeEdit()) { foreach (var (from, patch) in batch) SendEditAnswer(from, patch, "Backup", ""); return; }
  bool changed = false;
  foreach (var (from, patch) in batch) {
   string problem = "Failed", skipped = "";
   try { if (ModHooks.ApplyDraft != null) (problem, skipped) = ModHooks.ApplyDraft(patch); }
   catch (Exception e) { Log.Error("[RimCoop] Could not apply the draft of " + patch.Label + ": " + e); }
   // A failure part of the way may have changed the pawn already: the guests get the host's colony anyway.
   changed |= problem.Length == 0 || problem == "Failed";
   Log.Message("[RimCoop] Draft of " + patch.Label + " from " + (from == null ? "the host" : NameOf(from)) + ": " + (problem.Length == 0 ? "applied" : problem));
   SendEditAnswer(from, patch, problem, skipped);
  }
  if (!changed) return;
  LocalEditWatcher.Record();
  if (guests.Count > 0) { editPauseAfterReload = true; LockstepScheduleResync("a pawn was edited", urgent: true); }
 }

 static bool SaveBeforeEdit() {
  try {
   string name = GenFile.SanitizedFileName("RimCoop before edit " + (Find.World?.info?.name ?? "colony") + " " + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss", System.Globalization.CultureInfo.InvariantCulture));
   GameDataSaveLoader.SaveGame(name);
   if (!GenFilePaths.AllSavedGameFiles.Any(f => System.IO.Path.GetFileNameWithoutExtension(f.Name) == name)) throw new System.IO.IOException("RimWorld did not create the save");
   Inform(CoopUi.T("Edit.BackupSaved", name));
   TidyBackups();
   return true;
  } catch (Exception e) {
   Log.Warning("[RimCoop] Could not save the colony before applying a draft: " + e);
   return false;
  }
 }
}
}
