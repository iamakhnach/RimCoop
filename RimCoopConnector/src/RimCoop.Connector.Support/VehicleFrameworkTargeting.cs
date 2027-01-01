using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RimCoop {
/// <summary>
/// Vehicle Framework has cursors of its own, which the general synchronization does not know.
///  - A cursor opened by the simulation (a button replayed on every computer, an arrival): every computer keeps what it
///    would do with the answer, only the player who pressed the button gets the cursor (everyone, when no player did),
///    and the picked target goes back to everyone as a command. Turret aim, hauling to a vehicle, landing, strafing.
///  - Choosing a destination on the world map stays on the chooser's computer; the launch or the new course that comes
///    out of it is sent as a command.
///  - Turning a vehicle on the spot and ordering it to drive with a facing go through one method, sent as a command.
///  - A turret no longer turns after the mouse while it is aimed: its angle is part of the game.
///  - A landing that must be chosen (a vehicle arrived from the air) is kept in the save until it is: a resync or a rejoin
///    opens the cursor again, otherwise the vehicle would never land. Other cursors close on a load, as the game's own do.
/// </summary>
internal static class VehicleTargeting {
 static Type? T(string name) => AccessTools.TypeByName("Vehicles." + name);
 static MethodInfo? Own(Type? type, string name, int parameters) => type == null ? null : AccessTools.GetDeclaredMethods(type).FirstOrDefault(m => m.Name == name && m.GetParameters().Length == parameters);

 internal static MethodInfo? Turret => Own(T("TurretTargeter"), "BeginTargeting", 5);
 internal static MethodInfo? Haul => Own(T("HaulTargeter"), "BeginTargeting", 5);
 internal static MethodInfo? Landing => Own(T("LandingTargeter"), "BeginTargeting", 9);
 internal static MethodInfo? Strafe => Own(T("StrafeTargeter"), "BeginTargeting", 7);
 internal static MethodInfo? Align => T("VehicleTurret") is Type t ? AccessTools.GetDeclaredMethods(t).FirstOrDefault(m => m.Name == "AlignToAngleRestricted") : null;
 internal static MethodInfo? Goto => Own(T("FloatMenuOptionProvider_OrderVehicle"), "PawnGotoAction", 4);
 internal static MethodInfo? LandInMap => Own(T("LaunchProtocol"), "StartTargetingLocalMap", 5);
 internal static MethodInfo? Takeoff => Own(T("CompVehicleLauncher"), "Launch", 2);
 internal static MethodInfo? CaravanLaunch => Own(T("World.VehicleCaravan"), "Launch", 2);
 internal static MethodInfo? Course => Own(T("World.AerialVehicleInFlight"), "OrderFlyToTiles", 2);

 internal static IEnumerable<MethodBase> Choosers() => new MethodBase?[] {
  Own(T("CompVehicleLauncher"), "StartChoosingDestination", 0), Own(T("World.VehicleCaravan"), "LaunchAerialVehicle", 0), Own(T("World.AerialVehicleInFlight"), "StartTargeting", 0),
 }.Where(m => m != null)!;

 internal static MethodInfo? ForcedLanding => Own(T("AerialVehicleArrivalModeWorker_TargetedDrop"), "VehicleArrived", 3);

 internal static bool Registered;

 internal static void Register() {
  Registered = true;
  foreach (var name in new[] { nameof(TurretPicked), nameof(HaulPicked), nameof(LandingPicked), nameof(StrafePicked), nameof(GotoOrdered), nameof(LandInMapOrdered), nameof(LaunchOrdered) })
   MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(VehicleTargeting), name));
  if (Turret == null || Haul == null || Landing == null || Strafe == null || Goto == null || LandInMap == null || Takeoff == null || Course == null || CaravanLaunch == null || Choosers().Count() != 3 || ForcedLanding == null)
   Log.Warning("[RimCoop] Vehicle Framework has changed: some of its orders are not synchronized.");
 }

 /// <summary>This code runs on every computer at once (the simulation or a loading screen).</summary>
 static bool Everyone => Session.LockstepControllingClock && (Session.InSimulation || LongEventHandler.AnyEventNowOrWaiting);
 /// <summary>Whose cursor it is: the player of the command being run, everyone when the game itself asks.</summary>
 static bool Mine => Session.CurrentCommandScope == null || Session.IsLocalScope(Session.CurrentCommandScope);
 internal static bool OthersChoosing => Session.LockstepControllingClock && Session.InSimulation && !Mine;

 static object? Get(object source, string name) => AccessTools.Field(source.GetType(), name)?.GetValue(source) ?? AccessTools.Property(source.GetType(), name)?.GetValue(source);

 // What each computer does with the answer of a cursor the simulation opened. Not saved: after a resync the button is pressed again.
 static readonly Dictionary<string, Delegate> waiting = new Dictionary<string, Delegate>(StringComparer.Ordinal);
 static string Key(string kind, int id, string part = "") => kind + ":" + id.ToString(CultureInfo.InvariantCulture) + ":" + part;
 static Delegate? Take(string key) {
  if (!waiting.TryGetValue(key, out var action)) return null;
  waiting.Remove(key);
  return action;
 }

 static Thing? ThingOf(int id) => id < 0 ? null : EditAddress.FindThing(id)
  ?? Find.WorldObjects.AllWorldObjects.Select(w => AccessTools.Field(w.GetType(), "vehicle")?.GetValue(w) as Thing).FirstOrDefault(t => t?.thingIDNumber == id);
 static LocalTargetInfo Target(int thing, IntVec3 cell) => ThingOf(thing) is Thing t ? new LocalTargetInfo(t) : new LocalTargetInfo(cell);
 static int IdOf(LocalTargetInfo t) => t.HasThing ? t.Thing.thingIDNumber : -1;

 // ---- turret ----

 internal static bool BeginTurret(ref Action<LocalTargetInfo> action, object turret) {
  if (!Everyone) return true;
  var vehicle = (Thing)Get(turret, "vehicle")!;
  var key = (string)Get(turret, "key")!;
  waiting[Key("turret", vehicle.thingIDNumber, key)] = action;
  action = target => TurretPicked(vehicle.thingIDNumber, key, IdOf(target), target.Cell);
  if (Mine) return true;
  // What opening the cursor changes on the turret, without the cursor.
  AccessTools.Method(turret.GetType(), "SetTarget").Invoke(turret, new object[] { LocalTargetInfo.Invalid });
  AccessTools.Method(turret.GetType(), "StartTicking").Invoke(turret, null);
  return false;
 }

 static void TurretPicked(int vehicle, string turret, int thing, IntVec3 cell) => (Take(Key("turret", vehicle, turret)) as Action<LocalTargetInfo>)?.Invoke(Target(thing, cell));

 // ---- hauling ----

 internal static bool BeginHaul(ref Action<LocalTargetInfo> action, Thing vehicle) {
  if (!Everyone) return true;
  int id = vehicle.thingIDNumber;
  waiting[Key("haul", id)] = action;
  action = target => HaulPicked(id, IdOf(target), target.Cell);
  return Mine;
 }

 static void HaulPicked(int vehicle, int thing, IntVec3 cell) => (Take(Key("haul", vehicle)) as Action<LocalTargetInfo>)?.Invoke(Target(thing, cell));

 // ---- landing and strafing ----

 internal static bool BeginLanding(Thing vehicle, ref Action<LocalTargetInfo, Rot4> action) {
  if (!Everyone) return true;
  int id = vehicle.thingIDNumber;
  waiting[Key("land", id)] = action;
  action = (target, rot) => LandingPicked(id, target.Cell, rot.AsInt);
  return Mine;
 }

 static void LandingPicked(int vehicle, IntVec3 cell, int rot) {
  var action = Take(Key("land", vehicle)) as Action<LocalTargetInfo, Rot4>;
  if (action == null) return;
  VehiclePendingLandings.Current?.Done(vehicle);
  CloseCursor("LandingTargeter", vehicle);
  action(cell, new Rot4(rot));
 }

 internal static bool BeginStrafe(Thing vehicle, ref Action<IntVec3, IntVec3> action) {
  if (!Everyone) return true;
  int id = vehicle.thingIDNumber;
  waiting[Key("strafe", id)] = action;
  action = (start, end) => StrafePicked(id, start, end);
  return Mine;
 }

 static void StrafePicked(int vehicle, IntVec3 start, IntVec3 end) {
  var action = Take(Key("strafe", vehicle)) as Action<IntVec3, IntVec3>;
  if (action == null) return;
  CloseCursor("StrafeTargeter", vehicle);
  action(start, end);
 }

 /// <summary>The order that opened a landing cursor was withdrawn: nobody waits for its answer any more.</summary>
 internal static void CancelLanding(int vehicle) {
  Take(Key("land", vehicle));
  VehiclePendingLandings.Current?.Done(vehicle);
  CloseCursor("LandingTargeter", vehicle);
 }

 /// <summary>Another player answered first: this player's cursor for the same vehicle goes away.</summary>
 static void CloseCursor(string targeter, int vehicle) {
  var type = T(targeter);
  var instance = type == null ? null : AccessTools.Property(type, "Instance")?.GetValue(null);
  if (instance == null || !(Get(instance, "vehicle") is Thing open) || open.thingIDNumber != vehicle || !(bool)AccessTools.Property(type, "IsTargeting").GetValue(instance)!) return;
  AccessTools.Method(type, "StopTargeting", Type.EmptyTypes).Invoke(instance, null);
 }

 // ---- after a load ----

 /// <summary>Cursors of the game that was there before the load point into it: they go away, then the forced ones are opened anew.</summary>
 internal static void Loaded(List<Pawn> vehicles, List<Map> maps) {
  waiting.Clear();
  if (!Session.LockstepControllingClock || ForcedLanding == null) return;
  foreach (var name in new[] { "LandingTargeter", "StrafeTargeter" }) {
   var type = T(name);
   var instance = type == null ? null : AccessTools.Property(type, "Instance")?.GetValue(null);
   if (instance == null) continue;
   if (AccessTools.Field(type, "targeterQueue")?.GetValue(instance) is object queue) AccessTools.Method(queue.GetType(), "Clear")?.Invoke(queue, null);
   AccessTools.Field(type, "actionWhenFinished")?.SetValue(instance, null);
   AccessTools.Method(type, "StopTargeting", Type.EmptyTypes)?.Invoke(instance, null);
  }
  var worker = Activator.CreateInstance(ForcedLanding.DeclaringType!)!;
  for (int i = 0; i < vehicles.Count; i++) {
   var vehicle = vehicles[i];
   var launcher = AccessTools.Property(vehicle.GetType(), "CompVehicleLauncher")?.GetValue(vehicle) ?? AccessTools.Field(vehicle.GetType(), "CompVehicleLauncher")?.GetValue(vehicle);
   var protocol = launcher == null ? null : AccessTools.Field(launcher.GetType(), "launchProtocol")?.GetValue(launcher);
   if (protocol != null) ForcedLanding.Invoke(worker, new[] { vehicle, protocol, maps[i] });
  }
 }

 // ---- driving ----

 internal static bool CaptureGoto(object[] args) {
  if (!MpApi.MpBridge.Capturing) return true;
  var rot = args[3];
  GotoOrdered((IntVec3)args[0], (Thing)args[1], (IntVec3)args[2], (int)AccessTools.Property(rot.GetType(), "AsInt").GetValue(rot)!);
  return false;
 }

 static void GotoOrdered(IntVec3 click, Thing vehicle, IntVec3 to, int rot) {
  if (vehicle == null || !vehicle.Spawned || Goto == null) return;
  var facing = Activator.CreateInstance(Goto.GetParameters()[3].ParameterType, rot);
  Goto.Invoke(null, new[] { click, vehicle, to, facing });
 }

 // ---- flights ----

 static string Tiles(IEnumerable<GlobalTargetInfo> targets) => string.Join(";", targets.Select(WorldTargets.Encode));
 static List<GlobalTargetInfo>? Targets(string text) {
  var list = new List<GlobalTargetInfo>();
  foreach (var part in text.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)) {
   if (!WorldTargets.TryDecode(part, out var target)) return null;
   list.Add(target);
  }
  return list;
 }

 static IEnumerable<GlobalTargetInfo> TargetsOf(object targetData) => ((IEnumerable)Get(targetData, "targets")!).Cast<GlobalTargetInfo>();
 static object TargetData(Type type, List<GlobalTargetInfo> targets) {
  var data = Activator.CreateInstance(type)!;
  var list = (IList?)Get(data, "targets");
  if (list == null) AccessTools.Field(type, "targets").SetValue(data, list = new List<GlobalTargetInfo>());
  foreach (var target in targets) list.Add(target);
  return data;
 }

 internal static bool CaptureLandInMap(object[] args) {
  if (!MpApi.MpBridge.Capturing) return true;
  var cell = (LocalTargetInfo)args[3];
  LandInMapOrdered(((Thing)args[0]).thingIDNumber, Tiles(TargetsOf(args[1])), ((MapParent)args[2]).ID, cell.Cell, ((Rot4)args[4]).AsInt);
  return false;
 }

 static void LandInMapOrdered(int vehicle, string tiles, int mapParent, IntVec3 cell, int rot) {
  if (!(ThingOf(vehicle) is Thing thing) || !(Find.WorldObjects.AllWorldObjects.FirstOrDefault(w => w.ID == mapParent) is MapParent map) || !(Targets(tiles) is List<GlobalTargetInfo> targets) || LandInMap == null) return;
  LandInMap.Invoke(null, new object[] { thing, TargetData(LandInMap.GetParameters()[1].ParameterType, targets), map, new LocalTargetInfo(cell), new Rot4(rot) });
 }

 /// <summary>A launch from a map or a caravan, or a new course in flight: who, where and what to do on arrival.</summary>
 internal static bool CaptureLaunch(string kind, object source, IEnumerable<GlobalTargetInfo> targets, object? arrival) {
  if (!MpApi.MpBridge.Capturing) return true;
  var xml = arrival is IExposable saved ? ScribeSync.Save(saved) : "";
  if (xml == null) { Session.Notify("This flight order could not be sent"); return false; }
  int id = source is WorldObject world ? world.ID : ((ThingComp)source).parent.thingIDNumber;
  LaunchOrdered(kind, id, Tiles(targets), arrival?.GetType().FullName ?? "", xml);
  return false;
 }

 internal static bool CaptureTakeoff(object source, object targetData, object arrival, string kind) =>
  !MpApi.MpBridge.Capturing || CaptureLaunch(kind, source, TargetsOf(targetData), arrival);

 static void LaunchOrdered(string kind, int id, string tiles, string arrivalType, string xml) {
  if (!(Targets(tiles) is List<GlobalTargetInfo> targets)) return;
  object? arrival = null;
  if (arrivalType.Length > 0) {
   var type = AccessTools.TypeByName(arrivalType);
   if (type == null) return;
   arrival = AccessTools.Method(typeof(ScribeSync), nameof(ScribeSync.Load)).MakeGenericMethod(type).Invoke(null, new object[] { xml });
   if (arrival == null) return;
  }
  object? source = kind == "takeoff"
   ? (ThingOf(id) as ThingWithComps)?.AllComps.FirstOrDefault(c => c.GetType().Name == "CompVehicleLauncher")
   : (object?)Find.WorldObjects.AllWorldObjects.FirstOrDefault(w => w.ID == id);
  if (source == null) return;
  // A vehicle in flight is not among the things the saved order can refer to: it is put back.
  var vehicle = source is ThingComp comp ? comp.parent : AccessTools.Field(source.GetType(), "vehicle")?.GetValue(source);
  if (arrival != null && vehicle != null && AccessTools.Field(arrival.GetType(), "vehicle") is FieldInfo field && field.GetValue(arrival) == null) field.SetValue(arrival, vehicle);
  if (kind == "course") {
   var path = (IList)Activator.CreateInstance(Course!.GetParameters()[0].ParameterType)!;
   var node = Course.GetParameters()[0].ParameterType.GetGenericArguments()[0];
   foreach (var target in targets) path.Add(Activator.CreateInstance(node, target));
   Course.Invoke(source, new[] { path, arrival });
  } else {
   var method = kind == "takeoff" ? Takeoff! : CaravanLaunch!;
   method.Invoke(source, new[] { TargetData(method.GetParameters()[0].ParameterType, targets), arrival });
  }
 }
}

