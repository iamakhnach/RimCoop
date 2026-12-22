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
}
