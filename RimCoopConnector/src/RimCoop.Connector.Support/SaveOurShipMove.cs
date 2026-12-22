using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// Save Our Ship 2, moving and dismantling ships. The buttons aim with a cursor of this player alone and only then act,
/// so they are pressed locally and what they end in is sent: the sketch of the ship to be placed, undocking, removal of
/// a wreck or rocks, the first launch. The sketch is made by every computer; the camera, the selection and the placing
/// tool that the mod opens with it are given only to the player who asked.
/// </summary>
internal static class SaveOurShipMove {
 static Type? T(string name) => AccessTools.TypeByName("SaveOurShip2." + name);

 internal static MethodInfo? Sketch => T("SpaceShipCache") is Type t ? AccessTools.DeclaredMethod(t, "CreateShipSketch") : null;
 internal static MethodInfo? WreckSketch => T("Command_TargetWreck") is Type t ? AccessTools.DeclaredMethod(t, "MoveShipSketch") : null;
 internal static MethodInfo? PendingTick => T("MinifiedThingShipMove") is Type t ? AccessTools.DeclaredMethod(t, "Tick") : null;

 internal static void Register() {
  foreach (var name in new[] { "Command_TargetWreck", "Command_TargetShipRemove" })
   if (T(name) is Type command) GizmoInput.LocalOnly.Add(command);
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(SaveOurShipMove), nameof(SendSketch)));
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(SaveOurShipMove), nameof(SendWreckSketch)));
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(SaveOurShipMove), nameof(Cancel)));
  Sync(T("ShipMapComp"), "UndockAllFrom");
  Sync(T("ShipInteriorMod2"), "RemoveShipOrArea");
  // Its action reaches the placing tool only when there is already a ship in space; without one it starts the countdown.
  var launch = Launch();
  if (launch != null) GizmoInput.ForceReplay(launch);
  if (Sketch == null || WreckSketch == null || PendingTick == null || launch == null) Log.Warning("[RimCoop] Save Our Ship 2 has changed: moving ships is not synchronized.");
 }

 static void Sync(Type? type, string name) {
  if (type != null && AccessTools.DeclaredMethod(type, name) is MethodInfo found) MpApi.MpBridge.SyncMethod(found);
  else Log.Warning("[RimCoop] Save Our Ship 2 has changed: " + name + " is not synchronized.");
 }

 /// <summary>The action of the bridge's first launch button: it starts a countdown and sends a quest signal.</summary>
 static MethodInfo? Launch() {
  if (!(T("Building_ShipBridge") is Type bridge)) return null;
  foreach (var type in bridge.GetNestedTypes(AccessTools.all).Concat(new[] { bridge }))
   foreach (var method in AccessTools.GetDeclaredMethods(type).Where(m => m.Name.StartsWith("<GetGizmos>")))
    if (IlCalls.Of(method).Any(c => c.DeclaringType == typeof(ShipCountdown) && c.Name == nameof(ShipCountdown.InitiateCountdown))) return method;
  return null;
 }

 // ---- the sketch ----

 static object? Component(Map map) => map.components.FirstOrDefault(c => c.GetType().Name == "ShipMapComp");
 static IDictionary? Ships(Map map) => Component(map) is object comp ? AccessTools.Property(comp.GetType(), "ShipsOnMap")?.GetValue(comp) as IDictionary : null;

 internal static bool CaptureSketch(object ship, Map target, byte rot, bool atmospheric, float fuel) {
  if (!MpApi.MpBridge.Capturing) return true;
  if (!(AccessTools.Property(ship.GetType(), "Map")?.GetValue(ship) is Map map) || Ships(map) is not IDictionary ships) return false;
  foreach (DictionaryEntry entry in ships)
   if (ReferenceEquals(entry.Value, ship)) { SendSketch(map, (int)entry.Key, target, rot, atmospheric, fuel); break; }
  return false;
 }

 static void SendSketch(Map map, int index, Map target, int rot, bool atmospheric, float fuel) {
  if (map == null || target == null || Ships(map) is not IDictionary ships || !ships.Contains(index)) return;
  Sketch!.Invoke(ships[index], new object[] { target, (byte)rot, atmospheric, fuel });
 }

 internal static bool CaptureWreckSketch(object command, Building b, Map target, byte rot, bool salvage, int maxMass, bool rock) {
  if (!MpApi.MpBridge.Capturing) return true;
  SendWreckSketch(b, (Map)AccessTools.Field(command.GetType(), "sourceMap").GetValue(command)!, target, rot, salvage, maxMass, rock);
  return false;
 }

 static void SendWreckSketch(Building b, Map source, Map target, int rot, bool salvage, int maxMass, bool rock) {
  if (b == null || !b.Spawned || target == null) return;
  var command = Activator.CreateInstance(T("Command_TargetWreck")!)!;
  AccessTools.Field(command.GetType(), "sourceMap").SetValue(command, source);
  WreckSketch!.Invoke(command, new object[] { b, target, (byte)rot, salvage, maxMass, rock });
 }

 // ---- what the mod does to the screen while making the sketch ----

 internal sealed class Screen {
  public Map Map = null!; public List<object> Selected = null!; public Designator? Tool; public HashSet<Thing> Before = null!;
 }

 static IEnumerable<Thing> Pending() => Find.Maps.SelectMany(m => m.listerThings.AllThings).Where(t => t.GetType().Name == "MinifiedThingShipMove");

 internal static Screen? Remember() => Session.LockstepControllingClock && !MpApi.MpBridge.Capturing
  ? new Screen { Map = Current.Game.CurrentMap, Selected = Find.Selector.SelectedObjectsListForReading.ToList(), Tool = Find.DesignatorManager.SelectedDesignator, Before = Pending().ToHashSet() }
  : null;

 internal static void Restore(Screen screen) {
  var made = Pending().FirstOrDefault(t => !screen.Before.Contains(t));
  if (Find.DesignatorManager.SelectedDesignator != screen.Tool) {
   Find.DesignatorManager.Deselect();
   if (screen.Tool != null) Find.DesignatorManager.Select(screen.Tool);
  }
  if (Current.Game.CurrentMap != screen.Map && screen.Map != null) Current.Game.CurrentMap = screen.Map;
  var selected = Find.Selector.SelectedObjectsListForReading;
  selected.Clear();
  selected.AddRange(screen.Selected.Where(o => !(o is Thing t) || !t.Destroyed));
  if (made != null && MpApi.MpBridge.InOwnCommandNow) opening = made;
 }

 // ---- the placing tool of the player who asked ----

 static Thing? opening, holding;

 internal static void Frame() {
  if (!Session.LockstepControllingClock) { opening = holding = null; return; }
  if (opening != null) {
   var thing = opening; opening = null;
   if (!thing.Spawned) return;
   CameraJumper.TryJump(thing.Map.Center, thing.Map);
   Find.Selector.ClearSelection();
   Find.Selector.Select(thing);
   InstallationDesignatorDatabase.DesignatorFor(thing.GetInnerIfMinified().def).ProcessInput(null);
   holding = thing;
   return;
  }
  if (holding == null || holding.Spawned && Find.DesignatorManager.SelectedDesignator is Designator_Install && Find.Selector.SingleSelectedThing == holding) return;
  // Put down or given up. After a placement this arrives behind it and finds the blueprint.
  if (holding.Spawned) Cancel(holding);
  holding = null;
 }

 static void Cancel(Thing thing) {
  if (thing != null && !thing.Destroyed && InstallBlueprintUtility.ExistingBlueprintFor(thing) == null) thing.Destroy();
 }

 /// <summary>The mod moves the ship, or gives the move up, by what is selected on this computer. In a shared game it
 /// waits for the blueprint, and only the blueprint counts.</summary>
 internal static bool Tick(Thing pending) {
  if (!Session.LockstepControllingClock) return true;
  if (InstallBlueprintUtility.ExistingBlueprintFor(pending) != null) {
   Find.Selector.SelectedObjectsListForReading.Remove(pending);
   return true;
  }
  // The ship it stood for is not saved: after loading there is nothing left to move.
  if (AccessTools.Field(pending.GetType(), "shipRoot").GetValue(pending) == null) pending.Destroy();
  return false;
 }
}

