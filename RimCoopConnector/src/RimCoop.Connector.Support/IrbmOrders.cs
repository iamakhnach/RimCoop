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
/// InterRim Ballistic Missile, everything besides the silo's launch: the windows of the silo (assembly, anti-air
/// settings, dismantling), the salvo of planetary guns and the satellites. Their cursors and windows stay with the player
/// who opened them; what they end in is sent to everyone.
/// </summary>
internal static class IrbmOrders {
 static Type? T(string name) => AccessTools.TypeByName("IRBM." + name);
 static MethodInfo? M(string type, string name) => T(type) is Type t ? AccessTools.DeclaredMethod(t, name) : null;

 internal static MethodInfo? StartAssembly => M("CompMissileAssembler", "StartAssembly");
 internal static MethodInfo? AntiAirWindow => M("Dialog_AutoAntiAirConfig", "DoWindowContents");
 internal static MethodInfo? Dismantle => M("Dialog_DismantleMissile", "ExecuteDismantle");
 internal static MethodInfo? Salvo => M("Building_CIWS_Planetary", "FinishTargeting");
 internal static MethodInfo? Teleport => M("Dialog_TractorFilter", "ExecuteTeleport");

 /// <summary>The method run when the observation target is picked.</summary>
 internal static MethodInfo? Observe => T("WorldObject_Satellite") is Type t
  ? AccessTools.GetDeclaredMethods(t).FirstOrDefault(m => m.Name.StartsWith("<StartTargeting>") && m.ReturnType == typeof(bool)) : null;

