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
/// The attachments window of Combat Extended, which the mod does not synchronize itself: applying it to a carried
/// weapon wrote the new configuration and the job on one computer only, and the same went for the attachments chosen
/// for a weapon of a loadout.
/// </summary>
internal static class CombatExtendedWindows {
 static Type? T(string name) => AccessTools.TypeByName("CombatExtended." + name);

 internal static MethodInfo? Apply => T("Window_AttachmentsEditor") is Type t ? AccessTools.DeclaredMethod(t, "Apply") : null;

 /// <summary>What the loadout window does with the chosen attachments: the lambda that refills the slot's list.</summary>
 internal static MethodInfo? SlotApply {
  get {
   var link = T("AttachmentLink");
   var window = T("Dialog_ManageLoadouts");
   if (link == null || window == null) return null;
   var list = typeof(List<>).MakeGenericType(link);
   return window.GetNestedTypes(AccessTools.all).Concat(new[] { window }).SelectMany(AccessTools.GetDeclaredMethods)
    .FirstOrDefault(m => m.Name.Contains(">b__") && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == list);
  }
 }

 internal static void Register() {
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(CombatExtendedWindows), nameof(SendWeapon)));
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(CombatExtendedWindows), nameof(SendSlot)));
  if (Apply == null || SlotApply == null) Log.Warning("[RimCoop] Combat Extended has changed: its attachments window is not synchronized.");
 }

 static object? Get(object source, string name) => AccessTools.Field(source.GetType(), name) is FieldInfo f ? f.GetValue(source) : AccessTools.Property(source.GetType(), name)?.GetValue(source);
 static string Names(IEnumerable links) => string.Join(",", links.Cast<object>().Select(l => ((Def)Get(l, "attachment")!).defName));

 internal static bool CaptureWeapon(object window) {
  if (!MpApi.MpBridge.Capturing || Get(window, "weapon") is not Thing weapon) return true;
  var editor = Get(window, "editor")!;
  SendWeapon(weapon, Names((IEnumerable)Get(editor, "CurConfig")!));
  return false;
 }

 static void SendWeapon(Thing weapon, string names) {
  if (weapon == null) return;
  var chosen = names.Split(',');
  var links = (IEnumerable)Get(Get(weapon, "Platform")!, "attachmentLinks")!;
  var config = AccessTools.Field(weapon.GetType(), "TargetConfig");
  var property = AccessTools.Property(weapon.GetType(), "TargetConfig");
  var type = property?.PropertyType ?? config!.FieldType;
  var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(type.GetGenericArguments()[0]))!;
  foreach (var link in links) {
   var def = (Def)Get(link, "attachment")!;
   if (chosen.Contains(def.defName)) list.Add(def);
  }
  if (property != null) property.SetValue(weapon, list); else config!.SetValue(weapon, list);
  AccessTools.Method(weapon.GetType(), "UpdateConfiguration", Type.EmptyTypes).Invoke(weapon, null);
  if (Get(weapon, "Wielder") is not Pawn wielder) return;
  var find = AccessTools.Method(T("WorkGiver_ModifyWeapon"), "TryGetModifyWeaponJob");
  if (find.Invoke(null, new object[] { wielder, weapon }) is Job job) wielder.jobs.StartJob(job, JobCondition.InterruptOptional);
 }

 internal static bool CaptureSlot(object closure, IEnumerable? links) {
  if (!MpApi.MpBridge.Capturing || links == null) return true;
  var slot = closure.GetType().GetFields(AccessTools.all).Select(f => f.GetValue(closure)).FirstOrDefault(v => v != null && v.GetType() == T("LoadoutSlot"));
  if (slot == null) return true;
  SendSlot((IExposable)slot, Names(links));
  return false;
 }

 static void SendSlot(IExposable slot, string names) {
  if (slot == null) return;
  var list = (IList)Get(slot, "attachments")!;
  var chosen = names.Split(',');
  var links = (IEnumerable)Get(Get(slot, "weaponPlatformDef")!, "attachmentLinks")!;
  list.Clear();
  foreach (var link in links) {
   var def = (Def)Get(link, "attachment")!;
   if (chosen.Contains(def.defName)) list.Add(def);
  }
 }
}

[ForMod(CombatExtendedSupport.PackageId)]
[HarmonyPatch]
static class CombatExtendedAttachmentsPatch {
 static bool Prepare() => CombatExtendedWindows.Apply != null;
 static MethodBase TargetMethod() => CombatExtendedWindows.Apply!;
 static bool Prefix(object __instance) => CombatExtendedWindows.CaptureWeapon(__instance);
}

[ForMod(CombatExtendedSupport.PackageId)]
[HarmonyPatch]
static class CombatExtendedSlotAttachmentsPatch {
 static bool Prepare() => CombatExtendedWindows.SlotApply != null;
 static MethodBase TargetMethod() => CombatExtendedWindows.SlotApply!;
 static bool Prefix(object __instance, object __0) => CombatExtendedWindows.CaptureSlot(__instance, __0 as IEnumerable);
}
}
