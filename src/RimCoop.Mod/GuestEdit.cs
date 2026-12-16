using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimCoop.Core;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// A guest edits the shared colony with an editor mod (Character Editor) in a running game. Such a mod
/// writes straight into the game, which cannot be replayed as commands, so the whole result travels:
/// 1. the guest asks; the host holds the clock and answers with the tick it stands at;
/// 2. the guest plays the steps up to that tick and then edits its own copy;
/// 3. "Apply" saves the guest's copy and sends it to the host;
/// 4. the host restarts everyone from that save, exactly like a resync from its own.
/// Only one guest edits at a time. "Cancel" (guest or host) restarts everyone from the host's game.
/// </summary>
public static partial class Session {
 enum EditState_ { None, Asked, CatchingUp, Editing, Sending }

 // Guest
 static EditState_ editState;
 static int editTick;
 static List<Frame>? editFrames;
 static int editFrame;

 // Host
 static Peer? editPeer;
 static byte[]? editedGame;
 static readonly GameCheckpointReceiver editReceiver = new GameCheckpointReceiver();

 internal static bool GuestEditing => editState == EditState_.Editing;
 internal static bool GuestEditBusy => editState != EditState_.None;
 internal static bool HostEditHeld => editPeer != null || editedGame != null;

 static void ResetGuestEdit() {
  editState = EditState_.None; editFrames = null;
  editPeer = null; editedGame = null; editReceiver.Reset();
 }

 // ---- guest ----

 internal static void GuestAskEdit() {
  if (editState != EditState_.None || client == null || !client.Connected || lockClient == null || !lockClientCheckpointVerified || lockClient.Phase == LockPhase.Faulted) return;
  editState = EditState_.Asked;
  client.Send(Kind.EditRequest, Array.Empty<byte>());
 }

 static void GuestEditAnswer(Frame frame) {
  var (ok, tick, reason) = Wire.Decode(frame.Payload, r => (r.ReadBoolean(), r.ReadInt32(), Wire.Text(r)));
  if (editState != EditState_.Asked) return;
  if (!ok) { editState = EditState_.None; Notify(CoopUi.T("Edit.Refused." + reason)); return; }
  editTick = tick;
  editState = EditState_.CatchingUp;
 }

 internal static void GuestApplyEdit() {
  if (editState != EditState_.Editing || client == null) return;
  ModHooks.CloseEditors?.Invoke();
  editState = EditState_.Sending;
  var peer = client;
  LongEventHandler.QueueLongEvent(() => {
   if (editState != EditState_.Sending || !ReferenceEquals(client, peer)) return;
   try {
    editFrames = GameCheckpointWire.Encode(1, GameCheckpointWire.Pack(NativeGameCheckpoint.Capture()));
    editFrame = 0;
   } catch (Exception e) {
    Log.Error("[RimCoop] Could not save the edited colony: " + e);
    GuestCancelEdit();
   }
  }, "RimCoopNativeGameCheckpoint", false, null);
 }

 internal static void GuestCancelEdit() {
  if (editState == EditState_.None) return;
  editState = EditState_.None; editFrames = null;
  client?.Send(Kind.EditCancel, Array.Empty<byte>());
 }

 // ---- both, every frame ----

 internal static void UpdateGuestEdit() {
  if (editState != EditState_.None) {
   if (client == null || !client.Connected || lockClient == null) { editState = EditState_.None; editFrames = null; }
   else if (editState == EditState_.CatchingUp && lockClient.Tick == editTick && guestSteps.Count == 0) {
    editState = EditState_.Editing;
    Inform(CoopUi.T("Edit.Started"));
   } else if (editState == EditState_.Sending && editFrames != null) {
    while (editFrame < editFrames.Count && client.OutgoingCount < 8) { client.Send(editFrames[editFrame].Kind, editFrames[editFrame].Payload); editFrame++; }
   }
  }
  if (editPeer != null && !editPeer.Connected) { editPeer = null; editReceiver.Reset(); if (guests.Count > 0) LockstepScheduleResync("the editing player left", urgent: true); }
  // The save arrived but the restart could not begin (another one was under way): try again.
  if (editedGame != null && !checkpointCaptureQueued && !lockHostReloadPending && checkpointWaiting.Count == 0) {
   if (guests.Count == 0) editedGame = null;
   else LockstepScheduleResync("a guest finished editing", urgent: true);
  }
 }

 // ---- host ----

