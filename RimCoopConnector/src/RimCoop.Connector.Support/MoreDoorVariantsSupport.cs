using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>
/// [DG] More Door Variants: the access window of the spaceship door edits an object inside the door, which the
/// generic window watch cannot send. The window's changes are sent as commands instead.
/// </summary>
internal static class MoreDoorVariantsSupport {
 internal const string PackageId = "local.moredoorvariants";

 static Type? window;
 static FieldInfo? doorField, denied;
 static PropertyInfo? accessOf;
 static MethodInfo? notify, setColonist;
 static FieldInfo[] flags = new FieldInfo[0];
 static bool drawing;

 internal static void Register() {
  window = AccessTools.TypeByName("MoreDoorVariants.Dialog_SpaceshipDoorAccess");
  var door = AccessTools.TypeByName("MoreDoorVariants.Building_SpaceshipBulwarkDoor");
  var access = AccessTools.TypeByName("MoreDoorVariants.SpaceshipDoorAccess");
  if (window != null) doorField = AccessTools.Field(window, "door");
  if (door != null) { accessOf = AccessTools.Property(door, "Access"); notify = AccessTools.Method(door, "NotifyAccessChanged"); }
  if (access != null) {
   denied = AccessTools.Field(access, "deniedColonists"); setColonist = AccessTools.Method(access, "SetColonistAllowed");
   flags = new[] { "AllowVisitors", "AllowPrisoners", "AllowSlaves", "AllowAnimals", "AllowMechanoids" }.Select(n => AccessTools.Field(access, n)).ToArray();
  }
  if (window == null || doorField == null || accessOf == null || notify == null || denied == null || setColonist == null || flags.Any(f => f == null)) {
   Log.Warning("[RimCoop] More Door Variants has changed: the spaceship door access window is not synchronized."); return;
  }
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(MoreDoorVariantsSupport), nameof(SetFlag)));
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(MoreDoorVariantsSupport), nameof(SetColonist)));
  // The colour of the vacuum barrier: set by the mod's picker window and by the "paste colour" button.
  if (AccessTools.Method(door, "SetBarrierColor") is { } paint) MpApi.MpBridge.SyncMethod(paint);
  else Log.Warning("[RimCoop] More Door Variants has changed: the barrier colour is not synchronized.");
  ModWindowWatch.LeaveAlone(window);
  var harmony = new Harmony("rimcoop.moredoorvariants");
  harmony.Patch(AccessTools.Method(window, "DoWindowContents"), new HarmonyMethod(typeof(MoreDoorVariantsSupport), nameof(Before)), null, null, new HarmonyMethod(typeof(MoreDoorVariantsSupport), nameof(After)));
  harmony.Patch(notify, new HarmonyMethod(typeof(MoreDoorVariantsSupport), nameof(Notify)));
  Log.Message("[RimCoop] Co-op support for More Door Variants enabled.");
 }

 sealed class Before_ { public Thing Door = null!; public object Access = null!; public bool[] Flags = null!; public List<Pawn> Denied = null!; }

 static void Before(object __instance, out object? __state) {
  __state = null;
  if (!MpApi.MpBridge.Capturing || doorField!.GetValue(__instance) is not Thing door || !door.Spawned) return;
  var access = accessOf!.GetValue(door)!;
  __state = new Before_ { Door = door, Access = access, Flags = flags.Select(f => (bool)f.GetValue(access)).ToArray(), Denied = ((List<Pawn>)denied!.GetValue(access)).ToList() };
  drawing = true;
 }

 /// <summary>What the window changed is put back and sent, so every computer changes it at the same tick.</summary>
 static void After(object? __state) {
  drawing = false;
  if (__state is not Before_ before) return;
  for (int i = 0; i < flags.Length; i++) {
   var now = (bool)flags[i].GetValue(before.Access);
   if (now == before.Flags[i]) continue;
   flags[i].SetValue(before.Access, before.Flags[i]);
   SetFlag(before.Door, i, now);
  }
  var list = (List<Pawn>)denied!.GetValue(before.Access);
  var allowed = before.Denied.Except(list).ToList();
  var refused = list.Except(before.Denied).ToList();
  if (allowed.Count == 0 && refused.Count == 0) return;
  list.Clear(); list.AddRange(before.Denied);
  foreach (var p in allowed) SetColonist(before.Door, p, true);
  foreach (var p in refused) SetColonist(before.Door, p, false);
 }

 // The window tells the door right after it changes it; the command does that on every computer.
 static bool Notify() => !drawing;

 static void SetFlag(Thing door, int flag, bool value) {
  if (flag < 0 || flag >= flags.Length) return;
  flags[flag].SetValue(accessOf!.GetValue(door), value);
  notify!.Invoke(door, null);
 }

 static void SetColonist(Thing door, Pawn pawn, bool allowed) {
  setColonist!.Invoke(accessOf!.GetValue(door), new object[] { pawn, allowed });
  notify!.Invoke(door, null);
 }
}
}