[ForMod(SaveOurShipSupport.PackageId)]
[HarmonyPatch]
static class SaveOurShipSketchPatch {
 static bool Prepare() => SaveOurShipMove.Sketch != null;
 static MethodBase TargetMethod() => SaveOurShipMove.Sketch!;
 static bool Prefix(object __instance, Map __0, byte __1, bool __2, float __3, out SaveOurShipMove.Screen? __state) {
  __state = null;
  if (!SaveOurShipMove.CaptureSketch(__instance, __0, __1, __2, __3)) return false;
  __state = SaveOurShipMove.Remember();
  return true;
 }
 static void Finalizer(SaveOurShipMove.Screen? __state) { if (__state != null) SaveOurShipMove.Restore(__state); }
}

[ForMod(SaveOurShipSupport.PackageId)]
[HarmonyPatch]
static class SaveOurShipWreckSketchPatch {
 static bool Prepare() => SaveOurShipMove.WreckSketch != null;
 static MethodBase TargetMethod() => SaveOurShipMove.WreckSketch!;
 static bool Prefix(object __instance, Building __0, Map __1, byte __2, bool __3, int __4, bool __5, out SaveOurShipMove.Screen? __state) {
  __state = null;
  if (!SaveOurShipMove.CaptureWreckSketch(__instance, __0, __1, __2, __3, __4, __5)) return false;
  __state = SaveOurShipMove.Remember();
  return true;
 }
 static void Finalizer(SaveOurShipMove.Screen? __state) { if (__state != null) SaveOurShipMove.Restore(__state); }
}

[ForMod(SaveOurShipSupport.PackageId)]
[HarmonyPatch]
static class SaveOurShipPendingTickPatch {
 static bool Prepare() => SaveOurShipMove.PendingTick != null;
 static MethodBase TargetMethod() => SaveOurShipMove.PendingTick!;
 static bool Prefix(Thing __instance) => SaveOurShipMove.Tick(__instance);
}

[ForMod(SaveOurShipSupport.PackageId)]
[HarmonyPatch(typeof(Root_Play), nameof(Root_Play.Update))]
static class SaveOurShipPlacingToolPatch {
 static void Postfix() => SaveOurShipMove.Frame();
}
}