 internal static void Register() {
  if (StartAssembly != null) MpApi.MpBridge.SyncMethod(StartAssembly); else Changed("missile assembly");
  foreach (var name in new[] { "SetAntiAir", "SendDismantle", "SendSalvo", "SendObserve", "SendTeleport" })
   MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(IrbmOrders), name));
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(IrbmOrders), nameof(QuantumStrike)));
  if (ExecuteStrike == null) Changed("the quantum strike");
  foreach (var name in new[] { "ActivatePowerBeam", "ActivateBombardment" })
   if (M("WorldObject_Satellite", name) is MethodInfo strike) MpApi.MpBridge.SyncMethod(strike); else Changed(name);
  if (AntiAirWindow == null || Dismantle == null || Salvo == null || Teleport == null || Observe == null) Changed("some orders");

  // Cursors in a row, opened by one button: the whole chain belongs to the player who pressed it.
  foreach (var name in new[] { "StartTargeting", "StartEnergyBeamTargeting", "StartBombardmentTargeting", "StartTractorTargeting" })
   if (M("WorldObject_Satellite", name) is MethodInfo start) GizmoInput.LocalActions.Add(start); else Changed(name);
  if (T("Building_CIWS_Planetary") is Type gun)
   foreach (var type in gun.GetNestedTypes(AccessTools.all).Concat(new[] { gun }))
    foreach (var method in AccessTools.GetDeclaredMethods(type).Where(m => m.Name.StartsWith("<GetGizmos>")))
     if (IlCalls.Of(method).Any(c => c.Name == "StartPlanetaryAntiAirTargeting" || c.Name == "StartCrossfireTargeting")) GizmoInput.LocalActions.Add(method);

  foreach (var name in new[] { "Dialog_AssembleMissile", "Dialog_AutoAntiAirConfig", "Dialog_DismantleMissile", "Dialog_TractorFilter" })
   if (T(name) is Type window) ModWindowWatch.LeaveAlone(window);
 }

 static void Changed(string what) => Log.Warning("[RimCoop] InterRim Ballistic Missile has changed: " + what + " is not synchronized.");

 static object? Get(object source, string field) => AccessTools.Field(source.GetType(), field).GetValue(source);
 static void Set(object target, string field, object? value) => AccessTools.Field(target.GetType(), field).SetValue(target, value);
 static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
 static int I(string s) => int.Parse(s, CultureInfo.InvariantCulture);
 static string[] Split(string s, char by) => s.Split(new[] { by }, StringSplitOptions.RemoveEmptyEntries);
 static string Ids(IEnumerable things) => string.Join(",", things.Cast<Thing>().Select(t => N(t.thingIDNumber)));
 static List<Thing> Things(string ids) => Split(ids, ',').Select(i => EditAddress.FindThing(I(i))).Where(t => t != null).Cast<Thing>().ToList();

 // ---- the quantum strike of an ability ----

 internal static MethodInfo? ExecuteStrike => M("Ability_QuantumTacticalStrike", "ExecuteStrike");

 /// <summary>The ability has a cursor of its own that strikes at once: the pick becomes a command.</summary>
 internal static bool SendStrike(Ability ability, Def warhead, IntVec3 cell, Pawn? locked) {
  if (!MpApi.MpBridge.Capturing) return true;
  QuantumStrike(ability.pawn, ability.def, warhead.defName, cell, locked);
  return false;
 }

 static void QuantumStrike(Pawn pawn, AbilityDef def, string warhead, IntVec3 cell, Pawn? locked) {
  var ability = pawn?.abilities?.GetAbility(def, true);
  // Two players may have aimed the same charge.
  if (ability == null || ExecuteStrike == null || !ability.CanCast) return;
  var type = ExecuteStrike.GetParameters()[0].ParameterType;
  if (GenDefDatabase.GetDefSilentFail(type, warhead, false) is Def found) ExecuteStrike.Invoke(ability, new object?[] { found, cell, locked });
 }

 // ---- anti-air settings ----

 internal static readonly string[] AntiAirFields = { "aaEnabled", "aaInterceptNonIncoming", "aaMaxRange", "aaMinProgress", "aaMode", "aaSaturatedInterval", "aaDistributedCount" };

 internal static List<(Thing silo, object[] values)> ReadAntiAir(object window) =>
  ((IEnumerable)Get(window, "silos")!).Cast<Thing>().Select(s => (s, AntiAirFields.Select(f => Get(s, f)!).ToArray())).ToList();

 internal static void SendAntiAir(List<(Thing silo, object[] values)> before) {
  foreach (var (silo, values) in before)
   for (int i = 0; i < AntiAirFields.Length; i++) {
    var now = Get(silo, AntiAirFields[i])!;
    if (now.Equals(values[i])) continue;
    Set(silo, AntiAirFields[i], values[i]);
    SetAntiAir(silo, i, Convert.ToSingle(now, CultureInfo.InvariantCulture));
   }
 }

 static void SetAntiAir(Thing silo, int field, float value) {
  if (silo == null || field < 0 || field >= AntiAirFields.Length) return;
  var type = AccessTools.Field(silo.GetType(), AntiAirFields[field]).FieldType;
  Set(silo, AntiAirFields[field], type.IsEnum ? Enum.ToObject(type, (int)value) : Convert.ChangeType(value, type, CultureInfo.InvariantCulture));
 }

 // ---- dismantling ----

 internal static bool CaptureDismantle(object window) {
  if (!MpApi.MpBridge.Capturing) return true;
  var data = string.Join(";", ((IEnumerable)Get(window, "entries")!).Cast<object>().Where(e => (int)Get(e, "toDismantle")! > 0)
   .Select(e => string.Join(",", ((Def)Get(e, "bodyDef")!).defName, ((Def)Get(e, "warheadDef")!).defName, N((int)Get(e, "toDismantle")!))));
  if (data.Length > 0) SendDismantle(Ids((IEnumerable)Get(window, "silos")!), data);
  return false;
 }

 /// <summary>The same window, made and filled inside the simulation, does the dismantling.</summary>
 static void SendDismantle(string silos, string data) {
  var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(T("Building_MissileSilo")!))!;
  foreach (var silo in Things(silos)) list.Add(silo);
  if (list.Count == 0) return;
  var window = Activator.CreateInstance(Dismantle!.DeclaringType!, new object[] { list })!;
  foreach (var entry in (IEnumerable)Get(window, "entries")!) {
   var row = data.Split(';').Select(r => r.Split(',')).FirstOrDefault(r => r[0] == ((Def)Get(entry, "bodyDef")!).defName && r[1] == ((Def)Get(entry, "warheadDef")!).defName);
   Set(entry, "toDismantle", row == null ? 0 : I(row[2]));
  }
  Dismantle.Invoke(window, null);
 }

 // ---- the salvo of planetary guns ----

 internal static bool CaptureSalvo(Thing gun) {
  if (!MpApi.MpBridge.Capturing) return true;
  var partners = (IList)Get(gun, "salvoPartners")!;
  var targets = (IList)Get(gun, "queuedSalvoTargets")!;
  bool antiAir = (bool)Get(gun, "isTargetingAntiAir")!;
  var data = string.Join(";", targets.Cast<object>().Select(Target));
  string others = Ids(partners);
  Set(gun, "isTargeting", false); Set(gun, "isTargetingAntiAir", false); Set(gun, "isSalvoLeader", false);
  partners.Clear(); targets.Clear();
  SendSalvo(gun, others, antiAir, data);
  return false;
 }

 static string Id(object? o) => o is WorldObject w ? N(w.ID) : o is Thing t ? N(t.thingIDNumber) : "";
 static WorldObject? Object(string id) => id.Length == 0 ? null : Find.WorldObjects.AllWorldObjects.FirstOrDefault(w => w.ID == I(id));
 static string F(float f) => f.ToString("R", CultureInfo.InvariantCulture);
 static float D(string s) => float.Parse(s, CultureInfo.InvariantCulture);

 static string Target(object t) {
  var tile = (PlanetTile)Get(t, "tile")!;
  var cell = (IntVec3)Get(t, "cell")!;
  var vec = (UnityEngine.Vector3)Get(t, "targetVec")!;
  return string.Join(",", N(tile.tileId), tile.Valid ? N(tile.Layer.LayerID) : "0", N(cell.x), N(cell.y), N(cell.z), Id(Get(t, "targetMapParent")), F(vec.x), F(vec.y), F(vec.z),
   N((int)Get(t, "sequenceIndex")!), Id(Get(t, "launcher")), Id(Get(t, "targetPawn")), Id(Get(t, "targetMissile")), Id(Get(t, "targetSatellite")));
 }

 static void SendSalvo(Thing gun, string others, bool antiAir, string data) {
  if (gun == null || !gun.Spawned) return;
  var partners = (IList)Get(gun, "salvoPartners")!;
  var targets = (IList)Get(gun, "queuedSalvoTargets")!;
  partners.Clear(); targets.Clear();
  foreach (var other in Things(others)) partners.Add(other);
  var targetType = T("LaunchTarget")!;
  foreach (var item in Split(data, ';')) {
   var p = item.Split(',');
   var target = Activator.CreateInstance(targetType)!;
   Set(target, "tile", I(p[0]) < 0 ? PlanetTile.Invalid : new PlanetTile(I(p[0]), I(p[1])));
   Set(target, "cell", new IntVec3(I(p[2]), I(p[3]), I(p[4])));
   Set(target, "targetMapParent", Object(p[5]));
   Set(target, "targetVec", new UnityEngine.Vector3(D(p[6]), D(p[7]), D(p[8])));
   Set(target, "sequenceIndex", I(p[9]));
   Set(target, "launcher", p[10].Length == 0 ? null : EditAddress.FindThing(I(p[10])));
   Set(target, "targetPawn", p[11].Length == 0 ? null : EditAddress.FindThing(I(p[11])));
   Set(target, "targetMissile", Object(p[12]));
   Set(target, "targetSatellite", Object(p[13]));
   targets.Add(target);
  }
  if (targets.Count == 0) return;
  Set(gun, "isSalvoLeader", partners.Count > 0);
  Set(gun, "isTargetingAntiAir", antiAir);
  KeepView(gun.Map, () => Salvo!.Invoke(gun, null));
 }

 /// <summary>The mod turns the view to where the order acts: every player keeps their own.</summary>
 static void KeepView(Map? work, Action body) {
  var view = Current.Game.currentMapIndex;
  if (work != null) Current.Game.currentMapIndex = (sbyte)work.Index;
  MpApi.MpBridge.Executing++;
  try { body(); }
  finally { MpApi.MpBridge.Executing--; Current.Game.currentMapIndex = view; }
 }

 // ---- satellites ----

 internal static bool CaptureObserve(WorldObject satellite, GlobalTargetInfo target) {
  if (!MpApi.MpBridge.Capturing) return true;
  if (target.IsValid) SendObserve(satellite, WorldTargets.Encode(target));
  return false;
 }

 static void SendObserve(WorldObject satellite, string world) {
  if (satellite == null || !WorldTargets.TryDecode(world, out var target)) return;
  bool own = MpApi.MpBridge.InOwnCommandNow;
  var view = Current.Game.CurrentMap;
  MpApi.MpBridge.Executing++;
  try { Observe!.Invoke(satellite, new object[] { target }); }
  finally {
   MpApi.MpBridge.Executing--;
   if (!own && view != null) Current.Game.CurrentMap = view;
  }
 }

 internal static bool CaptureTeleport(object window) {
  if (!MpApi.MpBridge.Capturing) return true;
  var data = string.Join(";", ((List<TransferableOneWay>)Get(window, "transferables")!).Where(t => t.CountToTransfer > 0)
   .Select(t => N(t.CountToTransfer) + ":" + Ids(t.things)));
  SendTeleport((Map)Get(window, "sourceMap")!, (Map)Get(window, "destMap")!, (IntVec3)Get(window, "destCell")!, (WorldObject)Get(window, "parentSatellite")!, data);
  return false;
 }

 static void SendTeleport(Map source, Map destination, IntVec3 cell, WorldObject satellite, string data) {
  if (source == null || destination == null || satellite == null) return;
  var window = Activator.CreateInstance(Teleport!.DeclaringType!, new object[] { source, destination, cell, satellite })!;
  var goods = new List<TransferableOneWay>();
  foreach (var row in Split(data, ';')) {
   var p = row.Split(':');
   var goodsRow = new TransferableOneWay();
   goodsRow.things.AddRange(Things(p[1]));
   if (goodsRow.things.Count == 0) continue;
   goodsRow.AdjustTo(Math.Min(I(p[0]), goodsRow.GetMaximumToTransfer()));
   goods.Add(goodsRow);
  }
  Set(window, "transferables", goods);
  Teleport.Invoke(window, null);
 }
}

