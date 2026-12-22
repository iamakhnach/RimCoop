using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// RPG Style Inventory with Combat Extended: the menu of an item in the gear tab puts a weapon away, draws one from
/// the inventory and marks apparel "forced" by changing the pawn directly, so it happened on one computer only.
/// The three calls in the menu's actions are replaced by ones that are sent.
/// </summary>
internal static class RpgInventoryCeSupport {
 internal const string PackageId = "Sandy.RPGStyleInventory.avilmask.Revamped";

 static MethodInfo? SwitchWeapon => AccessTools.Method("CEPatches.CEAccess:trySwitchToWeapon");
 static readonly MethodInfo putAway = AccessTools.Method(typeof(Pawn_EquipmentTracker), nameof(Pawn_EquipmentTracker.TryTransferEquipmentToContainer));
 static readonly MethodInfo add = AccessTools.Method(typeof(List<Apparel>), nameof(List<Apparel>.Add));
 static readonly MethodInfo remove = AccessTools.Method(typeof(List<Apparel>), nameof(List<Apparel>.Remove));

 internal static IEnumerable<MethodBase> MenuActions() {
  var root = AccessTools.TypeByName("CEPatches.RPG_CEPatch");
  if (root == null) yield break;
  var switchWeapon = SwitchWeapon;
  var types = new List<Type> { root };
  for (int i = 0; i < types.Count; i++) types.AddRange(types[i].GetNestedTypes(AccessTools.all));
  foreach (var type in types)
   foreach (var m in type.GetMethods(AccessTools.allDeclared))
    // Only the actions of the menu (compiler-made methods): the mod's other code runs the same on every computer.
    if (m.Name.Contains("<") && m.GetMethodBody() != null && PatchProcessor.ReadMethodBody(m).Any(i => i.Value is MethodInfo called && (called == putAway || called == add || called == remove || called == switchWeapon))) yield return m;
 }

 internal static void Register() {
  if (!MenuActions().Any()) return;
  foreach (var name in new[] { nameof(PutAway), nameof(Draw), nameof(SetForced) })
   MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(RpgInventoryCeSupport), name));
  Log.Message("[RimCoop] Co-op support for RPG Style Inventory with Combat Extended enabled.");
 }

 static Thing? Held(Pawn pawn, int id) =>
  pawn.equipment?.AllEquipmentListForReading.Cast<Thing>().Concat(pawn.inventory.innerContainer).FirstOrDefault(t => t.thingIDNumber == id);

 internal static void PutAway(Pawn pawn, int id) {
  if (Held(pawn, id) is ThingWithComps weapon && pawn.equipment.AllEquipmentListForReading.Contains(weapon))
   pawn.equipment.TryTransferEquipmentToContainer(weapon, pawn.inventory.innerContainer);
 }

 internal static void Draw(Pawn pawn, int id) {
  var inventory = pawn.AllComps.FirstOrDefault(c => c.GetType().FullName == "CombatExtended.CompInventory");
  if (inventory != null && Held(pawn, id) is ThingWithComps weapon) SwitchWeapon!.Invoke(null, new object[] { inventory, weapon });
 }

 internal static void SetForced(Pawn pawn, int apparelId, bool forced) {
  var apparel = pawn.apparel?.WornApparel.FirstOrDefault(a => a.thingIDNumber == apparelId);
  if (apparel != null) pawn.outfits?.forcedHandler.SetForced(apparel, forced);
 }

 internal static IEnumerable<CodeInstruction> Redirect(IEnumerable<CodeInstruction> instructions) {
  var switchWeapon = SwitchWeapon;
  foreach (var i in instructions) {
   string? with = i.operand is MethodInfo called ? called == putAway ? nameof(OnPutAway) : called == switchWeapon ? nameof(OnDraw) : called == add ? nameof(OnAdd) : called == remove ? nameof(OnRemove) : null : null;
   if (with != null) { i.opcode = OpCodes.Call; i.operand = AccessTools.Method(typeof(RpgInventoryCeSupport), with); }
   yield return i;
  }
 }

 static bool OnPutAway(Pawn_EquipmentTracker tracker, ThingWithComps weapon, ThingOwner container) {
  if (!MpApi.MpBridge.Capturing) return tracker.TryTransferEquipmentToContainer(weapon, container);
  PutAway(tracker.pawn, weapon.thingIDNumber);
  return true;
 }

 static void OnDraw(object inventory, ThingWithComps weapon) {
  if (!MpApi.MpBridge.Capturing) SwitchWeapon!.Invoke(null, new[] { inventory, weapon });
  else Draw((Pawn)((ThingComp)inventory).parent, weapon.thingIDNumber);
 }

 static Pawn? Wearer(List<Apparel> forced, Apparel apparel) =>
  apparel.ParentHolder is Pawn_ApparelTracker worn && worn.pawn.outfits?.forcedHandler.ForcedApparel == forced ? worn.pawn : null;

 static void OnAdd(List<Apparel> list, Apparel apparel) {
  if (MpApi.MpBridge.Capturing && Wearer(list, apparel) is Pawn pawn) SetForced(pawn, apparel.thingIDNumber, true);
  else list.Add(apparel);
 }

 static bool OnRemove(List<Apparel> list, Apparel apparel) {
  if (!(MpApi.MpBridge.Capturing && Wearer(list, apparel) is Pawn pawn)) return list.Remove(apparel);
  SetForced(pawn, apparel.thingIDNumber, false);
  return true;
 }
}

[ForMod(RpgInventoryCeSupport.PackageId)]
[HarmonyPatch]
static class RpgInventoryCeMenuPatch {
 static bool Prepare() => RpgInventoryCeSupport.MenuActions().Any();
 static IEnumerable<MethodBase> TargetMethods() => RpgInventoryCeSupport.MenuActions();
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) => RpgInventoryCeSupport.Redirect(instructions);
}
}
