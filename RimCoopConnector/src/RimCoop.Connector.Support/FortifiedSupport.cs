using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace RimCoop {
/// <summary>
/// Fortified Features Framework synchronizes most of itself through the Multiplayer API. Here is what it misses:
///  - a mech's work mode and recharge thresholds (its gizmo and window write them);
///  - the ammunition of carried turrets (a window of sliders);
///  - dropping a thing from the mech's gear tab.
/// </summary>
internal static class FortifiedSupport {
 internal const string PackageId = "AOBA.Framework";

 static Type? T(string name) => AccessTools.TypeByName("Fortified." + name);

 internal static void Register() {
  foreach (var mech in new[] { "OverseerMech", "HumanlikeOverseerMech" })
   foreach (var property in new[] { "WorkMode", "MinCharge", "MaxCharge" })
    if (T(mech) is Type type && AccessTools.DeclaredPropertySetter(type, property) is MethodInfo setter) MpApi.MpBridge.SyncMethod(setter);
    else Log.Warning("[RimCoop] Fortified Features Framework has changed: " + mech + "." + property + " is not synchronized.");
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(FortifiedSupport), nameof(SetAmmo)));
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(FortifiedSupport), nameof(Drop)));
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(FortifiedSupport), nameof(SelectAmmo)));
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(FortifiedSupport), nameof(RemoveWeapon)));
  if (AmmoChoices().Count() < 2 || RemoveWeaponMethod == null) Log.Warning("[RimCoop] Fortified Features Framework has changed: the controls of carried turrets are not synchronized.");
 }

 // ---- turret ammunition ----

 static object? Get(object source, string name) => AccessTools.Field(source.GetType(), name)?.GetValue(source) ?? AccessTools.Property(source.GetType(), name)?.GetValue(source);

 internal static IDictionary? Settings(object subTurret) => Get(subTurret, "Ammo") is object ammo ? Get(ammo, "ammoSettings") as IDictionary : null;

 internal static void SendAmmo(object subTurret, Dictionary<ThingDef, int> before) {
  if (!(Settings(subTurret) is IDictionary now) || !(Get(subTurret, "parent") is Thing parent)) return;
  var after = now.Keys.Cast<ThingDef>().ToDictionary(k => k, k => (int)now[k]!);
  var changed = before.Keys.Union(after.Keys).Where(k => before.GetValueOrDefault(k) != after.GetValueOrDefault(k)).ToList();
  if (changed.Count == 0) return;
  now.Clear();
  foreach (var pair in before) now[pair.Key] = pair.Value;
  foreach (var def in changed) SetAmmo(parent, (string)Get(subTurret, "ID")!, def, after.GetValueOrDefault(def));
 }

 static void SetAmmo(Thing parent, string id, ThingDef def, int count) {
  if (!(parent is ThingWithComps owner)) return;
  foreach (var comp in owner.AllComps) {
   if (!(AccessTools.Field(comp.GetType(), "turrets")?.GetValue(comp) is IEnumerable turrets)) continue;
   foreach (var turret in turrets) {
    if ((string?)Get(turret, "ID") != id || !(Settings(turret) is IDictionary settings)) continue;
    if (count <= 0) settings.Remove(def); else settings[def] = count;
   }
  }
 }

 // ---- the gizmo of a carried turret ----

 internal static MethodInfo? RemoveWeaponMethod => T("SubTurret") is Type t ? AccessTools.DeclaredMethod(t, "RemoveWeapon", new[] { typeof(bool) }) : null;

 /// <summary>The options of its "which ammunition" menus: the lambdas that write the choice.</summary>
 internal static IEnumerable<MethodBase> AmmoChoices() {
  var comp = T("CompTurretProjectile");
  var field = comp == null ? null : AccessTools.Field(comp, "selectedAmmoDef");
  if (field == null) return Enumerable.Empty<MethodBase>();
  return AccessTools.GetTypesFromAssembly(comp!.Assembly).Where(t => t.Name.Contains("<"))
   .SelectMany(AccessTools.GetDeclaredMethods)
   .Where(m => m.Name.Contains(">b__") && m.GetParameters().Length == 0 && m.ReturnType == typeof(void) && m.GetMethodBody() != null
    && PatchProcessor.ReadMethodBody(m).Any(p => p.Key == System.Reflection.Emit.OpCodes.Stfld && Equals(p.Value, field))).ToList();
 }

 /// <summary>Walks a lambda's captured variables, through the captures of the methods around it.</summary>
 static IEnumerable<object> Captured(object closure, int depth = 0) {
  foreach (var field in closure.GetType().GetFields(AccessTools.all)) {
   if (field.IsStatic || field.GetValue(closure) is not object value) continue;
   yield return value;
   if (depth < 3 && value.GetType().Name.Contains("<")) foreach (var inner in Captured(value, depth + 1)) yield return inner;
  }
 }

 internal static bool CaptureAmmoChoice(object closure) {
  if (!MpApi.MpBridge.Capturing) return true;
  var values = Captured(closure).ToList();
  var def = values.OfType<ThingDef>().FirstOrDefault();
  if (values.FirstOrDefault(v => v.GetType() == T("SubTurret")) is object turret) {
   if (Get(turret, "parent") is not Thing owner) return true;
   SelectAmmo(owner, (string)Get(turret, "ID")!, def);
   return false;
  }
  var comp = values.OfType<ThingComp>().FirstOrDefault(c => c.GetType() == T("CompTurretProjectile"))
   ?? values.Select(v => AccessTools.Field(v.GetType(), "compAmmo")?.GetValue(v) as ThingComp).FirstOrDefault(c => c != null);
  if (comp == null) return true;
  SelectAmmo(comp.parent, "", def);
  return false;
 }

 static IEnumerable<object> SubTurrets(Thing owner) {
  if (owner is not ThingWithComps thing) yield break;
  foreach (var comp in thing.AllComps)
   if (AccessTools.Field(comp.GetType(), "turrets")?.GetValue(comp) is IEnumerable turrets)
    foreach (var turret in turrets) yield return turret;
 }

 /// <summary>An empty id means the thing is the turret's gun itself.</summary>
 static void SelectAmmo(Thing owner, string id, ThingDef? def) {
  if (owner == null) return;
  object? turret = id.Length == 0 ? null : SubTurrets(owner).FirstOrDefault(t => (string?)Get(t, "ID") == id);
  var comp = id.Length == 0
   ? (owner as ThingWithComps)?.AllComps.FirstOrDefault(c => c.GetType() == T("CompTurretProjectile"))
   : turret == null ? null : Get(turret, "Ammo") as ThingComp;
  if (comp == null) return;
  AccessTools.Field(comp.GetType(), "selectedAmmoDef").SetValue(comp, def);
  if (turret != null) AccessTools.Field(turret.GetType(), "cannotShootNoAmmo")?.SetValue(turret, false);
 }

 internal static bool CaptureRemoveWeapon(object turret, bool drop) {
  if (!MpApi.MpBridge.Capturing || Get(turret, "parent") is not Thing owner) return true;
  RemoveWeapon(owner, (string)Get(turret, "ID")!, drop);
  return false;
 }

 static void RemoveWeapon(Thing owner, string id, bool drop) {
  var turret = SubTurrets(owner).FirstOrDefault(t => (string?)Get(t, "ID") == id);
  if (turret != null) RemoveWeaponMethod!.Invoke(turret, new object[] { drop });
 }

 // ---- gear tab ----

 internal static bool CaptureDrop(object tab, Thing thing) {
  if (!MpApi.MpBridge.Capturing || !(AccessTools.Property(tab.GetType(), "SelPawnForGear")?.GetValue(tab) is Pawn pawn)) return true;
  Drop(pawn, thing);
  return false;
 }

 /// <summary>What the tab's InterfaceDrop does, for a pawn named in the command and not the one selected.</summary>
 static void Drop(Pawn pawn, Thing thing) {
  if (pawn == null || thing == null) return;
  if (thing is Apparel apparel && pawn.apparel != null && pawn.apparel.WornApparel.Contains(apparel))
   pawn.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.RemoveApparel, apparel), JobTag.Misc);
  else if (thing is ThingWithComps weapon && pawn.equipment != null && pawn.equipment.AllEquipmentListForReading.Contains(weapon))
   pawn.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.DropEquipment, weapon), JobTag.Misc);
  else if (!thing.def.destroyOnDrop && pawn.inventory.innerContainer.Contains(thing) && pawn.Spawned)
   pawn.inventory.innerContainer.TryDrop(thing, pawn.Position, pawn.Map, ThingPlaceMode.Near, out _);
 }
}

