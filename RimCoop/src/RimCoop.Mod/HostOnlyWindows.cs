using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// Windows too intricate to replay as commands (choosing new wanderers after the colony is lost,
/// configuring an ideoligion from scratch, editing an ideoligion outside a reform): in co-op only the
/// host opens them. The host's copy changes while the window is open; when it closes, a fresh checkpoint
/// of the host's game restarts every guest, so everyone continues from the host's result.
/// A guest gets a message instead of the window.
/// </summary>
internal static class HostOnlyWindows {
 static readonly string[] TypeNames = {
  "RimWorld.Dialog_ChooseNewWanderers", "RimWorld.Dialog_ConfigureIdeo",
  "RimWorld.Dialog_EditIdeoStyleItems", "RimWorld.Dialog_EditPrecept", "RimWorld.Dialog_EditDeity", "RimWorld.Dialog_EditIdeoDescription",
 };
 // Editing windows that are part of a reform: the reform itself is synchronized (NativeScribe.cs).
 static readonly HashSet<string> ReformParts = new HashSet<string>(StringComparer.Ordinal) {
  "RimWorld.Dialog_EditIdeoStyleItems", "RimWorld.Dialog_EditPrecept", "RimWorld.Dialog_EditDeity", "RimWorld.Dialog_EditIdeoDescription",
 };
 // Moving the colony to a new place (the Archonexus quest): the quest opens its first window from a tick, in the
 // simulation. Only the host takes the whole way (choose what to take, cinematic, choose the tile, generate the new map);
 // the move itself is one resync of everyone after the map is made (see MoveColonyResyncPatch), not when this window closes.
 const string MoveColonyWindow = "RimWorld.Dialog_ChooseThingsForNewColony";
 static HashSet<Type> Types => types ??= new HashSet<Type>(TypeNames.Select(n => GenTypes.GetTypeInAnyAssembly(n)).Where(t => t != null)!);
 static HashSet<Type>? types;
 static readonly List<Window> open = new List<Window>();

 // Windows of other mods that the game opens from a tick on every computer and that change the game with each
 // click (trade, gambling, dice and a fight inside): no list of commands covers them (RimCoop Connector names them).
 // Only the host gets one. While it is open the shared clock is held and the host's clicks run natively, as in a
 // solo game; closing it restarts every guest from the host's game.
 static readonly HashSet<string> solo = new HashSet<string>(StringComparer.Ordinal);
 internal static void AddSolo(string typeName) => solo.Add(typeName);

 /// <summary>One of them is open on the host: no ticks, no interception of the host's clicks.</summary>
 internal static bool SoloHeld {
  get {
   // Nothing is forgotten here: this is asked while a window is still closing, before OnRemoved sends its resync.
   foreach (var window in open) if (IsSolo(window) && Find.WindowStack.IsOpen(window)) return true;
   return false;
  }
 }

 // A question or a choice that a solo window asks (a confirmation, a node tree) often outlives it: it is solo too,
 // or its answer, given after the resync, would change the host's game alone.
 static readonly List<Window> followUps = new List<Window>();

 internal static bool IsSolo(Window window) => solo.Contains(window.GetType().FullName) || followUps.Contains(window);

 internal static bool AnyOpen {
  get {
   if (MoveColonyResyncPatch.Choosing) return true;
   if (open.Count == 0) return false;
   open.RemoveAll(w => !Find.WindowStack.IsOpen(w));
   return open.Count > 0;
  }
 }

 static bool Applies(Window window) {
  if (!Types.Contains(window.GetType())) return false;
  // Nor inside a mod's window that is already the host's alone: its own closing sends the resync.
  if (ReformParts.Contains(window.GetType().FullName) && (SoloHeld || Find.WindowStack.Windows.Any(w => w is Dialog_ReformIdeo))) return false;
  return Current.ProgramState == ProgramState.Playing;
 }

 /// <summary>WindowStack.Add: false when the window must not open here.</summary>
 internal static bool OnAdd(Window window) {
  if (Session.LockstepControllingClock && Current.ProgramState == ProgramState.Playing && IsSolo(window)) {
   if (!Session.Hosting) { Session.Notify(CoopUi.T("HostOnly.Solo")); return false; }
   if (!open.Contains(window)) open.Add(window);
   Log.Message("[RimCoop] Host opened " + window.GetType().Name + ": the game waits, guests continue from the host's result when it closes.");
   return true;
  }
  if (Session.LockstepControllingClock && Session.Hosting && !Session.InSimulation && (window is Dialog_NodeTree || window is Dialog_MessageBox) && SoloHeld) {
   followUps.Add(window);
   open.Add(window);
   return true;
  }
  if (Session.LockstepControllingClock && Current.ProgramState == ProgramState.Playing && window.GetType().FullName == MoveColonyWindow) {
   if (!Session.Hosting) { Session.Notify(CoopUi.T("HostOnly.MoveColony")); return false; }
   MoveColonyResyncPatch.Begin();
   Log.Message("[RimCoop] Host opened " + window.GetType().Name + ": everyone continues from the host's game once the new map is made.");
   return true;
  }
  // A replayed command opens windows for its sender alone, and these change the game as they open:
  // inside the simulation they open for nobody.
  if (Session.LockstepControllingClock && Session.InSimulation && Session.CurrentCommandScope != null && Applies(window)) {
   Log.Warning("[RimCoop] " + window.GetType().Name + " was not opened by a shared command: only the host opens it, from the game's own screen.");
   return false;
  }
  if (!Session.LockstepControllingClock || Session.InSimulation || !Applies(window)) return true;
  if (!Session.Hosting) { Session.Notify("Only the host can do this in co-op; ask the host"); return false; }
  if (!open.Contains(window)) open.Add(window);
  Log.Message("[RimCoop] Host opened " + window.GetType().Name + ": guests continue from the host's result when it closes.");
  return true;
 }

 /// <summary>WindowStack.TryRemove: the host's window closed — everyone restarts from the host's game.</summary>
 internal static void OnRemoved(Window window) {
  if (!open.Remove(window)) return;
  // A dialogue that opens its continuation and closes itself: the resync (which would take the new window from the
  // host too) waits for the last solo window.
  if (IsSolo(window) && SoloHeld) return;
  // A solo window's result is only in the host's game: no tick may run between closing it and the resync.
  bool urgent = IsSolo(window);
  followUps.Remove(window);
  if (Session.Hosting) Session.RequestResync("the host finished " + window.GetType().Name, urgent: urgent);
 }
}

[HarmonyPatch(typeof(WindowStack), nameof(WindowStack.Add))]
static class HostOnlyWindowAddPatch {
 [HarmonyPriority(Priority.High)]
 static bool Prefix(Window window) => window == null || HostOnlyWindows.OnAdd(window);
}

[HarmonyPatch(typeof(WindowStack), nameof(WindowStack.TryRemove), new[] { typeof(Window), typeof(bool) })]
static class HostOnlyWindowRemovePatch {
 static void Postfix(Window window, bool __result) { if (__result && window != null) HostOnlyWindows.OnRemoved(window); }
}
}
