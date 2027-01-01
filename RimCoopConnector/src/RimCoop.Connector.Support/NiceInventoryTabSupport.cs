using RimWorld;
using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>
/// Nice Inventory Tab replaces the gear tab. Every action in it — wear, take off to the inventory, drop,
/// equip a weapon from the inventory or put it away, order a piece of apparel at a workbench — calls one of
/// the static NiceInventoryTab.CommandUtility.Command* methods with pawns, things and defs. Those methods
/// are synchronized whole (<see cref="MpApi.MpBridge.SyncMethod"/>): the player's call is sent, every peer
/// runs it at the same tick, and the jobs, drops and bills it makes are the same everywhere.
/// </summary>
internal static class NiceInventoryTabSupport {
 internal const string PackageId = "Andromeda.NiceInventoryTab";

 internal static void Register() {
  var type = AccessTools.TypeByName("NiceInventoryTab.CommandUtility");
  if (type == null) { Log.Warning("[RimCoop] Nice Inventory Tab: CommandUtility not found; its actions are not synchronized."); return; }
  int n = 0;
  foreach (var m in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly)
   .Where(m => m.Name.StartsWith("Command", StringComparison.Ordinal) && m.ReturnType == typeof(void) && m.GetMethodBody() != null)) {
   // Inventory Management puts its "drop some" slider in front of CommandDrop (Shift): the slider opens
   // locally and its confirmation is synchronized by QuickUnloadSupport.
   Func<object?[], bool>? local = m.Name == "CommandDrop" ? args => args.Length > 1 && args[1] is Thing t && QuickUnloadSupport.SliderWouldOpen(t) : null;
   MpApi.MpBridge.SyncMethod(m, local); n++;
  }
  try { OptimizeDialog(); n += 2; }
  catch (Exception e) { Log.Warning("[RimCoop] Nice Inventory Tab: the equipment picker's Wear button is not synchronized and will desynchronize the game: " + e); }
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(NiceInventoryTabSupport), nameof(SetForced)));
  Log.Message("[RimCoop] Co-op support for Nice Inventory Tab enabled (" + n + " actions).");
 }

 // ---- "forced" apparel ----
 // The tab lifts the "forced" mark of a worn piece by writing it from its own window; what a colonist changes into on
 // their own depends on the mark.

 internal static void SetForced(Pawn pawn, int apparelId, bool forced) {
  var apparel = pawn.apparel?.WornApparel.FirstOrDefault(a => a.thingIDNumber == apparelId);
  if (apparel != null) pawn.outfits?.forcedHandler.SetForced(apparel, forced);
 }

 // ---- the equipment picker window ----------------------------------------------------------
 // Its Wear button starts the jobs itself (Pawn_JobTracker.StartJob), not through CommandUtility and not as
 // ordered jobs, so nothing else sees them. Each piece is sent as one command and runs the mod's own method.

 static Type? dialog;
 static FieldInfo? dialogPawn;
 static MethodInfo? wear, drop;

 static void OptimizeDialog() {
  dialog = AccessTools.TypeByName("NiceInventoryTab.Dialog_OptimizeEquipment") ?? throw new TypeLoadException("Dialog_OptimizeEquipment not found");
  dialogPawn = AccessTools.Field(dialog, "pawn") ?? throw new MissingFieldException(dialog.FullName, "pawn");
  wear = AccessTools.Method(dialog, "CommandWear", new[] { typeof(Thing) }) ?? throw new MissingMethodException(dialog.FullName, "CommandWear");
  drop = AccessTools.Method(dialog, "CommandDrop", new[] { typeof(Thing) }) ?? throw new MissingMethodException(dialog.FullName, "CommandDrop");
  var harmony = new Harmony("stickeers.rimcoop.niceinventorytab");
  harmony.Patch(wear, prefix: new HarmonyMethod(typeof(NiceInventoryTabSupport), nameof(WearPrefix)));
  harmony.Patch(drop, prefix: new HarmonyMethod(typeof(NiceInventoryTabSupport), nameof(DropPrefix)));
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(NiceInventoryTabSupport), nameof(PickerOrder)));
 }

 static bool WearPrefix(object __instance, Thing app) => Send(__instance, app, takeOff: false);
 static bool DropPrefix(object __instance, Thing app) => Send(__instance, app, takeOff: true);

 static bool Send(object window, Thing app, bool takeOff) {
  if (!ColonyInput.Capture) return true;
  if (dialogPawn!.GetValue(window) is Pawn pawn) PickerOrder(pawn, app, takeOff);
  return false;
 }

 static void PickerOrder(Pawn pawn, Thing app, bool takeOff) {
  if (pawn?.jobs == null || app == null || app.Destroyed) return;
  // The method only reads the window's pawn; a window is not opened for it.
  var window = System.Runtime.Serialization.FormatterServices.GetUninitializedObject(dialog!);
  dialogPawn!.SetValue(window, pawn);
  (takeOff ? drop! : wear!).Invoke(window, new object[] { app });
 }
}

[ForMod(NiceInventoryTabSupport.PackageId)]
[HarmonyPatch(typeof(OutfitForcedHandler), nameof(OutfitForcedHandler.SetForced))]
static class NiceInventoryForcedPatch {
 static bool Prefix(OutfitForcedHandler __instance, Apparel __0, bool __1) {
  if (!MpApi.MpBridge.Capturing || !(__0.ParentHolder is Pawn_ApparelTracker worn) || worn.pawn.outfits?.forcedHandler != __instance) return true;
  if (__instance.IsForced(__0) != __1) NiceInventoryTabSupport.SetForced(worn.pawn, __0.thingIDNumber, __1);
  return false;
 }
}
}
