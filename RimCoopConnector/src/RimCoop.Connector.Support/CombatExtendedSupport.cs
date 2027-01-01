using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using RimCoop.MpApi;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// Combat Extended.
///  - It marks the methods its windows and tabs change the game with and registers them in a part that loads only next to
///    the Multiplayer mod (ModPatches/Multiplayer). The same registration is done here, and the mod is told it is in a
///    multiplayer game while co-op runs: its windows call those methods, and its fragments fly at once, not over frames.
///  - A laser beam's picture was spawned on a cell chosen by what this player's camera shows.
///  - A return raid was aimed at the map this player looks at.
/// </summary>
internal static class CombatExtendedSupport {
 internal const string PackageId = "CETeam.CombatExtended";

 static Type? T(string name) => AccessTools.TypeByName("CombatExtended." + name);
 static Type? Callbacks => T("Compatibility.Multiplayer");

 internal static void Register() {
  MpApi.MpBridge.RegisterCombatExtended();
  var type = Callbacks;
  var register = type == null ? null : AccessTools.Method(type, "registerCallbacks");
  var install = type == null ? null : AccessTools.Method(type, "Install");
  if (register == null || install == null) { Log.Warning("[RimCoop] Combat Extended has changed: its loadout windows are not synchronized."); return; }
  register.Invoke(null, new object[] {
   new Func<bool>(() => Session.LockstepControllingClock),
   new Func<bool>(() => MpApi.MpBridge.InCommandNow),
   new Func<bool>(() => MpApi.MpBridge.InOwnCommandNow),
   new Func<object, string, object, bool>((target, field, value) => false),
  });
  install.Invoke(Activator.CreateInstance(type!), null);
  // It clears the open window's choice on every computer, open or not.
  var remove = T("Dialog_ManageLoadouts") is Type dialog ? AccessTools.DeclaredMethod(dialog, "RemoveLoadout") : null;
  if (remove != null) new Harmony("stickeers.rimcoop.combatextended").Patch(remove, prefix: new HarmonyMethod(typeof(CombatExtendedSupport), nameof(RemoveWithoutWindow)));
 }

 static bool RemoveWithoutWindow(object __0) {
  var dialog = T("Dialog_ManageLoadouts")!;
  if (!Session.LockstepControllingClock || MpApi.MpBridge.Capturing || Find.WindowStack.Windows.Any(dialog.IsInstanceOfType)) return true;
  AccessTools.Method(T("LoadoutManager")!, "RemoveLoadout").Invoke(null, new[] { __0 });
  return false;
 }

 /// <summary>The camera's view holds nothing in co-op: the beam is spawned on the same cell everywhere.</summary>
 internal static bool InView(ref CellRect view, IntVec3 cell) => !Session.LockstepControllingClock && view.Contains(cell);
}

[ForMod(CombatExtendedSupport.PackageId)]
[HarmonyPatch]
static class CombatExtendedBeamPatch {
 static MethodBase? Target => AccessTools.TypeByName("CombatExtended.Lasers.LaserBeamCE") is Type t ? AccessTools.DeclaredMethod(t, "SpawnBeam") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
  var contains = AccessTools.Method(typeof(CellRect), nameof(CellRect.Contains), new[] { typeof(IntVec3) });
  foreach (var i in instructions) {
   if (i.Calls(contains)) { i.opcode = OpCodes.Call; i.operand = AccessTools.Method(typeof(CombatExtendedSupport), nameof(CombatExtendedSupport.InView)); }
   yield return i;
  }
 }
}

/// <summary>The raid goes to the map that was attacked from, which the method is given.</summary>
[ForMod(CombatExtendedSupport.PackageId)]
[HarmonyPatch]
static class CombatExtendedRaidPatch {
 static MethodBase? Target => AccessTools.TypeByName("CombatExtended.WorldObjects.HostilityRaider") is Type t ? AccessTools.DeclaredMethod(t, "TryRaid") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
  var current = AccessTools.PropertyGetter(typeof(Find), nameof(Find.CurrentMap));
  foreach (var i in instructions) {
   if (i.Calls(current)) { i.opcode = OpCodes.Ldarg_1; i.operand = null; }
   yield return i;
  }
 }
}
/// <summary>
/// Black smoke is ticked with Parallel.ForEach: each cloud shuffles its neighbours with the shared random
/// generator and reads their density while other threads change it, so no two computers agree. In the
/// shared game the clouds are ticked one after another, in the order they appeared.
/// </summary>
[ForMod(CombatExtendedSupport.PackageId)]
[HarmonyPatch]
static class CombatExtendedSmokePatch {
 static Type? Tracker => AccessTools.TypeByName("CombatExtended.BlackSmokeTracker");
 static MethodBase? Target => Tracker is Type t ? AccessTools.DeclaredMethod(t, "MapComponentTick") : null;
 static FieldInfo? smoke;
 static MethodInfo? tick, spread;

 static bool Prepare() {
  if (Target == null || AccessTools.TypeByName("CombatExtended.Smoke") is not Type cloud) return false;
  smoke = AccessTools.Field(Tracker, "_smoke");
  tick = AccessTools.DeclaredMethod(cloud, "ParallelTick");
  spread = AccessTools.DeclaredMethod(cloud, "DoSpreadToAdjacentCells");
  return smoke != null && tick != null && spread != null;
 }
 static MethodBase TargetMethod() => Target!;

