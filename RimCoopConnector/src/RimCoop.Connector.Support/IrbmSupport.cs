using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// InterRim Ballistic Missile.
///  - A strategic strike on a map waits for the white screen: three seconds of real time counted while frames are drawn,
///    then it damages the whole map. In co-op the three seconds are 180 ticks of the simulation.
///  - A missile silo's launch: the player orders the missiles in a window and picks a target for each with cursors opened
///    by that window, not by a button, so the launch stayed on that computer. The picking stays local; when the last
///    target is chosen, the silos, the order of the missiles and the targets go to everyone as one command.
/// </summary>
internal static class IrbmSupport {
 internal const string PackageId = "kazepsi.irbm";

 static Type? T(string name) => AccessTools.TypeByName("IRBM." + name);

 internal static MethodInfo? CountdownUpdate => T("StrategicImpactCountdown") is Type t ? AccessTools.DeclaredMethod(t, "Update") : null;
 internal static MethodInfo? FinishTargeting => T("Building_MissileSilo") is Type t ? AccessTools.DeclaredMethod(t, "FinishTargeting") : null;

 internal static void Register() {
  if (FinishTargeting == null || CountdownUpdate == null) { Log.Warning("[RimCoop] InterRim Ballistic Missile has changed: its launches are not synchronized."); return; }
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(IrbmSupport), nameof(Launch)));
  // The window only writes the order of the missiles into the silo before the cursor: that goes with the launch.
  if (T("Dialog_LaunchConfig") is Type window) ModWindowWatch.LeaveAlone(window);
  IrbmOrders.Register();
 }

 static object? Get(object source, string field) => AccessTools.Field(source.GetType(), field).GetValue(source);
 static void Set(object target, string field, object? value) => AccessTools.Field(target.GetType(), field).SetValue(target, value);
 static IList NewList(object owner, string field) {
  var list = (IList)Activator.CreateInstance(AccessTools.Field(owner.GetType(), field).FieldType)!;
  Set(owner, field, list);
  return list;
 }

 static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
 static string F(float f) => f.ToString("R", CultureInfo.InvariantCulture);
 static int I(string s) => int.Parse(s, CultureInfo.InvariantCulture);
 static float D(string s) => float.Parse(s, CultureInfo.InvariantCulture);
 static string Id(object? thing) => thing is Thing t ? N(t.thingIDNumber) : "";
 static Thing? ThingOf(string s) => s.Length == 0 ? null : EditAddress.FindThing(I(s));
 static string ObjectId(object? o) => o is WorldObject w ? N(w.ID) : "";
 static WorldObject? ObjectOf(string s) => s.Length == 0 ? null : Find.WorldObjects.AllWorldObjects.FirstOrDefault(w => w.ID == I(s));

 static string Entry(object e) => string.Join(",", ((Def)Get(e, "bodyDef")!).defName, ((Def)Get(e, "warheadDef")!).defName, N((int)Get(e, "count")!), Id(Get(e, "launcher")));

 static string Target(object t) {
  var tile = (PlanetTile)Get(t, "tile")!;
  var cell = (IntVec3)Get(t, "cell")!;
  var vec = (Vector3)Get(t, "targetVec")!;
  return string.Join(",", N(tile.tileId), tile.Valid ? N(tile.Layer.LayerID) : "0", N(cell.x), N(cell.y), N(cell.z), ObjectId(Get(t, "targetMapParent")), F(vec.x), F(vec.y), F(vec.z),
   N((int)Get(t, "sequenceIndex")!), Id(Get(t, "launcher")), Id(Get(t, "targetPawn")), ObjectId(Get(t, "targetMissile")), ObjectId(Get(t, "targetSatellite")));
 }

 internal static bool SendLaunch(Thing silo) {
  if (!MpApi.MpBridge.Capturing) return true;
  var partners = ((IEnumerable)Get(silo, "salvoPartners")!).Cast<Thing>().ToList();
  var sequence = ((IEnumerable)Get(silo, "globalLaunchSequence")!).Cast<object>().ToList();
  var targets = ((IEnumerable)Get(silo, "queuedTargets")!).Cast<object>().ToList();
  var data = string.Join(";", partners.Select(p => N(p.thingIDNumber))) + "|" + string.Join(";", sequence.Select(Entry)) + "|" + string.Join(";", targets.Select(Target));
  // This computer's silo goes back to idle: it starts together with everyone's.
  Set(silo, "isTargeting", false);
  AccessTools.Field(silo.GetType(), "targetingSilo").SetValue(null, null);
  var utility = T("IRBM_TargetingUtility")!;
  if (ReferenceEquals(AccessTools.Field(utility, "activeLauncher").GetValue(null), silo)) AccessTools.Field(utility, "activeLauncher").SetValue(null, null);
  foreach (var field in new[] { "queuedTargets", "globalLaunchSequence", "salvoPartners" }) ((IList)Get(silo, field)!).Clear();
  Set(silo, "isSalvoLeader", false);
  Launch(silo, data);
  return false;
 }

 /// <summary>The end of the targeting, on every computer at the same tick.</summary>
 static void Launch(Thing silo, string data) {
  var parts = data.Split('|');
  if (silo == null || !silo.Spawned || parts.Length != 3) return;
  string[] Items(string s) => s.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);

  var partners = NewList(silo, "salvoPartners");
  foreach (var id in Items(parts[0])) if (ThingOf(id) is Thing partner) partners.Add(partner);
  Set(silo, "isSalvoLeader", partners.Count > 0);

  var sequence = NewList(silo, "globalLaunchSequence");
  var entryType = T("LaunchSequenceEntry")!;
  foreach (var item in Items(parts[1])) {
   var p = item.Split(',');
   var entry = Activator.CreateInstance(entryType)!;
   foreach (var (field, name) in new[] { ("bodyDef", p[0]), ("warheadDef", p[1]) })
    Set(entry, field, GenDefDatabase.GetDefSilentFail(AccessTools.Field(entryType, field).FieldType, name, false));
   Set(entry, "count", I(p[2]));
   Set(entry, "launcher", ThingOf(p[3]));
   sequence.Add(entry);
  }

  var targets = NewList(silo, "queuedTargets");
  var targetType = T("LaunchTarget")!;
  foreach (var item in Items(parts[2])) {
   var p = item.Split(',');
   var target = Activator.CreateInstance(targetType)!;
   Set(target, "tile", I(p[0]) < 0 ? PlanetTile.Invalid : new PlanetTile(I(p[0]), I(p[1])));
   Set(target, "cell", new IntVec3(I(p[2]), I(p[3]), I(p[4])));
   Set(target, "targetMapParent", ObjectOf(p[5]));
   Set(target, "targetVec", new Vector3(D(p[6]), D(p[7]), D(p[8])));
   Set(target, "sequenceIndex", I(p[9]));
   Set(target, "launcher", ThingOf(p[10]));
   Set(target, "targetPawn", ThingOf(p[11]));
   Set(target, "targetMissile", ObjectOf(p[12]));
   Set(target, "targetSatellite", ObjectOf(p[13]));
   targets.Add(target);
  }

  // The mod turns the view to the silo's map: every player keeps their own.
  var view = Current.Game.currentMapIndex;
  Current.Game.currentMapIndex = (sbyte)silo.Map.Index;
  MpApi.MpBridge.Executing++;
  try { FinishTargeting!.Invoke(silo, null); }
  finally { MpApi.MpBridge.Executing--; Current.Game.currentMapIndex = view; }
 }
}

