using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace RimCoop {
/// <summary>
/// Dubs Mint Menus: its own screens change the game directly where the game's screens go through calls or tabs that
/// RimCoop already follows.
///  - The bill menu shows every bill of the colony: pause, counts and the repeat mode are recorded around each row
///    like in the bills tab.
///  - The gear window drops an item from the inventory, cancels a wear or equip job and takes a job out of the queue.
///  - Its picker writes how much of a medicine or drug a colonist carries straight into the entry.
/// </summary>
internal static class DubsMintMenusScreens {
 internal static MethodInfo? Method(string type, string name) => AccessTools.TypeByName("DubsMintMenus." + type) is System.Type t ? AccessTools.DeclaredMethod(t, name) : null;

 internal static MethodInfo? BillRow => Method("MainTabWindow_MintBillMenu", "DoInterface");
 internal static MethodInfo? GearDrop => Method("MintPawns_Gear", "InterfaceDrop");
 internal static MethodInfo? Picker => Method("MintPawns_StockPicker", "DoWindowContents");
 internal static FieldInfo? PickerEntry => Picker == null ? null : AccessTools.Field(Picker.DeclaringType, "reffy");
 internal static IEnumerable<MethodBase> GearRows() {
  var type = AccessTools.TypeByName("DubsMintMenus.MintPawns_Gear");
  return type == null ? Enumerable.Empty<MethodBase>() : AccessTools.GetDeclaredMethods(type).Where(m => m.Name == "DoPawnRow" && m.GetParameters().Length == 2);
 }

 internal static void Register() {
  foreach (var name in new[] { nameof(DropCarried), nameof(CancelCurrent), nameof(CancelQueued), nameof(SetStock) })
   MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(DubsMintMenusScreens), name));
 }

 internal static void DropCarried(Pawn pawn, int thingId) {
  var thing = pawn.inventory?.innerContainer.FirstOrDefault(t => t.thingIDNumber == thingId);
  if (thing != null && pawn.MapHeld != null) pawn.inventory!.innerContainer.TryDrop(thing, pawn.PositionHeld, pawn.MapHeld, ThingPlaceMode.Near, out _);
 }

 internal static void CancelCurrent(Pawn pawn, int jobId, int condition) {
  if (pawn.CurJob?.loadID == jobId) pawn.jobs.EndCurrentJob((JobCondition)condition);
 }

 internal static void CancelQueued(Pawn pawn, int jobId) {
  var job = pawn.jobs?.jobQueue.FirstOrDefault(q => q.job.loadID == jobId)?.job;
  if (job != null) pawn.jobs!.jobQueue.Extract(job)?.Cleanup(pawn, true);
 }

 internal static void SetStock(Pawn pawn, InventoryStockGroupDef group, ThingDef thing, int count) {
  var entry = pawn.inventoryStock?.GetCurrentEntryFor(group);
  if (entry == null) return;
  entry.thingDef = thing;
  entry.count = count;
 }

 // ---- what replaces the gear window's two direct calls ----

 static readonly AccessTools.FieldRef<Pawn_JobTracker, Pawn> tracked = AccessTools.FieldRefAccess<Pawn_JobTracker, Pawn>("pawn");

 internal static IEnumerable<CodeInstruction> Redirect(IEnumerable<CodeInstruction> instructions) {
  var end = AccessTools.Method(typeof(Pawn_JobTracker), nameof(Pawn_JobTracker.EndCurrentJob));
  var extract = AccessTools.Method(typeof(JobQueue), nameof(JobQueue.Extract), new[] { typeof(Job) });
  foreach (var i in instructions) {
   if (i.Calls(end)) { i.opcode = OpCodes.Call; i.operand = AccessTools.Method(typeof(DubsMintMenusScreens), nameof(End)); }
   else if (i.Calls(extract)) { i.opcode = OpCodes.Call; i.operand = AccessTools.Method(typeof(DubsMintMenusScreens), nameof(Extract)); }
   yield return i;
  }
 }

 static void End(Pawn_JobTracker jobs, JobCondition condition, bool startNewJob, bool canReturnToPool) {
  var pawn = tracked(jobs);
  if (MpApi.MpBridge.Capturing && pawn.CurJob != null) CancelCurrent(pawn, pawn.CurJob.loadID, (int)condition);
  else jobs.EndCurrentJob(condition, startNewJob, canReturnToPool);
 }

 static QueuedJob? Extract(JobQueue queue, Job job) {
  if (MpApi.MpBridge.Capturing) {
   var pawn = PawnsFinder.AllMaps_Spawned.FirstOrDefault(p => p.jobs?.jobQueue == queue);
   if (pawn != null) { CancelQueued(pawn, job.loadID); return null; }
  }
  return queue.Extract(job);
 }
}

[ForMod(DubsMintMenusSupport.PackageId)]
[HarmonyPatch]
static class DubsMintBillRowPatch {
 static bool Prepare() => DubsMintMenusScreens.BillRow != null;
 static MethodBase TargetMethod() => DubsMintMenusScreens.BillRow!;
 static void Prefix(Bill __0, out EditWatch.Scope? __state) => __state = EditWatch.Begin(__0);
 static void Finalizer(EditWatch.Scope? __state) => EditWatch.End(__state);
}

[ForMod(DubsMintMenusSupport.PackageId)]
[HarmonyPatch]
static class DubsMintGearDropPatch {
 static bool Prepare() => DubsMintMenusScreens.GearDrop != null;
 static MethodBase TargetMethod() => DubsMintMenusScreens.GearDrop!;
 // Worn and held things are dropped by an order, which RimCoop sends already.
 static bool Prefix(Thing __0) {
  if (!MpApi.MpBridge.Capturing || !(__0.ParentHolder is Pawn_InventoryTracker inventory) || __0.def.destroyOnDrop) return true;
  DubsMintMenusScreens.DropCarried(inventory.pawn, __0.thingIDNumber);
  return false;
 }
}

[ForMod(DubsMintMenusSupport.PackageId)]
[HarmonyPatch]
static class DubsMintGearJobsPatch {
 static bool Prepare() => DubsMintMenusScreens.GearRows().Any();
 static IEnumerable<MethodBase> TargetMethods() => DubsMintMenusScreens.GearRows();
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) => DubsMintMenusScreens.Redirect(instructions);
}

[ForMod(DubsMintMenusSupport.PackageId)]
[HarmonyPatch]
static class DubsMintStockPickerPatch {
 static bool Prepare() => DubsMintMenusScreens.PickerEntry != null;
 static MethodBase TargetMethod() => DubsMintMenusScreens.Picker!;
 static void Prefix(object __instance, out (ThingDef? thing, int count) __state) {
  var entry = DubsMintMenusScreens.PickerEntry!.GetValue(__instance) as InventoryStockEntry;
  __state = (entry?.thingDef, entry?.count ?? 0);
 }
 static void Postfix(object __instance, (ThingDef? thing, int count) __state) {
  if (!MpApi.MpBridge.Capturing || !(DubsMintMenusScreens.PickerEntry!.GetValue(__instance) is InventoryStockEntry entry) || __state.thing == null) return;
  var thing = entry.thingDef; int count = entry.count;
  if (thing == __state.thing && count == __state.count) return;
  entry.thingDef = __state.thing; entry.count = __state.count;
  foreach (var pawn in PawnsFinder.AllMaps_Spawned) {
   var pair = pawn.inventoryStock?.stockEntries.FirstOrDefault(p => p.Value == entry);
   if (pair?.Key is InventoryStockGroupDef group) { DubsMintMenusScreens.SetStock(pawn, group, thing, count); return; }
  }
 }
}
}
