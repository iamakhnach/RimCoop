using System;
using System.Linq;
using RimCoop.Core;
using Verse;

namespace RimCoop {
public static partial class Session {
 static void QueueNativeCheckpoint(){
  checkpointWaiting.RemoveWhere(p=>!p.Connected);
  if(checkpointCaptureQueued||lockHostReloadPending||checkpointWaiting.Count==0||server==null||worldBusy||Current.ProgramState!=ProgramState.Playing)return;
  // Not in the middle of a gravship cutscene: such a save holds a half-done takeoff or landing (it broke both games once).
  if(GravshipCutscene.Running)return;
  // Snapshot the waiters now: the capture runs in a LongEvent and its world barrier must not
  // re-arm the same peers (that caused an endless capture loop).
  var targets=checkpointWaiting.Where(p=>guests.Contains(p)).ToArray();
  checkpointWaiting.Clear();
  if(targets.Length==0){LockstepResumeIfIdle();return;}
  LockstepBeforeCheckpointCapture();
  checkpointCaptureQueued=true;
  var captureServer=server;
  var captureGame=Current.Game;
  Log.Message("[RimCoop] Saving the colony for "+targets.Length+" joining player(s)…");CoopLog.Write("NET","Saving the colony for "+targets.Length+" joining player(s)");
  Action capture=()=>{
   if(!ReferenceEquals(server,captureServer))return;
   try{
    if(!ReferenceEquals(Current.Game,captureGame)){
     foreach(var peer in targets)if(peer.Connected)checkpointWaiting.Add(peer);
     return;
    }
    var clock=System.Diagnostics.Stopwatch.StartNew();
    byte[] data=NativeGameCheckpoint.Capture();
    long captureMs=clock.ElapsedMilliseconds;
    lockHostCheckpoint=data;
    lockHostReloadPending=true;
    LockstepPreSendCheckpoint(targets,data);
    Log.Message("[RimCoop] Captured native game checkpoint for "+targets.Length+" client(s), "+data.Length+" bytes in "+captureMs+" ms ("+lockPreSentBytes+" bytes compressed, queued in "+(clock.ElapsedMilliseconds-captureMs)+" ms); reloading the host from it while the guests load it.");
   }
   catch(Exception e){lockResyncInProgress="";Log.Error("[RimCoop] Could not capture native client game: "+e);foreach(var peer in targets){try{peer.Send(Kind.Error,Wire.Payload(w=>Wire.Text(w,"Could not prepare native game copy")));}catch{}peer.Dispose();}LockstepResumeIfIdle();}
   finally{checkpointCaptureQueued=false;QueueNativeCheckpoint();}
  };
#if RIMCOOP_QA
  // A window the OS hides stops repainting, and the game then never runs a queued synchronous long event: the joining
  // player would wait for the snapshot for ever. QA captures at once in that case (and says so).
  if(!QaPatchCoverage.WindowRendering){Log.Warning("[RimCoop QA CHECKPOINT] the game window is not repainting: capturing the checkpoint directly instead of through a long event");capture();return;}
#endif
  LongEventHandler.QueueLongEvent(capture,"RimCoopNativeGameCheckpoint",false,null);
 }
 static void PumpNativeCheckpoints(){
  foreach(var entry in checkpointSenders.ToArray()){
   var peer=entry.Key;var transfer=entry.Value;if(!peer.Connected){checkpointSenders.Remove(peer);continue;}
   if(!transfer.Began){if(peer.OutgoingCount>=8)continue;peer.Send(Kind.GameStateBegin,GameCheckpointWire.Begin(transfer.Revision,transfer.Data).Payload);transfer.Began=true;}
   int chunks=0;while(transfer.Offset<transfer.Data.Length&&chunks<2&&peer.OutgoingCount<8){int count=Math.Min(GameCheckpointWire.ChunkBytes,transfer.Data.Length-transfer.Offset);var bytes=new byte[count];Buffer.BlockCopy(transfer.Data,transfer.Offset,bytes,0,count);peer.Send(Kind.GameStateChunk,GameCheckpointWire.Chunk(transfer.Revision,transfer.Offset,bytes).Payload);transfer.Offset+=count;chunks++;}
   if(transfer.Offset==transfer.Data.Length&&peer.OutgoingCount<8){peer.Send(Kind.GameStateEnd,GameCheckpointWire.End(transfer.Revision).Payload);checkpointSenders.Remove(peer);LockstepCheckpointSent(peer);}
  }
  QueueNativeCheckpoint();
 }
 static void ReceiveNativeCheckpoint(Frame frame){
  var data=checkpointReceiver.Accept(frame);if(data==null)return;
#if RIMCOOP_QA
  if(lockClient!=null)RandCallTrace.Dump("CLIENT");
#endif
  // A new checkpoint replaces the local game on first join and on every later reload (another
  // peer joining restarts the clock for everyone from the same save).
  if(lockClientPending)throw new System.IO.InvalidDataException("Received another checkpoint while the previous checkpoint was loading");
  lockClient=null;lockClientCheckpointVerified=false;lockClientPending=true;lockLoadCompleted=false;lockRandReady=false;
  lockClientPreviousGame=Current.Game;
  lockClientLoadDeadline=UnityEngine.Time.realtimeSinceStartup+120;
  ClearGuestSteps();
  lockFilthPayload=null;lockPatherPayload=null;
  try{nativeClientLoaded=true;NativeGameCheckpoint.Load(data);Status="Loading native shared colony";}catch{nativeClientLoaded=false;throw;}
 }
}
}
