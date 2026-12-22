using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// Windows of Vehicle Framework whose buttons changed the game on one computer only: cargo loading and dropping,
/// upgrades, painting, moving passengers between seats, abandoning items of a flying vehicle, stashing vehicles, and
/// forming a caravan with vehicles (the mod has its own send path, which the game's caravan window never reaches).
/// The window stays with the player who opened it; what it ends in is sent to everyone.
/// </summary>
internal static class VehicleWindows {
 static Type? T(string name) => AccessTools.TypeByName("Vehicles." + name) ?? AccessTools.TypeByName("Vehicles.World." + name);
 static MethodInfo? M(string type, string name) => T(type) is Type t ? AccessTools.DeclaredMethod(t, name) : null;
 static IEnumerable<MethodInfo> Lambdas(string type, string inside) => T(type) is not Type t ? Enumerable.Empty<MethodInfo>()
  : t.GetNestedTypes(AccessTools.all).Concat(new[] { t }).SelectMany(AccessTools.GetDeclaredMethods).Where(m => m.Name.Contains(inside));

 internal static MethodInfo? LoadButtons => M("Dialog_LoadCargo", "BottomButtons");
 internal static MethodInfo? Lister => M("VehicleReservationManager", "RegisterLister");
 internal static MethodInfo? Drop => M("ITab_Vehicle_Cargo", "InterfaceDrop");
 internal static MethodInfo? DropAll => M("ITab_Vehicle_Cargo", "InterfaceDropAll");
 static readonly string[] UpgradeCalls = { "ClearUpgrade", "ResetUnlock", "RemoveUnlock", "FinishUnlock", "StartUnlock" };
 internal static IEnumerable<MethodBase> Upgrades() => UpgradeCalls.Select(n => M("CompUpgradeTree", n)).Where(m => m != null)!;
 internal static MethodInfo? Paint => Lambdas("VehiclePawn", "<ChangeColor>").FirstOrDefault(m => m.GetParameters().Length == 6);
 internal static MethodInfo? DragEnd => M("VehicleTabHelper_Passenger", "HandleDragEvent");
 internal static IEnumerable<MethodBase> Abandons() => Lambdas("AerialVehicleAbandonOrBanishHelper", ">b__").Where(m => m.Name.Contains("<TryAbandon") && m.ReturnType == typeof(void));
 internal static MethodInfo? Stash => M("Dialog_StashVehicle", "TransferPawns");
 internal static MethodInfo? FormUp => Lambdas("CaravanFormation", "g__TryFormAndSendCaravan").FirstOrDefault();
 internal static MethodInfo? Reform => M("CaravanFormation", "ReformInstantly");
 internal static MethodInfo? LeaveBehind => Lambdas("CaravanFormation", "<TryShowConfirmLeaveVehiclesDialog>b__").FirstOrDefault(m => m.ReturnType == typeof(void));

