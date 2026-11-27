using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// Inventory Management (Quick Unload).
///  - Lock marks ("keep in inventory", "do not eat") live in two static sets of thing ids of
///    QuickUnloadGameComp, toggled by buttons drawn in the gear tab rows (vanilla and RPG Style Inventory)
///    and in Nice Inventory Tab. Static fields are not seen by the window watch, so the sets are compared
///    around those draws on input events: a change is undone and sent (qu.lock).
///  - Shift + drop opens the mod's count slider instead of the game's drop. RimCoop's own synchronized
///    drop (CallSync, ITab_Pawn_Gear.InterfaceDrop) steps aside in that case, the slider opens locally
///    and its confirmation is sent (qu.drop). Inside the shared simulation the mod's drop prefixes never
///    run: a replayed drop is the game's own (no slider on every computer, no Event.current there).
/// </summary>
internal static class QuickUnloadSupport {
 internal const string PackageId = "Helldan.InventoryManagement";
 const string LockKind = "qu.lock", DropKind = "qu.drop";

 static readonly Type? gameComp = AccessTools.TypeByName("InventoryManagement.QuickUnloadGameComp");
 static readonly FieldInfo? lockedStorage = gameComp == null ? null : AccessTools.Field(gameComp, "lockedStorage");
 static readonly FieldInfo? lockedConsume = gameComp == null ? null : AccessTools.Field(gameComp, "lockedConsume");
 static readonly Type? patchDrop = AccessTools.TypeByName("InventoryManagement.Patch_Drop");
 static readonly FieldInfo? settingsField = AccessTools.Field(AccessTools.TypeByName("InventoryManagement.QuickUnloadMod"), "settings");
 static readonly FieldInfo? sliderEnabled = AccessTools.Field(AccessTools.TypeByName("InventoryManagement.QuickUnloadSettings"), "enableDropCountSlider");

 internal static bool Available => lockedStorage != null && lockedConsume != null;

 static bool registered;

 internal static void Register() {
  registered = true;
  ModSupport.Register(LockKind, ApplyLock);
  ModSupport.Register(DropKind, ApplyDrop);
  CallSync.LocalHandlers.Add(SliderTakesDrop);
 }

 static HashSet<int>? Set(int which) => (which == 0 ? lockedStorage : lockedConsume)?.GetValue(null) as HashSet<int>;

 // ---- lock marks ----

 /// <summary>The draws where the player toggles the marks (the mod's own patch methods).</summary>
 internal static IEnumerable<MethodBase> LockEditors() {
  var row = AccessTools.Method(AccessTools.TypeByName("InventoryManagement.Patch_DrawThingRow"), "Postfix");
  if (row != null) yield return row;
  var item = AccessTools.Method(AccessTools.TypeByName("InventoryManagement.Patch_NiceInventoryTab"), "Prefix_DrawItem");
  if (item != null) yield return item;
 }

 /// <summary>Only on the player's input events: the sets are copied, so not on every repaint.</summary>
 internal static bool Watching() {
  if (!MpApi.MpBridge.Capturing) return false;
  var e = Event.current;
  return e != null && (e.type == EventType.MouseDown || e.type == EventType.MouseUp || e.type == EventType.KeyDown);
 }

 internal static int[][]? Snapshot() {
  var a = Set(0); var b = Set(1);
  return a == null || b == null ? null : new[] { a.ToArray(), b.ToArray() };
 }

 internal static void SendChanges(int[][] before) {
  for (int which = 0; which < 2; which++) {
   var set = Set(which);
   if (set == null) continue;
   var old = new HashSet<int>(before[which]);
   foreach (var id in set.Where(id => !old.Contains(id)).ToList()) { set.Remove(id); Send(which, id, true); }
   foreach (var id in old.Where(id => !set.Contains(id)).ToList()) { set.Add(id); Send(which, id, false); }
  }
 }

 static void Send(int which, int id, bool locked) => ModSupport.Submit(LockKind, Find.CurrentMap, which.ToString(), target: id, z: locked ? 1 : 0);

 static string? ApplyLock(Intent c) {
  if (!Available) return "Inventory Management has changed; this mark cannot be replayed";
  if (c.Option != "0" && c.Option != "1") return "Invalid command";
  var set = Set(c.Option == "0" ? 0 : 1);
  if (set == null) return "Inventory Management has changed; this mark cannot be replayed";
  if (c.Z == 1) set.Add(c.Target); else set.Remove(c.Target);
  return null;
 }

 // ---- drop count slider ----

 /// <summary>What the mod's prefix checks before it opens its slider (Patch_Drop.Prefix_InterfaceDrop).</summary>
 static bool SliderTakesDrop(MethodBase root, object instance, object[] args) =>
  root.Name == "InterfaceDrop" && args.Length > 0 && args[0] is Thing t && SliderWouldOpen(t);

 /// <summary>True when the mod (active) would open its count slider for this drop now.</summary>
 internal static bool SliderWouldOpen(Thing t) {
  if (!registered) return false;
  var settings = settingsField?.GetValue(null);   // set by the mod's constructor
  if (settings == null || sliderEnabled == null || !(sliderEnabled.GetValue(settings) is bool on) || !on) return false;
  return !t.def.destroyOnDrop && t.stackCount > 1 && Event.current != null && Event.current.shift;
 }