[ForMod(IrbmSupport.PackageId)]
[HarmonyPatch]
static class IrbmAntiAirPatch {
 static bool Prepare() => IrbmOrders.AntiAirWindow != null;
 static MethodBase TargetMethod() => IrbmOrders.AntiAirWindow!;
 static void Prefix(object __instance, out List<(Thing silo, object[] values)>? __state) => __state = MpApi.MpBridge.Capturing ? IrbmOrders.ReadAntiAir(__instance) : null;
 static void Postfix(List<(Thing silo, object[] values)>? __state) { if (__state != null) IrbmOrders.SendAntiAir(__state); }
}

[ForMod(IrbmSupport.PackageId)]
[HarmonyPatch]
static class IrbmDismantlePatch {
 static bool Prepare() => IrbmOrders.Dismantle != null;
 static MethodBase TargetMethod() => IrbmOrders.Dismantle!;
 static bool Prefix(object __instance) => IrbmOrders.CaptureDismantle(__instance);
}

[ForMod(IrbmSupport.PackageId)]
[HarmonyPatch]
static class IrbmSalvoPatch {
 static bool Prepare() => IrbmOrders.Salvo != null;
 static MethodBase TargetMethod() => IrbmOrders.Salvo!;
 static bool Prefix(Thing __instance) => IrbmOrders.CaptureSalvo(__instance);
}