 internal static void Register() {
  foreach (var name in new[] { nameof(SendCargo), nameof(SendDrop), nameof(SendUpgrade), nameof(SendSeat), nameof(SendAbandon), nameof(SendStash), nameof(SendCaravan) })
   MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(VehicleWindows), name));
  if (Paint != null) MpApi.MpBridge.SyncMethod(Paint); else Changed("painting");
  if (LoadButtons == null || Lister == null || Drop == null || DropAll == null || Upgrades().Count() != UpgradeCalls.Length || DragEnd == null
    || Abandons().Count() != 4 || Stash == null || FormUp == null || Reform == null || LeaveBehind == null) Changed("some windows");
 }

 static void Changed(string what) => Log.Warning("[RimCoop] Vehicle Framework has changed: " + what + " is not synchronized.");

 static object? Get(object source, string name) => AccessTools.Field(source.GetType(), name) is FieldInfo f ? f.GetValue(source) : AccessTools.Property(source.GetType(), name)?.GetValue(source);
 static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
 static int I(string s) => int.Parse(s, CultureInfo.InvariantCulture);
 static string[] Split(string s, char by) => s.Split(new[] { by }, StringSplitOptions.RemoveEmptyEntries);
 static string Ids(IEnumerable<Thing> things) => string.Join(",", things.Select(t => N(t.thingIDNumber)));
 static void Reject(string text) => Messages.Message(text, MessageTypeDefOf.RejectInput, false);

 /// <summary>Also finds what is in a vehicle that is flying: its passengers and what they carry.</summary>
 static Thing? Find(int id) {
  if (EditAddress.FindThing(id) is Thing found) return found;
  foreach (var world in Verse.Find.WorldObjects.AllWorldObjects) {
   if (AccessTools.Field(world.GetType(), "vehicle")?.GetValue(world) is not Pawn vehicle) continue;
   foreach (var thing in Carried(vehicle)) if (thing.thingIDNumber == id) return thing;
  }
  return null;
 }

 static IEnumerable<Thing> Carried(Pawn vehicle) {
  var aboard = Get(vehicle, "AllPawnsAboard") is IEnumerable pawns ? pawns.Cast<Pawn>() : Enumerable.Empty<Pawn>();
  foreach (var pawn in aboard.Concat(new[] { vehicle })) {
   yield return pawn;
   if (pawn.inventory != null) foreach (var item in pawn.inventory.innerContainer) yield return item;
  }
 }

 // ---- transferables as text: "count:id,id;count:id" ----

 static string Goods(IEnumerable<TransferableOneWay> list) => string.Join(";", list.Where(t => t.CountToTransfer > 0).Select(t => N(t.CountToTransfer) + ":" + Ids(t.things)));

 static List<TransferableOneWay> Goods(string data) {
  var goods = new List<TransferableOneWay>();
  foreach (var row in Split(data, ';')) {
   var p = row.Split(':');
   var item = new TransferableOneWay();
   item.things.AddRange(Split(p[1], ',').Select(i => Find(I(i))).Where(t => t != null)!);
   if (item.things.Count == 0) continue;
   item.AdjustTo(Math.Min(I(p[0]), item.GetMaximumToTransfer()));
   goods.Add(item);
  }
  return goods;
 }

 // ---- loading cargo ----

 internal static bool HoldLister;

 internal static void CaptureCargo(object window, out List<TransferableOneWay>? before) {
  before = null;
  if (!MpApi.MpBridge.Capturing) return;
  var vehicle = (Thing)Get(window, "vehicle")!;
  before = (List<TransferableOneWay>?)Get(vehicle, "cargoToLoad") ?? new List<TransferableOneWay>();
  HoldLister = true;
 }

 internal static void SendIfAccepted(object window, List<TransferableOneWay>? before) {
  if (before == null) return;
  var vehicle = (Thing)Get(window, "vehicle")!;
  var field = AccessTools.Field(vehicle.GetType(), "cargoToLoad");
  var now = (List<TransferableOneWay>?)field.GetValue(vehicle);
  if (now == null || ReferenceEquals(now, before)) return;
  field.SetValue(vehicle, before);
  SendCargo(vehicle, Goods(now));
 }

 static void SendCargo(Thing vehicle, string data) {
  if (vehicle?.Map == null) return;
  AccessTools.Field(vehicle.GetType(), "cargoToLoad").SetValue(vehicle, Goods(data));
  var manager = vehicle.Map.GetComponent(T("VehicleReservationManager"));
  Lister!.Invoke(manager, new object[] { vehicle, "LoadVehicle" });
 }

 // ---- dropping from the cargo tab ----

 internal static bool CaptureDrop(Thing? item) {
  if (!MpApi.MpBridge.Capturing || Verse.Find.Selector.SingleSelectedThing is not Thing vehicle) return true;
  SendDrop(vehicle, item?.thingIDNumber ?? -1);
  return false;
 }

 static void SendDrop(Thing vehicle, int item) {
  if (vehicle == null || !vehicle.Spawned) return;
  var method = item < 0 ? DropAll! : Drop!;
  var thing = item < 0 ? null : Find(item);
  if (item >= 0 && thing == null) return;
  var tab = InspectTabManager.GetSharedInstance(method.DeclaringType!);
  GizmoInput.WithSelection(EditAddress.Of(vehicle), () => method.Invoke(tab, thing == null ? null : new object[] { thing }));
 }

 // ---- upgrades ----

 internal static bool CaptureUpgrade(ThingComp comp, MethodBase method, object[] args) {
  if (!MpApi.MpBridge.Capturing) return true;
  SendUpgrade(comp.parent, method.Name, args.Length == 0 || args[0] == null ? "" : (string)Get(args[0], "key")!);
  return false;
 }

 static void SendUpgrade(Thing vehicle, string call, string node) {
  var method = UpgradeCalls.Contains(call) ? M("CompUpgradeTree", call) : null;
  var comp = (vehicle as ThingWithComps)?.AllComps.FirstOrDefault(c => T("CompUpgradeTree")!.IsInstanceOfType(c));
  if (method == null || comp == null) return;
  if (method.GetParameters().Length == 0) { method.Invoke(comp, null); return; }
  var def = Get(Get(comp, "Props")!, "def")!;
  var found = AccessTools.Method(def.GetType(), "GetNode", new[] { typeof(string) }).Invoke(def, new object[] { node });
  if (found == null) return;
  method.Invoke(comp, new[] { found });
 }

 // ---- passengers ----

 static FieldInfo Drag(string name) => AccessTools.Field(DragEnd!.DeclaringType!, name);

 internal static bool CaptureSeat() {
  if (!MpApi.MpBridge.Capturing) return true;
  var e = Event.current;
  if (Drag("draggedPawn").GetValue(null) is not Pawn pawn || e.type != EventType.MouseUp || e.button != 0) return true;
  var holder = Drag("transferToHolder").GetValue(null);
  if (holder == null) return true;
  var hovering = Drag("hoveringOverPawn").GetValue(null) as Pawn;
  if (holder is Pawn_InventoryTracker inventory) SendSeat(pawn.thingIDNumber, inventory.pawn.thingIDNumber, "", hovering?.thingIDNumber ?? -1);
  else SendSeat(pawn.thingIDNumber, ((Thing)Get(holder, "vehicle")!).thingIDNumber, (string)Get(Get(holder, "role")!, "key")!, hovering?.thingIDNumber ?? -1);
  Drag("draggedPawn").SetValue(null, null);
  return false;
 }

 static object? Handler(Thing? vehicle, string role) => vehicle == null ? null : AccessTools.Method(vehicle.GetType(), "GetHandler", new[] { typeof(string) })?.Invoke(vehicle, new object[] { role });

 /// <summary>The mod's own handling of a dropped pawn, given the same drag as on the sender's screen.</summary>
 static void SendSeat(int pawn, int holder, string role, int hovering) {
  if (Find(pawn) is not Pawn dragged || Find(holder) is not Thing target) return;
  object? to = role.Length == 0 ? (object?)(target as Pawn)?.inventory : Handler(target, role);
  if (to == null) return;
  var fields = new[] { Drag("draggedPawn"), Drag("transferToHolder"), Drag("hoveringOverPawn") };
  var before = fields.Select(f => f.GetValue(null)).ToArray();
  var current = Event.current;
  try {
   fields[0].SetValue(null, dragged);
   fields[1].SetValue(null, to);
   fields[2].SetValue(null, hovering < 0 ? null : Find(hovering) as Pawn);
   Event.current = new Event { type = EventType.MouseUp, button = 0 };
   DragEnd!.Invoke(null, null);
  }
  finally {
   Event.current = current;
   for (int i = 0; i < fields.Length; i++) fields[i].SetValue(null, before[i]);
  }
 }

 // ---- abandoning items of a flying vehicle ----

 /// <summary>The confirmation or slider window stays with its player; its answer is sent.</summary>
 internal static bool CaptureAbandon(object closure, object[] args) {
  if (!MpApi.MpBridge.Capturing) return true;
  var values = AccessTools.GetDeclaredFields(closure.GetType()).Select(f => f.GetValue(closure)).ToList();
  var aerial = values.OfType<WorldObject>().FirstOrDefault();
  var things = values.OfType<Thing>().Where(t => t is not Pawn).ToList();
  if (values.OfType<TransferableImmutable>().FirstOrDefault() is TransferableImmutable row) things = row.things.ToList();
  if (aerial == null || things.Count == 0) return true;
  SendAbandon(aerial.ID, Ids(things), args.Length > 0 && args[0] is int count ? count : -1);
  return false;
 }

 static void SendAbandon(int aerial, string ids, int count) {
  var world = Verse.Find.WorldObjects.AllWorldObjects.FirstOrDefault(w => w.ID == aerial);
  if (world == null || AccessTools.Field(world.GetType(), "vehicle")?.GetValue(world) is not Pawn vehicle) return;
  var carried = Carried(vehicle).ToDictionary(t => t.thingIDNumber);
  int left = count < 0 ? int.MaxValue : count;
  foreach (var id in Split(ids, ',').Select(I)) {
   if (left <= 0) break;
   if (!carried.TryGetValue(id, out var thing) || thing is Pawn || thing.ParentHolder is not Pawn_InventoryTracker owner) continue;
   if (left >= thing.stackCount) {
    left -= thing.stackCount;
    thing.Notify_AbandonedAtTile(world.Tile);
    owner.innerContainer.Remove(thing);
    thing.Destroy();
   } else {
    var part = thing.SplitOff(left);
    part.Notify_AbandonedAtTile(world.Tile);
    part.Destroy();
    left = 0;
   }
  }
 }

 // ---- stashing vehicles ----

 internal static bool CaptureStash(object window) {
  if (!MpApi.MpBridge.Capturing) return true;
  SendStash(((WorldObject)Get(window, "caravan")!).ID, Goods((List<TransferableOneWay>)Get(window, "transferables")!));
  return false;
 }

 static void SendStash(int caravan, string data) {
  var from = Verse.Find.WorldObjects.Caravans.FirstOrDefault(c => c.ID == caravan);
  if (from == null) return;
  M("StashedVehicle", "Create")!.Invoke(null, new object?[] { from, null, Goods(data) });
 }

 // ---- forming a caravan with vehicles ----

 internal const int Form = 0, ReformNow = 1, ReformLeaving = 2;

 static FieldInfo Formation => AccessTools.Field(T("CaravanFormation"), "formation");
 static object Assigned => AccessTools.Field(T("CaravanHelper"), "assignedSeats").GetValue(null)!;
 static IEnumerable<object> Seats() => ((IDictionary)Get(Assigned, "AllAssignments")!).Values.Cast<object>().ToList();

 internal static bool Refused;

 internal static bool CaptureCaravan(int kind) {
  Refused = false;
  if (!MpApi.MpBridge.Capturing || Formation.GetValue(null) is not object formation) return true;
  var dialog = (Dialog_FormCaravan)Get(formation, "Dialog")!;
  var map = (Map)Get(formation, "Map")!;
  // The mod's own check, run at once so that a refusal is told to the sender and the window stays open.
  if (!(bool)M("CaravanFormation", "CheckForErrors")!.Invoke(null, null)!) { Refused = true; return false; }
  var seats = string.Join(";", Seats().Select(s => {
   var handler = Get(s, "handler")!;
   return N(((Pawn)Get(s, "pawn")!).thingIDNumber) + "," + N(((Thing)Get(handler, "vehicle")!).thingIDNumber) + "," + (string)Get(Get(handler, "role")!, "key")!;
  }));
  SendCaravan(map, kind, TransferSync.CaravanOption(dialog), seats);
  if (kind != Form) dialog.Close(false);
  return false;
 }

 static void SendCaravan(Map map, int kind, string option, string seats) {
  if (map == null) return;
  var error = TransferSync.BuildCaravan(map, option, out var dialog);
  if (error != null) { Reject(error); return; }
  var assigned = Assigned;
  var clear = AccessTools.Method(assigned.GetType(), "Clear");
  var set = AccessTools.Method(assigned.GetType(), "SetAssignment");
  // The sender (or anyone else) may have a caravan window open: its choice comes back afterwards.
  var formationBefore = Formation.GetValue(null);
  var seatsBefore = Seats();
  try {
   var formation = Activator.CreateInstance(T("FormationInfo")!, new object[] { dialog, map })!;
   Formation.SetValue(null, formation);
   AccessTools.Method(formation.GetType(), "RecacheTransferables").Invoke(formation, null);
   clear.Invoke(assigned, null);
   foreach (var row in Split(seats, ';')) {
    var p = row.Split(new[] { ',' }, 3);
    if (Find(I(p[0])) is not Pawn pawn || Handler(Find(I(p[1])), p[2]) is not object handler) continue;
    set.Invoke(assigned, new[] { Activator.CreateInstance(T("AssignedSeat")!, new[] { pawn, handler }) });
   }
   if (kind == Form) FormUp!.Invoke(null, null);
   else if (kind == ReformNow) Reform!.Invoke(null, null);
   else {
    var closure = FormatterServices.GetUninitializedObject(LeaveBehind!.DeclaringType!);
    foreach (var field in AccessTools.GetDeclaredFields(closure.GetType()).Where(f => f.FieldType == typeof(Dialog_FormCaravan))) field.SetValue(closure, dialog);
    LeaveBehind.Invoke(closure, null);
   }
  }
  finally {
   Formation.SetValue(null, formationBefore);
   clear.Invoke(assigned, null);
   foreach (var seat in seatsBefore) set.Invoke(assigned, new[] { seat });
  }
 }
}

