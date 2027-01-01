using System;
using System.IO;
using System.Linq;
using RimCoop.Core;
using Verse;

namespace RimCoop {
// Captures a private, short-lived native RimWorld save for an initial client
// Game load. It never overwrites the player's named colony save.
internal static class NativeGameCheckpoint {
 // Set while a received checkpoint waits to be loaded; deleted once the load finishes.
 internal static string? PendingPath;
 internal static Exception? LoadError { get; private set; }
 internal static byte[] Capture(){
  if(Current.ProgramState!=ProgramState.Playing||Current.Game==null)throw new InvalidOperationException("A live colony is required for a native game checkpoint");
  string name="RimCoopSync-"+Guid.NewGuid().ToString("N");
  CoopSaveProtection.SaveChecked(name);
  var file=GenFilePaths.AllSavedGameFiles.FirstOrDefault(f=>string.Equals(Path.GetFileNameWithoutExtension(f.Name),name,StringComparison.Ordinal));
  if(file==null)throw new IOException("RimWorld did not create the temporary checkpoint file");
  try{var bytes=File.ReadAllBytes(file.FullName);if(bytes.Length==0||bytes.Length>GameCheckpointWire.MaxBytes)throw new InvalidDataException("Native checkpoint is empty or exceeds the transfer limit");return bytes;}
  finally{try{file.Delete();}catch(Exception e){Log.Warning("[RimCoop] Could not remove temporary checkpoint: "+e.Message);}}
 }
 // The checkpoint must be loaded through RimWorld's normal flow: GameDataSaveLoader.LoadGame
 // switches to the Play scene, Root_Play.Start creates UIRoot_Play and only then loads the
 // file. Calling SavedGameLoaderNow directly from the entry scene crashes in Find.MapUI.
 // Loading from an active colony is allowed: GameDataSaveLoader replaces the local game, which
 // is exactly what an existing guest must do when another peer joins and everyone reloads.
 internal static void Load(byte[] bytes){
  WriteAndLoad(GameCheckpointWire.Unpack(bytes),"RimCoopClient-");
 }
 // The host also continues from the checkpoint it captured, so derived state that the save
 // rebuilds (room temperatures, rooms/regions, effecters, geysers) is reconstructed identically
 // on every peer instead of letting the host continue from its live values.
 internal static void LoadForHost(byte[] bytes){
  if(Current.ProgramState!=ProgramState.Playing||Current.Game==null)throw new InvalidOperationException("A live colony is required to reload the checkpoint");
  WriteAndLoad(bytes,"RimCoopHost-");
 }
 static void WriteAndLoad(byte[] bytes,string prefix){
  if(bytes==null||bytes.Length==0||bytes.Length>GameCheckpointWire.MaxBytes)throw new InvalidDataException("Invalid native checkpoint payload");
  string name=prefix+Guid.NewGuid().ToString("N");string path=GenFilePaths.FilePathForSavedGame(name);File.WriteAllBytes(path,bytes);
  ModHooks.ColonyReloading?.Invoke();
  try{PendingPath=path;LoadError=null;GameDataSaveLoader.LoadGame(new FileInfo(path));}
  catch{DeletePending();throw;}
 }
 internal static void NoteLoadError(Exception? error){
  if(PendingPath!=null && error!=null && LoadError==null)LoadError=error;
 }
 internal static void DeletePending(){
  string? path=PendingPath;PendingPath=null;LoadError=null;
  if(path==null)return;
  try{File.Delete(path);}catch(Exception e){Log.Warning("[RimCoop] Could not remove client checkpoint: "+e.Message);}
 }
}

/// <summary>
/// Loading the shared colony draws random numbers: things that come back onto the map pick some of their state
/// from Rand while spawning (a fire's next spread, for one, is not saved). Each computer's Rand was wherever its
/// own game had left it, so after loading the very same save the host's and a guest's fires spread on different
/// ticks: 74 ticks after a guest rejoined, a fire appeared only on the host. A co-op checkpoint now loads with
/// the same seed on every computer.
/// </summary>
[HarmonyLib.HarmonyPatch(typeof(Game), nameof(Game.LoadGame))]
static class CheckpointLoadSeedPatch {
 const int Seed = 0x52434F50;
 static void Prefix(out bool __state) {
  __state = Session.InCoopSession && NativeGameCheckpoint.PendingPath != null;
  if (__state) Rand.PushState(Seed);
 }
 static void Finalizer(bool __state, Exception? __exception) {
  if (!__state) return;
  NativeGameCheckpoint.NoteLoadError(__exception);
  Rand.PopState();
 }
}

/// <summary>Game.LoadGame logs and swallows failed map finalization, so record it before it reports a playable world.</summary>
[HarmonyLib.HarmonyPatch(typeof(Map), nameof(Map.FinalizeLoading))]
static class CheckpointMapLoadFailurePatch {
 static void Finalizer(Exception? __exception) => NativeGameCheckpoint.NoteLoadError(__exception);
}
}
