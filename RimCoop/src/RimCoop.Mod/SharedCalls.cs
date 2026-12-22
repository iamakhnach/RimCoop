using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RimCoop {
/// <summary>
/// Orders of this player's interface that are more than one call of a game method, or need a check when they run.
/// Every method here is synchronized (CallSync.Specs lists them): called from the interface it is sent, and its body
/// runs inside the shared simulation on every peer. In a single-player game it simply runs.
/// </summary>
internal static class SharedCalls {
 /// <summary>The order is no longer possible: the player who gave it is told why.</summary>
 internal sealed class Refused : Exception { internal Refused(string message) : base(message) { } }

 internal static bool Capturing => EditWatch.Active && !Session.InSimulation;

 /// <summary>Buttons whose whole dialog runs on this computer; what they decide on is sent from here.</summary>
 internal static bool OwnsButton(Command c) {
  if (c is Command_SetTargetFuelLevel || c is Command_Settle) return true;
  var owner = (c as Command_Action)?.action?.Method.DeclaringType;
  while (owner?.DeclaringType != null) owner = owner.DeclaringType;
  return owner == typeof(CaravanMergeUtility);
 }

 [MethodImpl(MethodImplOptions.NoInlining)]
 internal static void SetTargetFuel(List<CompRefuelable> refuelables, int level) {
  foreach (var fuel in refuelables) fuel.TargetFuelLevel = level;
 }

 [MethodImpl(MethodImplOptions.NoInlining)]
 internal static void SettleCaravan(Caravan caravan, PlanetTile tile) {
  if (!caravan.IsPlayerControlled || caravan.Tile != tile || !TileFinder.IsValidTileForNewSettlement(tile)) throw new Refused("The caravan moved or is no longer available");
  SettleInEmptyTileUtility.Settle(caravan);
 }

 [MethodImpl(MethodImplOptions.NoInlining)]
 internal static void SettleMap(Map map) {
  if (map.Parent == null || !map.Parent.CanBeSettled.Accepted) throw new Refused("This choice is no longer available");
  SettleInExistingMapUtility.Settle(map);
 }

 [MethodImpl(MethodImplOptions.NoInlining)]
 internal static void CancelHemogenOperation(Pawn pawn) {
  var bill = pawn.BillStack?.Bills.FirstOrDefault(b => b.recipe == RecipeDefOf.ExtractHemogenPack);
  if (bill != null) pawn.BillStack!.Delete(bill);
 }
}

[HarmonyPatch(typeof(SettleInEmptyTileUtility), nameof(SettleInEmptyTileUtility.Settle))]
static class SettleCaravanPatch {
 static bool Prefix(Caravan caravan) {
  if (!SharedCalls.Capturing) return true;
  SharedCalls.SettleCaravan(caravan, caravan.Tile);
  return false;
 }
}

[HarmonyPatch(typeof(SettleInExistingMapUtility), nameof(SettleInExistingMapUtility.Settle))]
static class SettleMapPatch {
 static bool Prefix(Map map) {
  if (!SharedCalls.Capturing) return true;
  SharedCalls.SettleMap(map);
  return false;
 }
}

/// <summary>The game changes the owner type of beds once a screen frame, against a double press. Two players' commands may
/// run in one frame on one computer and in two on another: inside the shared simulation every one of them counts.</summary>
[HarmonyPatch(typeof(Building_Bed), nameof(Building_Bed.SetBedOwnerTypeByInterface))]
static class BedOwnerFramePatch {
 static readonly AccessTools.FieldRef<int> lastFrame = AccessTools.StaticFieldRefAccess<int>(AccessTools.Field(typeof(Building_Bed), "lastBedOwnerSetChangeFrame"));
 static void Prefix() { if (Session.InSimulation) lastFrame() = -1; }
}

/// <summary>The "target fuel level" button works on every selected building of its kind, which it collects while it is pressed.</summary>
[HarmonyPatch(typeof(Command_SetTargetFuelLevel), nameof(Command_SetTargetFuelLevel.ProcessInput))]
static class TargetFuelButtonPatch {
 static readonly AccessTools.FieldRef<Command_SetTargetFuelLevel, List<CompRefuelable>> group = AccessTools.FieldRefAccess<Command_SetTargetFuelLevel, List<CompRefuelable>>("refuelables");
 static readonly AccessTools.FieldRef<Dialog_Slider, Action<int>> confirm = AccessTools.FieldRefAccess<Dialog_Slider, Action<int>>("confirmAction");
 static void Postfix(Command_SetTargetFuelLevel __instance) {
  if (!SharedCalls.Capturing || !(Find.WindowStack.Windows.LastOrDefault(w => w is Dialog_Slider) is Dialog_Slider slider)) return;
  var refuelables = group(__instance)?.Distinct().ToList();
  if (refuelables != null) confirm(slider) = level => SharedCalls.SetTargetFuel(refuelables, level);
 }
}
}