[ForMod(ModFixes.VehicleFramework)]
[HarmonyPatch]
static class VehicleCargoPatch {
 static bool Prepare() => VehicleWindows.LoadButtons != null;
 static MethodBase TargetMethod() => VehicleWindows.LoadButtons!;
 static void Prefix(object __instance, out List<TransferableOneWay>? __state) => VehicleWindows.CaptureCargo(__instance, out __state);
 static void Postfix(object __instance, List<TransferableOneWay>? __state) => VehicleWindows.SendIfAccepted(__instance, __state);
 static void Finalizer() => VehicleWindows.HoldLister = false;
}

[ForMod(ModFixes.VehicleFramework)]
[HarmonyPatch]
static class VehicleListerPatch {
 static bool Prepare() => VehicleWindows.Lister != null;
 static MethodBase TargetMethod() => VehicleWindows.Lister!;
 static bool Prefix(ref bool __result) {
  if (!VehicleWindows.HoldLister) return true;
  __result = false;
  return false;
 }
}

[ForMod(ModFixes.VehicleFramework)]
[HarmonyPatch]
static class VehicleDropPatch {
 static bool Prepare() => VehicleWindows.Drop != null;
 static MethodBase TargetMethod() => VehicleWindows.Drop!;
 static bool Prefix(Thing __0, ref bool __result) { __result = false; return VehicleWindows.CaptureDrop(__0); }
}

