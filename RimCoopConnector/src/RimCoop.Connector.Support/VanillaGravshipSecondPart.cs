using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RimCoop {
internal static partial class VanillaExpandedWindows {
 // ---- Gravships, chapter 2: escape pods and war pods --------------------------------------

 static Type? escapePod, evacuationButton, evacuationState, warpod;

 static void EscapePods() {
  escapePod = Named("VanillaGravshipExpanded2.CompEscapePod"); if (escapePod == null) return;
  evacuationState = Named("VanillaGravshipExpanded2.VGE2_MapComponent")!;
  evacuationButton = Named("VanillaGravshipExpanded2.Command_Toggle_NoInheritInteractions")!;
  Sync(nameof(SetEvacuation));
  Sync(nameof(ClaimEscapePod));
  Prefix(evacuationState, "set_EvacuationActive", nameof(EvacuationPrefix));
  // Claiming an abandoned pod also happens after a cursor this player opened ("put someone inside").
  Prefix(escapePod, "ClaimIfNeeded", nameof(ClaimPrefix));
  harmony.Patch(Method(escapePod, "CompGetGizmosExtra"), postfix: Own(nameof(EvacuationButtons)));
 }

 // The button reads the selection inside its confirmation, so RimCoop on its own would refuse it. It is pressed
 // here instead, and what it ends in (the switch and the claimed pods) is sent below.
 static IEnumerable<Gizmo> EvacuationButtons(IEnumerable<Gizmo> __result) {
  foreach (var gizmo in __result) {
   if (gizmo is Command command && evacuationButton!.IsInstanceOfType(gizmo)) GizmoInput.ForceLocal(command);
   yield return gizmo;
  }
 }

 static bool EvacuationPrefix(MapComponent __instance, bool __0) {
  if (!Capturing) return true;
  SetEvacuation(__instance.map.uniqueID, __0);
  return false;
 }

 static void SetEvacuation(int mapId, bool active) {
  var map = Find.Maps.FirstOrDefault(m => m.uniqueID == mapId);
  if (map?.components.FirstOrDefault(evacuationState!.IsInstanceOfType) is MapComponent state) Method(evacuationState!, "set_EvacuationActive").Invoke(state, new object[] { active });
 }

 static bool ClaimPrefix(ThingComp __instance) {
  if (!Capturing) return true;
  if (__instance.parent.Faction != Faction.OfPlayer) ClaimEscapePod(__instance.parent);
  return false;
 }

 static void ClaimEscapePod(Thing pod) {
  if (pod is ThingWithComps thing && thing.AllComps.FirstOrDefault(escapePod!.IsInstanceOfType) is ThingComp comp) Call(comp, "ClaimIfNeeded");
 }

 // War pods: the game's cursors are already shared. A launch asked "not fully loaded, send anyway?" first is
 // answered after the button was pressed, and everything from there on ran on this computer alone.
 static void Warpods() {
  warpod = Named("VanillaGravshipExpanded2.CompLaunchable_Warpod"); if (warpod == null) return;
  Sync(nameof(SendWarpodsToMap));
  Sync(nameof(SendWarpodsToCell));
  Prefix(warpod, "LaunchHellpodTo", nameof(HellpodPrefix));
  Prefix(warpod, "LaunchWarpodTo", nameof(WarpodPrefix));
 }

 static string PodIds(IEnumerable pods) => string.Join(",", pods.Cast<ThingComp>().Select(p => p.parent.thingIDNumber));

 static bool HellpodPrefix(MapParent __0, Def __1, IEnumerable __2) {
  if (!Capturing) return true;
  SendWarpodsToMap(__0.ID, __1.defName, PodIds(__2));
  CameraJumper.TryHideWorld();
  return false;
 }

 static bool WarpodPrefix(MapParent __0, IntVec3 __2, IEnumerable __3) {
  if (!Capturing) return true;
  SendWarpodsToCell(__0.ID, __2.x, __2.z, PodIds(__3));
  return false;
 }

 // The mod's own list type, holding the named pods that can still be launched.
 static IList ReadyWarpods(string ids) {
  var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(warpod!))!;
  var wanted = new HashSet<string>(ids.Split(','));
  foreach (var map in Find.Maps)
   foreach (var thing in map.listerThings.AllThings.OfType<ThingWithComps>().Where(t => wanted.Contains(t.thingIDNumber.ToString())).ToList())
    if (thing.AllComps.FirstOrDefault(warpod!.IsInstanceOfType) is ThingComp comp && (AcceptanceReport)Method(warpod!, "CanLaunch").Invoke(comp, new object?[] { null })!) list.Add(comp);
  return list;
 }

 static MapParent? Destination(int id) => Find.WorldObjects.AllWorldObjects.OfType<MapParent>().FirstOrDefault(o => o.ID == id);

 static void SendWarpodsToMap(int destination, string arrivalMode, string pods) {
  var parent = Destination(destination);
  var mode = DefDatabase<PawnsArrivalModeDef>.GetNamedSilentFail(arrivalMode);
  var ready = ReadyWarpods(pods);
  if (parent != null && mode != null && ready.Count > 0) Method(warpod!, "LaunchHellpodTo").Invoke(ready[0], new object[] { parent, mode, ready });
 }

 static void SendWarpodsToCell(int destination, int x, int z, string pods) {
  var parent = Destination(destination);
  var ready = ReadyWarpods(pods);
  if (parent?.Map != null && ready.Count > 0) Method(warpod!, "LaunchWarpodTo").Invoke(ready[0], new object[] { parent, parent.Tile, new IntVec3(x, 0, z), ready });
 }
}
}