[ForMod(ModFixes.VehicleFramework)]
[HarmonyPatch]
static class VehicleTurretCursorPatch {
 static bool Prepare() => VehicleTargeting.Turret != null;
 static MethodBase TargetMethod() => VehicleTargeting.Turret!;
 static bool Prefix(ref Action<LocalTargetInfo> __1, object __2) => VehicleTargeting.BeginTurret(ref __1, __2);
}

[ForMod(ModFixes.VehicleFramework)]
[HarmonyPatch]
static class VehicleHaulCursorPatch {
 static bool Prepare() => VehicleTargeting.Haul != null;
 static MethodBase TargetMethod() => VehicleTargeting.Haul!;
 static bool Prefix(ref Action<LocalTargetInfo> __1, Thing __2) => VehicleTargeting.BeginHaul(ref __1, __2);
}

[ForMod(ModFixes.VehicleFramework)]
[HarmonyPatch]
static class VehicleLandingCursorPatch {
 static bool Prepare() => VehicleTargeting.Landing != null;
 static MethodBase TargetMethod() => VehicleTargeting.Landing!;
 static bool Prefix(Thing __0, ref Action<LocalTargetInfo, Rot4> __2) => VehicleTargeting.BeginLanding(__0, ref __2);
}

[ForMod(ModFixes.VehicleFramework)]
[HarmonyPatch]
static class VehicleStrafeCursorPatch {
 static bool Prepare() => VehicleTargeting.Strafe != null;
 static MethodBase TargetMethod() => VehicleTargeting.Strafe!;
 static bool Prefix(Thing __0, ref Action<IntVec3, IntVec3> __2) => VehicleTargeting.BeginStrafe(__0, ref __2);
}