[ForMod(ModFixes.VehicleFramework)]
[HarmonyPatch]
static class VehicleDropAllPatch {
 static bool Prepare() => VehicleWindows.DropAll != null;
 static MethodBase TargetMethod() => VehicleWindows.DropAll!;
 static bool Prefix(ref bool __result) { __result = false; return VehicleWindows.CaptureDrop(null); }
}

[ForMod(ModFixes.VehicleFramework)]
[HarmonyPatch]
static class VehicleUpgradePatch {
 static bool Prepare() => VehicleWindows.Upgrades().Any();
 static IEnumerable<MethodBase> TargetMethods() => VehicleWindows.Upgrades();
 static bool Prefix(ThingComp __instance, MethodBase __originalMethod, object[] __args) => VehicleWindows.CaptureUpgrade(__instance, __originalMethod, __args);
}

[ForMod(ModFixes.VehicleFramework)]
[HarmonyPatch]
static class VehicleSeatPatch {
 static bool Prepare() => VehicleWindows.DragEnd != null;
 static MethodBase TargetMethod() => VehicleWindows.DragEnd!;
 static bool Prefix() => VehicleWindows.CaptureSeat();
}

[ForMod(ModFixes.VehicleFramework)]
[HarmonyPatch]
static class VehicleAbandonPatch {
 static bool Prepare() => VehicleWindows.Abandons().Any();
 static IEnumerable<MethodBase> TargetMethods() => VehicleWindows.Abandons();
 static bool Prefix(object __instance, object[] __args) => VehicleWindows.CaptureAbandon(__instance, __args);
}