/// <summary>
/// The camouflage and the perimeter scanner choose between a letter and a short message by the real time
/// since the last one: each computer then numbered its letters and messages differently. In the shared
/// game the pause is counted in game ticks, and every load starts it over.
/// </summary>
[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedAlarmClockPatch {
 static IEnumerable<MethodBase> TargetMethods() =>
  ModFixes.DeclaredMethods("Fortified.CompCamouflage", "Notify_BecameVisible").Concat(ModFixes.DeclaredMethods("Fortified.CompPerimeterScanner", "RunDetection"));

 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
  var real = AccessTools.PropertyGetter(typeof(RealTime), nameof(RealTime.LastRealTime));
  foreach (var i in instructions) {
   if (i.Calls(real)) i.operand = AccessTools.Method(typeof(FortifiedAlarmClockPatch), nameof(Clock));
   yield return i;
  }
 }

 internal static float Clock() => Session.LockstepControllingClock && Session.InSimulation ? Find.TickManager.TicksGame / 60f : RealTime.LastRealTime;
}

/// <summary>The time of the last letter is a static field: it survived a load and differed between computers.</summary>
[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch(typeof(Game), nameof(Game.FinalizeInit))]
static class FortifiedAlarmResetPatch {
 static void Postfix() {
  foreach (var name in new[] { "Fortified.CompCamouflage", "Fortified.CompPerimeterScanner" })
   if (AccessTools.TypeByName(name) is Type t) AccessTools.Field(t, "lastNotified")?.SetValue(null, -99999f);
 }
}