[ForMod(ModFixes.VehicleFramework)]
[HarmonyPatch]
static class VehicleDestinationCursorPatch {
 static bool Prepare() => VehicleTargeting.Choosers().Any();
 static IEnumerable<MethodBase> TargetMethods() => VehicleTargeting.Choosers();
 static bool Prefix() => !VehicleTargeting.OthersChoosing;
}

[ForMod(ModFixes.VehicleFramework)]
[HarmonyPatch]
static class VehicleTurretAimPatch {
 static bool Prepare() => VehicleTargeting.Align != null;
 static MethodBase TargetMethod() => VehicleTargeting.Align!;
 // Only the targeter and drawing turn a turret outside the simulation.
 static bool Prefix() => !Session.LockstepControllingClock || Session.InSimulation || LongEventHandler.AnyEventNowOrWaiting;
}

[ForMod(ModFixes.VehicleFramework)]
[HarmonyPatch]
static class VehicleGotoPatch {
 static bool Prepare() => VehicleTargeting.Goto != null;
 static MethodBase TargetMethod() => VehicleTargeting.Goto!;
 static bool Prefix(object[] __args) => VehicleTargeting.CaptureGoto(__args);
}

[ForMod(ModFixes.VehicleFramework)]
[HarmonyPatch]
static class VehicleLandInMapPatch {
 static bool Prepare() => VehicleTargeting.LandInMap != null;
 static MethodBase TargetMethod() => VehicleTargeting.LandInMap!;
 static bool Prefix(object[] __args) => VehicleTargeting.CaptureLandInMap(__args);
}