[ForMod(ModFixes.VehicleFramework)]
[HarmonyPatch]
static class VehicleStashPatch {
 static bool Prepare() => VehicleWindows.Stash != null;
 static MethodBase TargetMethod() => VehicleWindows.Stash!;
 static bool Prefix(object __instance, ref bool __result) {
  if (VehicleWindows.CaptureStash(__instance)) return true;
  __result = true;
  return false;
 }
}

[ForMod(ModFixes.VehicleFramework)]
[HarmonyPatch]
static class VehicleFormUpPatch {
 static bool Prepare() => VehicleWindows.FormUp != null;
 static MethodBase TargetMethod() => VehicleWindows.FormUp!;
 static bool Prefix(ref bool __result) {
  if (VehicleWindows.CaptureCaravan(VehicleWindows.Form)) return true;
  // True closes the window; after a refusal it stays open.
  __result = !VehicleWindows.Refused;
  return false;
 }
}

[ForMod(ModFixes.VehicleFramework)]
[HarmonyPatch]
static class VehicleReformPatch {
 static bool Prepare() => VehicleWindows.Reform != null;
 static MethodBase TargetMethod() => VehicleWindows.Reform!;
 static bool Prefix() => VehicleWindows.CaptureCaravan(VehicleWindows.ReformNow);
}

[ForMod(ModFixes.VehicleFramework)]
[HarmonyPatch]
static class VehicleLeaveBehindPatch {
 static bool Prepare() => VehicleWindows.LeaveBehind != null;
 static MethodBase TargetMethod() => VehicleWindows.LeaveBehind!;
 static bool Prefix() => VehicleWindows.CaptureCaravan(VehicleWindows.ReformLeaving);
}
}
