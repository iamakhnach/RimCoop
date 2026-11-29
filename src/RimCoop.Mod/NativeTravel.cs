using System;
using System.Linq;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RimCoop {
internal static class TravelOrders {
 internal static string? ApplyLaunch(Intent command) {
  var ship = EditAddress.FindThing(command.Target);
  var launchable = ship?.TryGetComp<CompLaunchable>();
  if (ship == null || !ship.Spawned || ship.Faction != Faction.OfPlayer ||
      ship.Map.uniqueID.ToString() != command.Map || launchable == null)
   return "The transport is no longer available";

  var parts = command.Option.Split(new[] { '\u001f' }, 2);
  if (parts.Length != 2 || !WorldTargets.TryDecode(parts[0], out var destination) ||
      !destination.Tile.Valid || !Find.WorldGrid.InBounds(destination.Tile))
   return "Invalid destination";

  TransportersArrivalAction? action = null;
  if (parts[1] != "-") {
   var type = GenTypes.GetTypeInAnyAssembly(parts[1].Split('\u001d')[0]);
   if (type == null || !typeof(TransportersArrivalAction).IsAssignableFrom(type))
    return "Invalid arrival action";
   action = JobSync.DecodeFields(parts[1]) as TransportersArrivalAction;
   var group = ship.TryGetComp<CompTransporter>()?.TransportersInGroup(ship.Map);
   if (action == null || group == null || !action.StillValid(group, destination.Tile))
    return "The arrival option is no longer available";
  }

  launchable.TryLaunch(destination.Tile, action);
  return ship.Spawned ? "The transport could not launch" : null;
 }

 internal static string? ApplyCamp(Intent command) {
  var caravan = Find.WorldObjects.Caravans.FirstOrDefault(c => c.ID == command.Target && c.IsPlayerControlled);
  if (caravan == null || !WorldTargets.TryDecode(command.Option, out var destination) || caravan.Tile != destination.Tile)
   return "The caravan moved or is no longer available";
  var camp = (Command_Action)SettleInEmptyTileUtility.SetupCamp(caravan);
  if (camp.Disabled) return "The caravan cannot camp here";
  camp.action();
  return null;
 }
}

// Let the destination cursor, arrival menu and fuel confirmation finish on the issuing computer.
// The resulting TryLaunch call is the shared order, even when confirmation runs on a later frame.
[HarmonyPatch(typeof(CompLaunchable), "StartChoosingDestination")]
static class TransportDestinationPatch {
 internal static int Depth;
 static void Prefix() => Depth++;
 static void Finalizer() => Depth--;
}

[HarmonyPatch(typeof(CompLaunchable), nameof(CompLaunchable.TryLaunch))]
static class TransportLaunchPatch {
 static bool Prefix(CompLaunchable __instance, PlanetTile destinationTile, TransportersArrivalAction? arrivalAction) {
  if (!Session.LockstepInputActive || Session.InSimulation) return true;
  var ship = __instance.parent;
  if (!ship.Spawned || ship.Faction != Faction.OfPlayer || !destinationTile.Valid) return false;
  string? action = arrivalAction == null ? "-" : JobSync.EncodeFields(arrivalAction);
  if (action == null) {
   Session.Notify("This transport arrival option cannot be synchronized");
   return false;
  }
  Session.SubmitLockstep(ActionKind.Dialog, 0, value: (int)DialogSync.Op.LaunchTransporters,
   target: ship.thingIDNumber, mapId: ship.Map.uniqueID.ToString(),
   option: WorldTargets.Encode(new GlobalTargetInfo(destinationTile)) + "\u001f" + action);
  return false;
 }
}

[HarmonyPatch(typeof(SettleInEmptyTileUtility), nameof(SettleInEmptyTileUtility.SetupCamp))]
static class CaravanCampPatch {
 static void Postfix(Caravan caravan, Command __result) {
  if (!Session.LockstepInputActive || !(__result is Command_Action camp)) return;
  var original = camp.action;
  camp.action = () => {
   if (Session.InSimulation) {
    original();
    return;
   }
   Session.SubmitLockstep(ActionKind.Dialog, 0, value: (int)DialogSync.Op.CaravanCamp,
    target: caravan.ID, option: WorldTargets.Encode(new GlobalTargetInfo(caravan.Tile)));
  };
 }
}
}
