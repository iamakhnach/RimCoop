using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>The schedule tab's "paste" writes the list of hours itself, past SetAssignment, so it changed one game only.</summary>
[HarmonyPatch(typeof(PawnColumnWorker_CopyPasteTimetable), "PasteTo")]
static class TimetablePastePatch {
 static readonly FieldInfo clipboard = AccessTools.Field(typeof(PawnColumnWorker_CopyPasteTimetable), "clipboard");
 static bool Prefix(Pawn p) {
  if (!SharedCalls.Capturing) return true;
  if (clipboard.GetValue(null) is List<TimeAssignmentDef> hours && hours.Count == 24) SharedCalls.PasteTimetable(p, string.Join(",", hours.Select(h => h.defName)));
  return false;
 }
}

/// <summary>The bookcase tab drops a book right in its row: the call is caught while the row is drawn. The xenogerm
/// window does the same to a gene bank from the menu of a genepack ("eject").</summary>
[HarmonyPatch(typeof(ITab_ContentsBooks), "DoRow")]
static class BookcaseRowPatch {
 internal static int Depth;
 static void Prefix() => Depth++;
 static Exception? Finalizer(Exception? __exception) { Depth--; return __exception; }
}

[HarmonyPatch]
static class BookcaseDropPatch {
 static MethodBase TargetMethod() => AccessTools.Method(typeof(ThingOwner), "TryDrop",
  new[] { typeof(Thing), typeof(IntVec3), typeof(Map), typeof(ThingPlaceMode), typeof(int), typeof(Thing).MakeByRefType(), typeof(Action<Thing, int>), typeof(Predicate<IntVec3>) });
 static bool Prefix(ThingOwner __instance, Thing thing, ref Thing? __5, ref bool __result) {
  if (!SharedCalls.Capturing) return true;
  if (BookcaseRowPatch.Depth > 0 && __instance.Owner is Building_Bookcase shelf) SharedCalls.DropFromBookcase(shelf, thing);
  else if (__instance.Owner is CompGenepackContainer bank && Current.ProgramState == ProgramState.Playing && NativeInputEvent.IsPlayerInput() && Find.WindowStack.IsOpen<Dialog_CreateXenogerm>())
   SharedCalls.EjectGenepack(bank.parent, thing);
  else return true;
  __5 = null;
  __result = false;
  return false;
 }
}

/// <summary>Removing an item on the tab of a forming caravan (drop from a pawn, or take off the list to gather).</summary>
[HarmonyPatch]
static class FormingCaravanDropPatch {
 static IEnumerable<MethodBase> TargetMethods() =>
  typeof(ITab_Pawn_FormingCaravan).GetNestedTypes(BindingFlags.NonPublic).SelectMany(AccessTools.GetDeclaredMethods).Where(m => m.Name.Contains("DoDropThing"));
 static readonly MethodInfo selected = AccessTools.PropertyGetter(typeof(ITab), "SelPawn");
 static bool Prefix(object __instance, int __0) {
  if (!SharedCalls.Capturing) return true;
  var type = __instance.GetType();
  if (AccessTools.Field(type, "<>4__this")?.GetValue(__instance) is ITab tab && selected.Invoke(tab, null) is Pawn pawn && AccessTools.Field(type, "thingDef")?.GetValue(__instance) is ThingDef def)
   SharedCalls.DropFromFormingCaravan(pawn, AccessTools.Field(type, "singleThingForClosure")?.GetValue(__instance) as Thing, def, __0);
  return false;
 }
}

/// <summary>Opening the game's menu cancels a ship or Archonexus countdown. In co-op it cancelled it for that player
/// alone, and the ending then happened in the other games only: opening the menu no longer cancels it.</summary>
[HarmonyPatch(typeof(MainTabWindow_Menu), nameof(MainTabWindow_Menu.PreOpen))]
static class MenuKeepsCountdownPatch {
 internal static bool Opening;
 static void Prefix() => Opening = Session.LockstepControllingClock;
 static Exception? Finalizer(Exception? __exception) { Opening = false; return __exception; }
}

[HarmonyPatch]
static class CountdownCancelPatch {
 static IEnumerable<MethodBase> TargetMethods() {
  foreach (var name in new[] { "RimWorld.ShipCountdown:CancelCountdown", "RimWorld.ArchonexusCountdown:CancelCountdown" })
   if (AccessTools.Method(name) is MethodInfo method) yield return method;
 }
 static bool Prefix() => !MenuKeepsCountdownPatch.Opening;
}