[ForMod(IrbmSupport.PackageId)]
[HarmonyPatch]
static class IrbmObservePatch {
 static bool Prepare() => IrbmOrders.Observe != null;
 static MethodBase TargetMethod() => IrbmOrders.Observe!;
 static bool Prefix(WorldObject __instance, GlobalTargetInfo __0, ref bool __result) {
  if (IrbmOrders.CaptureObserve(__instance, __0)) return true;
  __result = __0.IsValid;
  return false;
 }
}

[ForMod(IrbmSupport.PackageId)]
[HarmonyPatch]
static class IrbmTeleportPatch {
 static bool Prepare() => IrbmOrders.Teleport != null;
 static MethodBase TargetMethod() => IrbmOrders.Teleport!;
 static bool Prefix(object __instance) => IrbmOrders.CaptureTeleport(__instance);
}

[ForMod(IrbmSupport.PackageId)]
[HarmonyPatch]
static class IrbmQuantumStrikePatch {
 static bool Prepare() => IrbmOrders.ExecuteStrike != null;
 static MethodBase TargetMethod() => IrbmOrders.ExecuteStrike!;
 static bool Prefix(Ability __instance, Def __0, IntVec3 __1, Pawn? __2) => IrbmOrders.SendStrike(__instance, __0, __1, __2);
}
}
