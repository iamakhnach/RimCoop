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
/// The Borg Collective: what its windows and tabs write straight into the game is sent to everyone - starting an upgrade
/// in the reconstructor, linking and severing drones in the relay's tab, suspending an order in the assimilation matrix.
/// </summary>
internal static class BorgSupport {
 internal const string PackageId = "TheBorg.Collective.Main";

 static Type? T(string name) => AccessTools.TypeByName("TheBorg.Buildings." + name);

 internal static void Register() {
  Sync(T("Building_Reconstructor"), "StartUpgrade");
  Sync(T("SubspaceRelay.CompSubspaceRelay"), "ForceManualLink");
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(BorgSupport), nameof(Sever)));
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(BorgSupport), nameof(Suspend)));
 }

 static void Sync(Type? type, string method) {
  if (type != null && AccessTools.DeclaredMethod(type, method) is MethodInfo found) MpApi.MpBridge.SyncMethod(found);
  else Log.Warning("[RimCoop] The Borg Collective has changed: " + method + " is not synchronized.");
 }

 internal static ThingComp? Relay(object tab) =>
  (Find.Selector.SingleSelectedThing as ThingWithComps)?.AllComps.FirstOrDefault(c => c.GetType().Name == "CompSubspaceRelay");

 internal static IList Drones(ThingComp relay) => (IList)AccessTools.Field(relay.GetType(), "linkedDrones").GetValue(relay)!;

 internal static void SendSevered(ThingComp relay, List<Pawn> before) {
  var drones = Drones(relay);
  foreach (var drone in before.Where(d => !drones.Contains(d)).ToList()) {
   drones.Add(drone);
   Sever(relay.parent, drone);
  }
 }

 static void Sever(Thing relay, Pawn drone) {
  var comp = (relay as ThingWithComps)?.AllComps.FirstOrDefault(c => c.GetType().Name == "CompSubspaceRelay");
  if (comp != null) Drones(comp).Remove(drone);
 }

 internal static void Suspend(Bill bill, bool suspended) { if (bill != null) bill.suspended = suspended; }
}

[ForMod(BorgSupport.PackageId)]
[HarmonyPatch]
static class BorgRelayTabPatch {
 static MethodBase? Target => AccessTools.TypeByName("TheBorg.Buildings.SubspaceRelay.ITab_SubspaceRelay") is Type t ? AccessTools.DeclaredMethod(t, "FillTab") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static void Prefix(object __instance, out (ThingComp relay, List<Pawn> drones)? __state) =>
  __state = MpApi.MpBridge.Capturing && BorgSupport.Relay(__instance) is ThingComp relay ? (relay, BorgSupport.Drones(relay).Cast<Pawn>().ToList()) : null;
 static void Postfix((ThingComp relay, List<Pawn> drones)? __state) { if (__state is var (relay, drones)) BorgSupport.SendSevered(relay, drones); }
}

[ForMod(BorgSupport.PackageId)]
[HarmonyPatch]
static class BorgBillRowPatch {
 static MethodBase? Target => AccessTools.TypeByName("TheBorg.Buildings.AssimilationMatrix.ITab_BorgBills") is Type t ? AccessTools.DeclaredMethod(t, "DrawBorgBillRow") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static void Prefix(Bill __1, out bool? __state) => __state = MpApi.MpBridge.Capturing ? __1.suspended : null;
 static void Postfix(Bill __1, bool? __state) {
  if (!(__state is bool before) || __1.suspended == before) return;
  __1.suspended = before;
  BorgSupport.Suspend(__1, !before);
 }
}
}