/// <summary>The "forced" reset in the apparel column of the assign tab calls the handler directly.</summary>
[HarmonyPatch(typeof(OutfitForcedHandler), nameof(OutfitForcedHandler.Reset))]
static class ForcedApparelResetPatch {
 static bool Prefix(OutfitForcedHandler __instance) {
  if (!SharedCalls.Capturing || !NativeInputEvent.IsPlayerInput()) return true;
  foreach (var map in Find.Maps)
   foreach (var pawn in map.mapPawns.AllPawns)
    if (pawn.outfits?.forcedHandler == __instance) { SharedCalls.ResetForcedApparel(pawn); return false; }
  return true;
 }
}

/// <summary>
/// The check boxes of the prisoner tab (convert, bloodfeed, hemogen farm, mods' own) fill a set that the watcher of the
/// guest tracker's fields does not read. The box can be drag-painted and notices a click by polling, so the change may
/// come while IMGUI draws, which is not an input event: any changed value outside the simulation is the player's.
/// </summary>
[HarmonyPatch(typeof(Pawn_GuestTracker), nameof(Pawn_GuestTracker.ToggleNonExclusiveInteraction))]
static class PrisonerCheckPatch {
 static readonly AccessTools.FieldRef<Pawn_GuestTracker, Pawn> owner = AccessTools.FieldRefAccess<Pawn_GuestTracker, Pawn>("pawn");
 static bool Prefix(Pawn_GuestTracker __instance, PrisonerInteractionModeDef def, bool enabled) {
  if (!SharedCalls.Capturing || Current.ProgramState != ProgramState.Playing) return true;
  var pawn = owner(__instance);
  if (pawn == null || def == null || !def.isNonExclusiveInteraction || __instance.IsInteractionEnabled(def) == enabled) return false;
  // Painted boxes ask again every frame until the order comes back.
  if (NativeInputEvent.IsPlayerInput() || !NativeInputEvent.PaintedRecently("prisoner:" + pawn.thingIDNumber + ":" + def.defName + ":" + enabled))
   SharedCalls.SetPrisonerCheck(pawn, def, enabled);
  return false;
 }
}

/// <summary>What ticking a box does besides (the hemogen operation) is part of the same command.</summary>
[HarmonyPatch(typeof(ITab_Pawn_Visitor), nameof(ITab_Pawn_Visitor.NonExclusiveInteractionToggled))]
static class PrisonerCheckAfterPatch {
 static bool Prefix() => !SharedCalls.Capturing;
}

/// <summary>The pins of the history tab. A pinned entry is never thrown out of the archive, which is part of the save.</summary>
[HarmonyPatch]
static class ArchivePinPatch {
 static IEnumerable<MethodBase> TargetMethods() {
  yield return AccessTools.Method(typeof(Archive), nameof(Archive.Pin));
  yield return AccessTools.Method(typeof(Archive), nameof(Archive.Unpin));
 }
 static bool Prefix(MethodBase __originalMethod, IArchivable __0) {
  if (!SharedCalls.Capturing || Current.ProgramState != ProgramState.Playing || !NativeInputEvent.IsPlayerInput() || __0 == null) return true;
  SharedCalls.SetArchivePin(__0.GetUniqueLoadID(), __originalMethod.Name == nameof(Archive.Pin));
  return false;
 }
}

/// <summary>Saving and deleting a saved xenogerm (Biotech): the list is part of the save, not of the player's files.</summary>
[HarmonyPatch(typeof(CustomXenogermUtility), nameof(CustomXenogermUtility.SaveXenogermTemplate))]
static class XenogermSavePatch {
 static bool Prefix(string xenoTypeName, XenotypeIconDef iconDef, List<Genepack> selectedGenepacks, ref AcceptanceReport __result) {
  // With no name or no genepacks the game only says why it cannot save.
  if (!SharedCalls.Capturing || xenoTypeName.NullOrEmpty() || selectedGenepacks.NullOrEmpty()) return true;
  SharedCalls.SaveXenogerm(xenoTypeName, iconDef, string.Join(",", selectedGenepacks.Select(g => g.thingIDNumber)));
  __result = true;
  return false;
 }
}

[HarmonyPatch(typeof(CustomXenogermDatabase), nameof(CustomXenogermDatabase.Remove))]
static class XenogermDeletePatch {
 static bool Prefix(CustomXenogermDatabase __instance, CustomXenogerm __0) {
  if (!SharedCalls.Capturing || !NativeInputEvent.IsPlayerInput()) return true;
  int index = __instance.CustomXenogermsForReading.IndexOf(__0);
  if (index >= 0) SharedCalls.DeleteXenogerm(index, __0.name);
  return false;
 }
}
}