 /// <summary>The slider's confirmations: closures holding the item ("t", possibly in a nested closure) and the pawn.</summary>
 internal static IEnumerable<MethodBase> SliderActions() {
  if (patchDrop == null) yield break;
  foreach (var closure in patchDrop.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public))
   foreach (var m in closure.GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly))
    if (m.ReturnType == typeof(void) && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(int) && AccessTools.Field(closure, "pawn") != null)
     yield return m;
 }

 /// <summary>The mod's drop prefixes, skipped inside the shared simulation.</summary>
 internal static IEnumerable<MethodBase> DropPrefixes() {
  if (patchDrop == null) yield break;
  foreach (var name in new[] { "Prefix_InterfaceDrop", "Prefix_CommandDrop" }) { var m = AccessTools.Method(patchDrop, name); if (m != null) yield return m; }
 }

 static Thing? ItemOf(object closure) {
  foreach (var f in closure.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)) {
   var v = f.GetValue(closure);
   if (f.Name == "t" && v is Thing t) return t;
   if (f.Name.Contains("<>8__locals") && v != null && ItemOf(v) is Thing inner) return inner;
  }
  return null;
 }

 static void SetItem(object closure, Thing item) {
  foreach (var f in closure.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)) {
   if (f.Name == "t" && typeof(Thing).IsAssignableFrom(f.FieldType)) f.SetValue(closure, item);
   else if (f.Name.Contains("<>8__locals")) { var inner = Activator.CreateInstance(f.FieldType, true); SetItem(inner, item); f.SetValue(closure, inner); }
  }
 }

 internal static bool SendDrop(object closure, MethodBase method, int count) {
  if (!MpApi.MpBridge.Capturing || MpApi.MpBridge.SyncedByMod(method)) return true;
  var item = ItemOf(closure);
  var pawn = AccessTools.Field(closure.GetType(), "pawn")?.GetValue(closure) as Pawn;
  if (item == null || pawn == null || item.thingIDNumber <= 0) return true;
  ModSupport.Submit(DropKind, pawn.MapHeld, method.DeclaringType!.FullName + "|" + method.Name + "|" + pawn.thingIDNumber, target: item.thingIDNumber, z: count);
  return false;
 }

 static string? ApplyDrop(Intent c) {
  var p = c.Option.Split('|');
  if (p.Length != 3 || !int.TryParse(p[2], out int pawnId) || c.Z < 1) return "Invalid command";
  var method = SliderActions().FirstOrDefault(m => m.DeclaringType!.FullName == p[0] && m.Name == p[1]) as MethodInfo;
  if (method == null) return "Inventory Management has changed; this drop cannot be replayed";
  var item = EditAddress.FindThing(c.Target);
  var pawn = EditAddress.FindThing(pawnId) as Pawn;
  if (item == null || pawn == null || item.Destroyed || item.ParentHolder == null) return "The item is no longer there";
  if (c.Z > item.stackCount) return "The item is no longer there";
  try {
   var closure = Activator.CreateInstance(method.DeclaringType!, true);
   SetItem(closure, item);
   AccessTools.Field(method.DeclaringType, "pawn").SetValue(closure, pawn);
   method.Invoke(closure, new object[] { c.Z });
  } catch (Exception e) { return "Drop failed: " + (e is TargetInvocationException t ? t.InnerException?.Message : e.Message); }
  return null;
 }
}

[ForMod(QuickUnloadSupport.PackageId)]
[HarmonyPatch]
static class QuickUnloadLockPatch {
 static bool Prepare() => QuickUnloadSupport.Available && QuickUnloadSupport.LockEditors().Any();
 static IEnumerable<MethodBase> TargetMethods() => QuickUnloadSupport.LockEditors();
 static void Prefix(out int[][]? __state) => __state = QuickUnloadSupport.Watching() ? QuickUnloadSupport.Snapshot() : null;
 static void Postfix(int[][]? __state) { if (__state != null && MpApi.MpBridge.Capturing) QuickUnloadSupport.SendChanges(__state); }
}

[ForMod(QuickUnloadSupport.PackageId)]
[HarmonyPatch]
static class QuickUnloadSliderPatch {
 static bool Prepare() => QuickUnloadSupport.SliderActions().Any();
 static IEnumerable<MethodBase> TargetMethods() => QuickUnloadSupport.SliderActions();
 [HarmonyPriority(Priority.First)]
 static bool Prefix(object __instance, MethodBase __originalMethod, int __0) => QuickUnloadSupport.SendDrop(__instance, __originalMethod, __0);
}

/// <summary>Inside the shared simulation (a replayed drop) the mod's prefix is skipped and the game's drop runs.</summary>
[ForMod(QuickUnloadSupport.PackageId)]
[HarmonyPatch]
static class QuickUnloadDropPrefixPatch {
 static bool Prepare() => QuickUnloadSupport.DropPrefixes().Any();
 static IEnumerable<MethodBase> TargetMethods() => QuickUnloadSupport.DropPrefixes();
 [HarmonyPriority(Priority.First)]
 static bool Prefix(ref bool __result) {
  if (!Session.InSimulation && CallSync.Replaying == 0 && ModSupport.Replaying == 0) return true;
  __result = true;   // the patched game method runs as without the mod
  return false;
 }
}
}
