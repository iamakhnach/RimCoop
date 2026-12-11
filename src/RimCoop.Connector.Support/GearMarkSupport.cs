using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimCoop.Core;
using Verse;

namespace RimCoop {
/// <summary>
/// Marks that mods put on items in a pawn's gear tab, kept in a comp of the item that the mod creates on
/// first look (on one computer only), so the comp itself is never sent: the command carries thing ids and
/// every peer finds or creates the comp the way the mod does.
///  - Non uno Pinata: "strip this item" on a downed pawn or corpse. Every button (gear tab, RPG Style
///    Inventory menu, Awesome Inventory) calls the static NUPUtility.SetShouldStrip(value, comp, pawn,
///    holder), which also adds or removes the strip designation on the holder.
///  - Common Sense: "unload this item" in a colonist's inventory. The gear tab row and the RPG Style
///    Inventory menu write CompUnloadChecker.ShouldUnload directly while they are drawn or picked, so the
///    value is compared before and after: a change is undone here and sent as a command. A drop the mod
///    makes at the same time goes through ITab_Pawn_Gear.InterfaceDrop, which RimCoop synchronizes itself.
/// </summary>
internal static class GearMarkSupport {
 internal const string NonUnoPinata = "avilmask.NonUnoPinata";
 internal const string StripKind = "nup.strip";

 static readonly Type? stripChecker = AccessTools.TypeByName("NonUnoPinata.CompStripChecker");
 internal static readonly MethodInfo? SetShouldStrip = AccessTools.Method(AccessTools.TypeByName("NonUnoPinata.NUPUtility"), "SetShouldStrip");
 static readonly MethodInfo? getStripChecker = stripChecker == null ? null : AccessTools.Method(stripChecker, "GetChecker", new[] { typeof(Thing), typeof(bool) });

 internal const string CommonSense = "avilmask.CommonSense";
 internal const string UnloadKind = "commonsense.unload";

 internal static readonly Type? UnloadChecker = AccessTools.TypeByName("CommonSense.CompUnloadChecker");
 static readonly FieldInfo? shouldUnload = UnloadChecker == null ? null : AccessTools.Field(UnloadChecker, "ShouldUnload");
 static readonly MethodInfo? getUnloadChecker = UnloadChecker == null ? null : AccessTools.Method(UnloadChecker, "GetChecker", new[] { typeof(Thing), typeof(bool), typeof(bool) });

 internal static void Register() {
  if (ModSupport.Active(NonUnoPinata)) ModSupport.Register(StripKind, ApplyStrip);
  if (ModSupport.Active(CommonSense)) ModSupport.Register(UnloadKind, ApplyUnload);
 }

 // ---- Common Sense ----

