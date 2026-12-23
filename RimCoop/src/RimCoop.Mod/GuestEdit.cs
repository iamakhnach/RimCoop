using System;
using System.Collections.Generic;
using System.Linq;
using RimCoop.Core;
using Verse;

namespace RimCoop {
/// <summary>
/// Editing pawns with an editor mod (Character Editor) in a running game. Every player, the host included,
/// edits a copy of a pawn while the game runs on (CharacterEditorDraft in the Connector). "Done" sends the
/// draft to the host, which pauses the game and turns it into operations (DraftOps) that every player runs at
/// the same tick, with no reload. Each guest then tells the host what its pawn looks like; only if that differs
/// does everyone restart from the host's colony. The game stays paused.
/// </summary>
public static partial class Session {
 // Host: finished drafts waiting for a moment when their operations can be run.
 static readonly List<(Peer? From, PawnPatch Patch)> editPending = new List<(Peer?, PawnPatch)>();
 sealed class SentDraft { public Peer? From; public PawnPatch Patch = null!; public string Skipped = ""; public string? Digest; }
 // Host: drafts whose operations are on the way or were run, by their number, for the answer and the check.
 static readonly SortedDictionary<int, SentDraft> editSent = new SortedDictionary<int, SentDraft>();
 static int editNumber;
 // Every player: what the pieces of a draft run so far could not carry over, by the draft's number.
 static readonly Dictionary<int, SortedSet<string>> editFailed = new Dictionary<int, SortedSet<string>>();

 /// <summary>Inside the editor's windows while they work on a draft: nothing done there is an order to the colony.</summary>
 internal static int DraftDepth;

 /// <summary>In a running shared colony, editors work on drafts.</summary>
 internal static bool DraftsActive => Current.ProgramState == ProgramState.Playing && LockstepInputActive;

 static void ResetGuestEdit() { editPending.Clear(); editSent.Clear(); editFailed.Clear(); }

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
  if (frame.Kind == Kind.EditCheck) { HostCheckDraft(peer, frame); return true; }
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

 // ---- every frame (host) ----

 internal static void UpdateGuestEdit() {
  if (lockHost == null || editPending.Count == 0) return;
  bool ready = lockHost.Phase == LockPhase.Running && !worldBusy && !lockAwaitingCheckpointReady && lockWaiting.Count == 0
   && checkpointWaiting.Count == 0 && !checkpointCaptureQueued && !lockHostReloadPending && !HostOnlyWindows.AnyOpen && !GravshipCutscene.Running
   && Current.ProgramState == ProgramState.Playing && !LongEventHandler.AnyEventNowOrWaiting;
  if (!ready) return;
  Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
  var batch = editPending.ToArray(); editPending.Clear();
  // The colony as it was stays in the host's saves; without that copy nothing is applied.
  if (!SaveBeforeEdit()) { foreach (var (from, patch) in batch) SendEditAnswer(from, patch, "Backup", ""); return; }
  foreach (var (from, patch) in batch) {
   string problem = "Failed", skipped = ""; List<string> pieces = new List<string>();
   try {
    if (ModHooks.PlanDraft != null) {
     var plan = ModHooks.PlanDraft(patch);
     problem = plan.Problem; skipped = plan.Skipped;
     if (problem.Length == 0) pieces = DraftOps.Pieces(plan.Ops);
    }
   } catch (Exception e) { problem = "Failed"; Log.Error("[RimCoop] Could not apply the draft of " + patch.Label + ": " + e); }
   Log.Message("[RimCoop] Draft of " + patch.Label + " from " + (from == null ? "the host" : NameOf(from)) + ": " + (problem.Length > 0 ? problem : pieces.Count + " piece(s) of operations"));
   // Nothing to run (only parts that cannot be carried over were changed): answered at once.
   if (problem.Length > 0 || pieces.Count == 0) { SendEditAnswer(from, patch, problem, skipped); continue; }
   int number = ++editNumber;
   editSent[number] = new SentDraft { From = from, Patch = patch, Skipped = skipped };
   while (editSent.Count > 32) editSent.Remove(editSent.Keys.First());
   for (int i = 0; i < pieces.Count; i++)
    SubmitLockstep(ActionKind.PawnDraft, patch.PawnId, x: i, z: pieces.Count, value: number, option: pieces[i]);
  }
 }

 /// <summary>One piece of a draft's operations, run by every player inside the shared simulation.</summary>
 internal static string? ApplyDraftCommand(Intent c) {
  var pawn = DraftOpsRunner.Find_(c.Pawn);
  if (!editFailed.TryGetValue(c.Value, out var failed)) editFailed[c.Value] = failed = new SortedSet<string>(StringComparer.Ordinal);
  bool last = c.X == c.Z - 1;
  if (pawn != null) failed.UnionWith(DraftOpsRunner.Run(pawn, DraftOps.Read(c.Option)));
  if (!last) return null;
  editFailed.Remove(c.Value);
  string digest = pawn == null ? "" : DraftOps.Digest(DraftOpsRunner.Print(pawn));
  if (!Hosting) {
   client?.Send(Kind.EditCheck, Wire.Payload(w => { w.Write(c.Value); Wire.Text(w, digest); }));
  } else if (editSent.TryGetValue(c.Value, out var sent)) {
   sent.Digest = digest;
   var skipped = new SortedSet<string>(failed.Concat(sent.Skipped.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)), StringComparer.Ordinal);
   SendEditAnswer(sent.From, sent.Patch, pawn == null ? "Gone" : "", string.Join(",", skipped));
  }
  return pawn == null ? "Pawn no longer exists" : null;
 }

 /// <summary>A guest ran a draft differently: everyone takes the host's colony, as after any divergence.</summary>
 static void HostCheckDraft(Peer peer, Frame frame) {
  var (number, digest) = Wire.Decode(frame.Payload, r => (r.ReadInt32(), Wire.Text(r)));
  if (!editSent.TryGetValue(number, out var sent) || sent.Digest == null || sent.Digest == digest) return;
  Log.Warning("[RimCoop] " + NameOf(peer) + " has " + sent.Patch.Label + " differently after the draft; reloading the guests.");
  LockstepScheduleResync("an edited pawn differs between players", urgent: true);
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
  } finally {
   // This save is made outside a long event, so NoteHostSaving does not see it. It changes the host's game
   // like any save: the guests repeat it before the operations of the draft, also after a half-made one.
   QueueSaveSync(false);
  }
 }
}
}