 static bool HostHandleEditFrame(Peer peer, Frame frame) {
  switch (frame.Kind) {
   case Kind.EditRequest: {
    // Without the editor the setting is hidden, and only a changed client would ask.
    string refuse = !RimCoopSettings.Current.guestEditors || ModHooks.EditorPresent?.Invoke() != true ? "Off"
     : editPeer != null || editedGame != null ? "Taken"
     : lockHost == null || lockHost.Phase != LockPhase.Running || worldBusy || lockAwaitingCheckpointReady || lockWaiting.Count > 0
      || checkpointWaiting.Count > 0 || checkpointCaptureQueued || lockHostReloadPending || HostOnlyWindows.AnyOpen || GravshipCutscene.Running
      || ModHooks.EditorOpen?.Invoke() == true ? "Busy" : "";
    if (refuse.Length == 0) { editPeer = peer; editReceiver.Reset(); Inform(CoopUi.T("Edit.HostStarted", NameOf(peer))); }
    int tick = lockHost?.Tick ?? 0;
    peer.Send(Kind.EditAnswer, Wire.Payload(w => { w.Write(refuse.Length == 0); w.Write(tick); Wire.Text(w, refuse); }));
    return true;
   }
   case Kind.EditCancel:
    if (ReferenceEquals(peer, editPeer)) { editPeer = null; editReceiver.Reset(); LockstepScheduleResync("a guest cancelled editing", urgent: true); }
    return true;
   case Kind.GameStateBegin:
   case Kind.GameStateChunk:
   case Kind.GameStateEnd: {
    // Frames of an edit the host has stopped meanwhile are dropped.
    if (!ReferenceEquals(peer, editPeer)) return true;
    var data = editReceiver.Accept(frame);
    if (data == null) return true;
    editedGame = GameCheckpointWire.Unpack(data);
    editPeer = null; editReceiver.Reset();
    Log.Message("[RimCoop] " + NameOf(peer) + " sent the edited colony (" + editedGame.Length + " bytes).");
    LockstepScheduleResync("a guest finished editing", urgent: true);
    return true;
   }
   default: return false;
  }
 }

 internal static void HostStopGuestEdit() {
  if (editPeer == null) return;
  var peer = editPeer;
  editPeer = null; editReceiver.Reset();
  if (peer.Connected) peer.Send(Kind.EditCancel, Array.Empty<byte>());
  LockstepScheduleResync("the host stopped the guest's editing", urgent: true);
 }

 /// <summary>The checkpoint of the coming restart: the edited colony, when a guest sent one.</summary>
 static byte[]? TakeEditedGame() {
  var data = editedGame; editedGame = null;
  if (data == null) return null;
  // The colony as it was stays in the host's saves; without that copy the edit is not applied.
  try {
   string name = GenFile.SanitizedFileName("RimCoop before edit " + (Find.World?.info?.name ?? "colony") + " " + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss", System.Globalization.CultureInfo.InvariantCulture));
   GameDataSaveLoader.SaveGame(name);
   if (!GenFilePaths.AllSavedGameFiles.Any(f => System.IO.Path.GetFileNameWithoutExtension(f.Name) == name)) throw new System.IO.IOException("RimWorld did not create the save");
   Inform(CoopUi.T("Edit.BackupSaved", name));
   TidyBackups();
   return data;
  } catch (Exception e) {
   Log.Warning("[RimCoop] Could not save the colony before a guest's edit, the edit is dropped: " + e);
   Inform(CoopUi.T("Edit.BackupFailed"));
   return null;
  }
 }

 internal static string EditorName => editPeer == null ? "" : NameOf(editPeer);

 // ---- the panel at the top of the screen ----

 internal static void DrawGuestEdit() {
  bool guest = editState != EditState_.None, host = editPeer != null;
  if (!guest && !host || Current.ProgramState != ProgramState.Playing) return;
  const float width = 420f, height = 78f;
  var rect = new Rect((UI.screenWidth - width) / 2f, 40f, width, height);
  Find.WindowStack.ImmediateWindow(0x52434745, rect, WindowLayer.Super, () => {
   var r = rect.AtZero().ContractedBy(8f);
   Text.Font = GameFont.Small;
   Text.Anchor = TextAnchor.MiddleCenter;
   string text = host ? CoopUi.T("Edit.HostHolds", EditorName) : CoopUi.T(editState == EditState_.Editing ? "Edit.Mine" : editState == EditState_.Sending ? "Edit.Sending" : "Edit.Waiting");
   Widgets.Label(new Rect(r.x, r.y, r.width, 26f), text);
   Text.Anchor = TextAnchor.UpperLeft;
   float y = r.y + 32f, half = (r.width - 8f) / 2f;
   if (host) {
    if (CoopUi.SecondaryButton(new Rect(r.x + half / 2f, y, half, 28f), CoopUi.T("Edit.HostStop"))) HostStopGuestEdit();
   } else if (editState == EditState_.Editing) {
    if (CoopUi.PrimaryButton(new Rect(r.x, y, half, 28f), CoopUi.T("Edit.Apply"))) GuestApplyEdit();
    if (CoopUi.SecondaryButton(new Rect(r.x + half + 8f, y, half, 28f), CoopUi.T("Edit.Cancel"))) GuestCancelEdit();
   }
  });
 }
}

[HarmonyPatch(typeof(RimWorld.UIRoot_Play), nameof(RimWorld.UIRoot_Play.UIRootOnGUI))]
static class GuestEditPanelPatch {
 static void Postfix() => Session.DrawGuestEdit();
}
}