[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedAmmoPatch {
 static MethodBase? Target => AccessTools.TypeByName("Fortified.Dialog_SelectTurretsAmmo") is Type t ? AccessTools.DeclaredMethod(t, "DrawSubTurret") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static void Prefix(object __0, out Dictionary<ThingDef, int>? __state) =>
  __state = MpApi.MpBridge.Capturing && FortifiedSupport.Settings(__0) is IDictionary now ? now.Keys.Cast<ThingDef>().ToDictionary(k => k, k => (int)now[k]!) : null;
 static void Postfix(object __0, Dictionary<ThingDef, int>? __state) { if (__state != null) FortifiedSupport.SendAmmo(__0, __state); }
}

[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedDropPatch {
 static MethodBase? Target => AccessTools.TypeByName("Fortified.ITab_Mech_Gear") is Type t ? AccessTools.DeclaredMethod(t, "InterfaceDrop") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix(object __instance, Thing __0) => FortifiedSupport.CaptureDrop(__instance, __0);
}

[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedAmmoChoicePatch {
 static bool Prepare() => FortifiedSupport.AmmoChoices().Any();
 static IEnumerable<MethodBase> TargetMethods() => FortifiedSupport.AmmoChoices();
 static bool Prefix(object __instance) => FortifiedSupport.CaptureAmmoChoice(__instance);
}

[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedRemoveWeaponPatch {
 static bool Prepare() => FortifiedSupport.RemoveWeaponMethod != null;
 static MethodBase TargetMethod() => FortifiedSupport.RemoveWeaponMethod!;
 static bool Prefix(object __instance, bool __0) => FortifiedSupport.CaptureRemoveWeapon(__instance, __0);
}
}