[ForMod(ModFixes.VehicleFramework)]
[HarmonyPatch]
static class VehicleTakeoffPatch {
 static bool Prepare() => VehicleTargeting.Takeoff != null;
 static MethodBase TargetMethod() => VehicleTargeting.Takeoff!;
 static bool Prefix(object __instance, object __0, object __1) => VehicleTargeting.CaptureTakeoff(__instance, __0, __1, "takeoff");
}

[ForMod(ModFixes.VehicleFramework)]
[HarmonyPatch]
static class VehicleCaravanLaunchPatch {
 static bool Prepare() => VehicleTargeting.CaravanLaunch != null;
 static MethodBase TargetMethod() => VehicleTargeting.CaravanLaunch!;
 static bool Prefix(object __instance, object __0, object __1) => VehicleTargeting.CaptureTakeoff(__instance, __0, __1, "caravan");
}

[ForMod(ModFixes.VehicleFramework)]
[HarmonyPatch]
static class VehicleCoursePatch {
 static bool Prepare() => VehicleTargeting.Course != null;
 static MethodBase TargetMethod() => VehicleTargeting.Course!;
 static bool Prefix(object __instance, object __0, object __1) {
  if (!MpApi.MpBridge.Capturing) return true;
  var targets = ((IEnumerable)__0).Cast<object>().Select(node => {
   var tile = (PlanetTile)(AccessTools.Property(node.GetType(), "Tile")?.GetValue(node) ?? AccessTools.Field(node.GetType(), "tile").GetValue(node))!;
   return new GlobalTargetInfo(tile);
  }).ToList();
  return VehicleTargeting.CaptureLaunch("course", __instance, targets, __1);
 }
}