 static bool Prefix(object __instance) {
  if (!Session.LockstepControllingClock) return true;
  var clouds = (System.Collections.IList)smoke!.GetValue(__instance)!;
  for (int i = 0; i < clouds.Count; i++) tick!.Invoke(clouds[i], null);
  // The list grows while clouds spread, as in the mod's own loop.
  for (int i = 0; i < clouds.Count; i++) spread!.Invoke(clouds[i], null);
  return false;
 }
}
}

namespace RimCoop.MpApi {
internal static partial class MpBridge {
 internal static bool InCommandNow => InCommand;
 internal static bool InOwnCommandNow => Executing > 0 ? executingBySelf : Session.CurrentCommandScope != null && Session.IsLocalScope(Session.CurrentCommandScope);

 /// <summary>Combat Extended's methods marked with its own attribute, and its loadouts sent by their numbers.</summary>
 internal static void RegisterCombatExtended() {
  EnsureCore();
  if (LoadoutCodec.TryCreate() is LoadoutCodec codec) MpCodec.Codecs.Insert(0, codec);
  var assembly = AccessTools.TypeByName("CombatExtended.Loadout")?.Assembly;
  if (assembly == null) return;
  int count = 0;
  foreach (var type in AccessTools.GetTypesFromAssembly(assembly))
   foreach (var method in AccessTools.GetDeclaredMethods(type)) {
    object? mark = null;
    try { mark = method.GetCustomAttributes(false).FirstOrDefault(a => a.GetType().FullName == "CombatExtended.Compatibility.Multiplayer+SyncMethodAttribute"); }
    catch (Exception e) { Log.Warning("[RimCoop] Combat Extended: could not read " + type.FullName + "." + method.Name + ": " + e.Message); }
    // The mod marks two searches that answer through ref and out parameters: a command cannot return anything.
    if (mark == null || method.IsAbstract || method.GetParameters().Any(p => p.ParameterType.IsByRef)) continue;
    var reg = RegisterMethod(method, null);
    var context = (int)AccessTools.Field(mark.GetType(), "syncContext").GetValue(mark)!;
    if (context != -1) reg.Context = context;
    if (AccessTools.Field(mark.GetType(), "exposeParameters").GetValue(mark) is int[] exposed) foreach (var i in exposed) reg.Exposed.Add(i);
    count++;
   }
  Log.Message("[RimCoop] Co-op support for Combat Extended: " + count + " methods synchronized.");
 }

 /// <summary>A loadout the game holds is sent as its number, a slot as the loadout's number and its place; a new one
 /// (being imported) is sent whole.</summary>
 sealed class LoadoutCodec : IMpTypeCodec {
  Type loadout = null!, slot = null!;
  MethodInfo byId = null!;
  PropertyInfo all = null!;

  internal static LoadoutCodec? TryCreate() {
   var loadout = AccessTools.TypeByName("CombatExtended.Loadout");
   var slot = AccessTools.TypeByName("CombatExtended.LoadoutSlot");
   var manager = AccessTools.TypeByName("CombatExtended.LoadoutManager");
   var byId = manager == null ? null : AccessTools.Method(manager, "GetLoadoutById");
   var all = manager == null ? null : AccessTools.Property(manager, "Loadouts");
   return loadout == null || slot == null || byId == null || all == null ? null : new LoadoutCodec { loadout = loadout, slot = slot, byId = byId, all = all };
  }

  public bool Handles(Type t) => t == loadout || t == slot;

  public void Write(BinaryWriter w, object value, Type type) {
   var list = ((IEnumerable)all.GetValue(null)!).Cast<object>().ToList();
   if (type == loadout) {
    if (list.Contains(value)) { w.Write(true); w.Write((int)AccessTools.Field(loadout, "uniqueID").GetValue(value)!); return; }
   } else {
    foreach (var owner in list) {
     int at = ((IList)AccessTools.Field(loadout, "_slots").GetValue(owner)!).IndexOf(value);
     if (at < 0) continue;
     w.Write(true); w.Write((int)AccessTools.Field(loadout, "uniqueID").GetValue(owner)!); w.Write(at); return;
    }
   }
   w.Write(false);
   w.Write(ScribeSync.Save((IExposable)value) ?? throw new NotSupportedException("Could not save " + type.Name));
  }

  public object? Read(BinaryReader r, Type type) {
   if (!r.ReadBoolean()) {
    var load = AccessTools.Method(typeof(ScribeSync), nameof(ScribeSync.Load)).MakeGenericMethod(type);
    return load.Invoke(null, new object[] { r.ReadString() }) ?? throw new InvalidDataException("Could not load " + type.Name);
   }
   var found = byId.Invoke(null, new object[] { r.ReadInt32() }) ?? throw new InvalidDataException("That loadout no longer exists");
   if (type == loadout) return found;
   var slots = (IList)AccessTools.Field(loadout, "_slots").GetValue(found)!;
   int at = r.ReadInt32();
   return at < slots.Count ? slots[at] : throw new InvalidDataException("That loadout slot no longer exists");
  }
 }
}
}