[ForMod(IrbmSupport.PackageId)]
[HarmonyPatch]
static class IrbmLaunchPatch {
 static bool Prepare() => IrbmSupport.FinishTargeting != null;
 static MethodBase TargetMethod() => IrbmSupport.FinishTargeting!;
 static bool Prefix(Thing __instance) => IrbmSupport.SendLaunch(__instance);
}

[ForMod(IrbmSupport.PackageId)]
[HarmonyPatch]
static class IrbmCountdownFramePatch {
 static bool Prepare() => IrbmSupport.CountdownUpdate != null;
 static MethodBase TargetMethod() => IrbmSupport.CountdownUpdate!;
 static bool Prefix() => !Session.LockstepControllingClock || Session.InSimulation;
}

/// <summary>The countdown runs on the simulation's ticks; its Time.deltaTime reads as one tick there (ModDeterminism).</summary>
[ForMod(IrbmSupport.PackageId)]
[HarmonyPatch]
static class IrbmCountdownTickPatch {
 static bool Prepare() => IrbmSupport.CountdownUpdate != null;
 static MethodBase TargetMethod() => AccessTools.Method(typeof(TickManager), nameof(TickManager.DoSingleTick));
 static readonly Action? update = IrbmSupport.CountdownUpdate is MethodInfo m ? AccessTools.MethodDelegate<Action>(m) : null;
 static void Postfix() {
  if (Session.LockstepControllingClock && Session.InSimulation) update!();
 }
}
}