 /// <summary>The places where the player changes the mark: the gear tab row and the two RPG Style Inventory menu options.</summary>
 internal static IEnumerable<MethodBase> UnloadEditors() {
  var row = AccessTools.Method(AccessTools.TypeByName("CommonSense.Utility"), "DrawThingRow");
  if (row != null) yield return row;
  var menu = AccessTools.TypeByName("CommonSense.RPGStyleInventory_PopupMenu_CommonSensePatch");
  if (menu == null) yield break;
  foreach (var closure in menu.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public))
   foreach (var m in closure.GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly))
    if (m.Name.Contains("<Postfix>") && m.GetMethodBody() != null) yield return m;
 }

 internal static ThingComp? UnloadCompOf(Thing? thing) =>
  UnloadChecker == null || !(thing is ThingWithComps t) || t.AllComps == null ? null : t.AllComps.FirstOrDefault(c => UnloadChecker.IsInstanceOfType(c));

 internal static bool ShouldUnload(ThingComp? comp) => comp != null && shouldUnload != null && (bool)shouldUnload.GetValue(comp);

 /// <summary>After the mod's code ran in the player's interface: a changed mark is undone and sent.</summary>
 internal static void SendUnloadIfChanged(ThingComp? comp, bool before) {
  if (comp == null || shouldUnload == null) return;
  bool now = ShouldUnload(comp);
  if (now == before || comp.parent == null || comp.parent.thingIDNumber <= 0) return;
  shouldUnload.SetValue(comp, before);
  ModSupport.Submit(UnloadKind, comp.parent.MapHeld, "", target: comp.parent.thingIDNumber, z: now ? 1 : 0);
 }

 static string? ApplyUnload(Intent c) {
  if (getUnloadChecker == null || shouldUnload == null) return "Common Sense has changed; this mark cannot be replayed";
  var item = EditAddress.FindThing(c.Target);
  if (item == null) return "The item is no longer there";
  try {
   // As the mod's gear tab does: the comp is made on first use, marked as carried in the inventory.
   var comp = getUnloadChecker.Invoke(null, new object[] { item, false, true });
   if (comp == null) return "The item is no longer there";
   shouldUnload.SetValue(comp, c.Z == 1);
  } catch (TargetInvocationException e) { return "Marking failed: " + (e.InnerException?.Message ?? e.Message); }
  return null;
 }

 // ---- Non uno Pinata ----

 /// <summary>The player's click: sent instead of run. <paramref name="comp"/> belongs to the item.</summary>
 internal static bool SendStrip(bool value, ThingComp? comp, Pawn? pawn, ThingWithComps? holder) {
  if (!MpApi.MpBridge.Capturing || MpApi.MpBridge.SyncedByMod(SetShouldStrip)) return true;   // Multiplayer Compatibility sends it
  var item = comp?.parent;
  if (item == null || pawn == null || holder == null || item.thingIDNumber <= 0) return true;
  ModSupport.Submit(StripKind, holder.MapHeld, pawn.thingIDNumber + "," + holder.thingIDNumber, target: item.thingIDNumber, z: value ? 1 : 0);
  return false;
 }

 static string? ApplyStrip(Intent c) {
  if (SetShouldStrip == null || getStripChecker == null) return "Non uno Pinata has changed; this mark cannot be replayed";
  var p = c.Option.Split(',');
  if (p.Length != 2 || !int.TryParse(p[0], out int pawnId) || !int.TryParse(p[1], out int holderId)) return "Invalid command";
  var item = EditAddress.FindThing(c.Target);
  var pawn = EditAddress.FindThing(pawnId) as Pawn;
  var holder = holderId == pawnId ? pawn : EditAddress.FindThing(holderId) as ThingWithComps;
  if (item == null || pawn == null || holder == null) return "The item is no longer there";
  // The mod adds the strip designation through Designator_Strip, whose map is Find.CurrentMap: the
  // holder's map on every peer, not the one each player looks at.
  var map = holder.MapHeld;
  if (map == null) return "The item is no longer there";
  try {
   return MapContext.Run<string?>(map, () => {
    var comp = getStripChecker.Invoke(null, new object[] { item, false });
    if (comp == null) return "The item is no longer there";
    SetShouldStrip.Invoke(null, new object[] { c.Z == 1, comp, pawn, holder });
    return null;
   });
  } catch (TargetInvocationException e) { return "Marking failed: " + (e.InnerException?.Message ?? e.Message); }
 }
}

[ForMod(GearMarkSupport.NonUnoPinata)]
[HarmonyPatch]
static class NonUnoPinataStripPatch {
 static bool Prepare() => GearMarkSupport.SetShouldStrip != null;
 static MethodBase TargetMethod() => GearMarkSupport.SetShouldStrip!;
 [HarmonyPriority(Priority.First)]
 // Positional: the parameter names belong to the mod.
 static bool Prefix(bool __0, ThingComp __1, Pawn __2, ThingWithComps __3) => GearMarkSupport.SendStrip(__0, __1, __2, __3);
}

/// <summary>Common Sense: the mark before the mod's code runs (gear tab row: the item is the fourth argument;
/// menu options: the comp is the closure's field "c").</summary>
[ForMod(GearMarkSupport.CommonSense)]
[HarmonyPatch]
static class CommonSenseUnloadPatch {
 static bool Prepare() => GearMarkSupport.UnloadChecker != null && GearMarkSupport.UnloadEditors().Any();
 static IEnumerable<MethodBase> TargetMethods() => GearMarkSupport.UnloadEditors();

 static ThingComp? Comp(object? instance, object?[] args) {
  if (instance != null) return AccessTools.Field(instance.GetType(), "c")?.GetValue(instance) as ThingComp;
  return args.Length > 3 ? GearMarkSupport.UnloadCompOf(args[3] as Thing) : null;
 }

 static Thing? Item(object? instance, object?[] args) =>
  instance != null ? (AccessTools.Field(instance.GetType(), "c")?.GetValue(instance) as ThingComp)?.parent : args.Length > 3 ? args[3] as Thing : null;

 static void Prefix(object __instance, object[] __args, out bool __state) {
  __state = MpApi.MpBridge.Capturing && GearMarkSupport.ShouldUnload(Comp(__instance, __args));
 }

 /// <summary>Multiplayer Compatibility watches the same field (and syncs the menu options): it sends the change.</summary>
 static bool ByMpCompat => MpApi.MpBridge.FieldSyncedByMod("CommonSense.CompUnloadChecker", "ShouldUnload");

 // The gear tab row may create the comp while it draws (its value then starts unmarked).
 static void Postfix(object __instance, object[] __args, bool __state) {
  if (!MpApi.MpBridge.Capturing || ByMpCompat) return;
  GearMarkSupport.SendUnloadIfChanged(GearMarkSupport.UnloadCompOf(Item(__instance, __args)), __state);
 }
}
}