/// <summary>Vehicles that wait for their landing place, saved with the game.</summary>
public sealed class VehiclePendingLandings : GameComponent {
 List<Pawn> vehicles = new List<Pawn>();
 List<Map> maps = new List<Map>();

 public VehiclePendingLandings(Game game) { }

 internal static new VehiclePendingLandings? Current => Verse.Current.Game?.GetComponent<VehiclePendingLandings>();

 internal void Add(Pawn vehicle, Map map) {
  Done(vehicle.thingIDNumber);
  vehicles.Add(vehicle);
  maps.Add(map);
 }

 internal void Done(int vehicle) {
  for (int i = vehicles.Count - 1; i >= 0; i--)
   if (vehicles[i] == null || vehicles[i].thingIDNumber == vehicle) { vehicles.RemoveAt(i); maps.RemoveAt(i); }
 }

 public override void ExposeData() {
  // Written only while something waits, so a game saved otherwise carries nothing of this.
  if (Scribe.mode == LoadSaveMode.Saving && vehicles.Count == 0) return;
  Scribe_Collections.Look(ref vehicles, "rimcoopLandingVehicles", LookMode.Reference);
  Scribe_Collections.Look(ref maps, "rimcoopLandingMaps", LookMode.Reference);
  if (Scribe.mode == LoadSaveMode.PostLoadInit) {
   vehicles ??= new List<Pawn>();
   maps ??= new List<Map>();
  }
 }

 public override void LoadedGame() {
  for (int i = vehicles.Count - 1; i >= 0; i--)
   if (i >= maps.Count || vehicles[i] == null || vehicles[i].Destroyed || vehicles[i].Spawned || maps[i] == null || !Find.Maps.Contains(maps[i])) {
    vehicles.RemoveAt(i);
    if (i < maps.Count) maps.RemoveAt(i);
   }
  if (VehicleTargeting.Registered) VehicleTargeting.Loaded(vehicles.ToList(), maps.ToList());
 }
}

[ForMod(ModFixes.VehicleFramework)]
[HarmonyPatch]
static class VehicleForcedLandingPatch {
 static bool Prepare() => VehicleTargeting.ForcedLanding != null;
 static MethodBase TargetMethod() => VehicleTargeting.ForcedLanding!;
 static void Prefix(Pawn __0, Map __2) {
  if (Session.LockstepControllingClock && __0 != null && __2 != null) VehiclePendingLandings.Current?.Add(__0, __2);
 }
}
}
