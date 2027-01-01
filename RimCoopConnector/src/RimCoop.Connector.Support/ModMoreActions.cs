using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RimCoop {
/// <summary>
/// Five actions of mods that the sync catalogue lists but cannot carry (they need code, so they are not loaded from it):
///  - Vanilla Factions Expanded - Tribals: choosing a cornerstone;
///  - Vanilla Races Expanded - Androids: confirming the creation or modification of an android (the window's state is
///    sent and the window is built again on every computer);
///  - Vanilla Expanded Framework, Outposts: sending a pawn out of an outpost and equipping a pawn of an outpost
///    (an outpost's items and pawns are not on a map, so they are sent as numbers and looked up in the outpost).
/// </summary>
internal static class ModMoreActions {
 static Type? creationWindow, modificationWindow, gearTab, outpostType, leaveClosure;
 static FieldInfo? draggedItem, selectedGenes, nameField, iconField, creatorField, androidField;
 static WorldObject? forcedOutpost;

 static Type? Named(string name) => AccessTools.TypeByName(name);
 static HarmonyMethod Own(string name) => new HarmonyMethod(typeof(ModMoreActions), name);

 internal static void Register() {
  Try("Tribals", Tribals); Try("Androids", Androids); Try("Outposts", Outposts);
 }

 static void Try(string name, Action register) {
  try { register(); }
  catch (Exception e) { Log.Warning("[RimCoop] " + name + ": some actions are not synchronized and will desynchronize the game: " + e); }
 }

 // ---- Tribals ----

 static void Tribals() {
  var type = Named("VFETribals.GameComponent_Tribals"); if (type == null) return;
  MpApi.MpBridge.SyncMethod(AccessTools.Method(type, "AddCornerstone") ?? throw new MissingMethodException(type.FullName, "AddCornerstone"));
  Log.Message("[RimCoop] Co-op support for Tribals cornerstones enabled.");
 }

 // ---- Androids ----

 static void Androids() {
  creationWindow = Named("VREAndroids.Window_AndroidCreation"); modificationWindow = Named("VREAndroids.Window_AndroidModification");
  if (creationWindow == null || modificationWindow == null) return;
  var baseWindow = Named("VREAndroids.Window_CreateAndroidBase")!; var geneBase = typeof(GeneCreationDialogBase);
  selectedGenes = AccessTools.Field(baseWindow, "selectedGenes") ?? throw new MissingFieldException("selectedGenes");
  nameField = AccessTools.Field(geneBase, "xenotypeName") ?? throw new MissingFieldException("xenotypeName");
  iconField = AccessTools.Field(geneBase, "iconDef") ?? throw new MissingFieldException("iconDef");
  creatorField = AccessTools.Field(creationWindow, "creator") ?? throw new MissingFieldException("creator");
  androidField = AccessTools.Field(modificationWindow, "android") ?? throw new MissingFieldException("android");
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(ModMoreActions), nameof(AndroidAccept)));
  var harmony = new Harmony("stickeers.rimcoop.androids");
  foreach (var window in new[] { creationWindow, modificationWindow })
   harmony.Patch(AccessTools.DeclaredMethod(window, "AcceptInner") ?? throw new MissingMethodException(window.FullName, "AcceptInner"), prefix: Own(nameof(AcceptPrefix)));
  Log.Message("[RimCoop] Co-op support for the android windows enabled.");
 }

 static bool AcceptPrefix(object __instance) {
  if (!MpApi.MpBridge.Capturing) return true;
  var creation = __instance.GetType() == creationWindow;
  var station = (Thing)AccessTools.Field(__instance.GetType(), "station").GetValue(__instance)!;
  var pawn = (Pawn)(creation ? creatorField! : androidField!).GetValue(__instance)!;
  AndroidAccept(station, pawn, creation, new List<GeneDef>((List<GeneDef>)selectedGenes!.GetValue(__instance)!), (string)nameField!.GetValue(__instance)!, (XenotypeIconDef?)iconField!.GetValue(__instance));
  return false;
 }

 /// <summary>The window's decision, run on every computer on a window of its own that is never shown.</summary>
 static void AndroidAccept(Thing station, Pawn pawn, bool creation, List<GeneDef> genes, string name, XenotypeIconDef? icon) {
  var type = creation ? creationWindow! : modificationWindow!;
  var window = Activator.CreateInstance(type, station, pawn, null)!;
  var list = (List<GeneDef>)selectedGenes!.GetValue(window)!; list.Clear(); list.AddRange(genes);
  nameField!.SetValue(window, name); iconField!.SetValue(window, icon);
  AccessTools.Method(type, "OnGenesChanged")?.Invoke(window, null);
  MpApi.MpBridge.Executing++;
  try { AccessTools.Method(type, "AcceptInner").Invoke(window, null); }
  finally { MpApi.MpBridge.Executing--; }
 }

 // ---- Outposts ----

 static void Outposts() {
  gearTab = Named("Outposts.WITab_Outpost_Gear"); outpostType = Named("Outposts.Outpost");
  if (gearTab == null || outpostType == null) return;
  leaveClosure = outpostType.GetNestedTypes(AccessTools.all).Single(t => t.Name == "<>c__DisplayClass72_0");
  draggedItem = AccessTools.Field(gearTab, "draggedItem") ?? throw new MissingFieldException("draggedItem");
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(ModMoreActions), nameof(OutpostEquip)));
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(ModMoreActions), nameof(OutpostLeave)));
  var harmony = new Harmony("stickeers.rimcoop.outposts");
  harmony.Patch(AccessTools.Method(gearTab, "TryEquipDraggedItem_Equipment") ?? throw new MissingMethodException("TryEquipDraggedItem_Equipment"), prefix: Own(nameof(EquipPrefix)));
  harmony.Patch(AccessTools.PropertyGetter(gearTab, "SelOutpost") ?? throw new MissingMethodException("SelOutpost"), postfix: Own(nameof(SelectedOutpost)));
  harmony.Patch(leaveClosure.GetMethods(AccessTools.all).Single(m => m.Name == "<GetGizmos>b__4"), prefix: Own(nameof(LeavePrefix)));
  Log.Message("[RimCoop] Co-op support for outpost gear and leaving enabled.");
 }

 static List<Pawn> Occupants(WorldObject outpost) => (List<Pawn>)AccessTools.Field(outpostType, "occupants").GetValue(outpost)!;
 static List<Thing> Items(WorldObject outpost) => (List<Thing>)AccessTools.Field(outpostType, "containedItems").GetValue(outpost)!;

 static void SelectedOutpost(ref object? __result) { if (forcedOutpost != null) __result = forcedOutpost; }

 static bool EquipPrefix(object __instance, Pawn __0, ThingWithComps __1) {
  if (!MpApi.MpBridge.Capturing) return true;
  var outpost = Find.WorldSelector.SingleSelectedObject;
  draggedItem!.SetValue(__instance, null);
  if (outpost != null && outpostType!.IsInstanceOfType(outpost)) OutpostEquip(outpost, __0.thingIDNumber, __1.thingIDNumber);
  return false;
 }

 static void OutpostEquip(WorldObject outpost, int pawnId, int itemId) {
  var pawn = Occupants(outpost).FirstOrDefault(p => p.thingIDNumber == pawnId);
  var item = Items(outpost).FirstOrDefault(t => t.thingIDNumber == itemId) as ThingWithComps ?? Occupants(outpost).SelectMany(p => p.equipment?.AllEquipmentListForReading ?? new List<ThingWithComps>()).FirstOrDefault(t => t.thingIDNumber == itemId);
  if (pawn == null || item == null) return;
  var tab = Activator.CreateInstance(gearTab!)!;
  draggedItem!.SetValue(tab, item); forcedOutpost = outpost;
  MpApi.MpBridge.Executing++;
  try { AccessTools.Method(gearTab, "TryEquipDraggedItem_Equipment").Invoke(tab, new object[] { pawn, item }); }
  finally { MpApi.MpBridge.Executing--; forcedOutpost = null; }
 }

 static bool LeavePrefix(object __instance) {
  if (!MpApi.MpBridge.Capturing) return true;
  var outpost = (WorldObject)AccessTools.Field(leaveClosure, "<>4__this").GetValue(__instance)!;
  var pawn = (Pawn)AccessTools.Field(leaveClosure, "p").GetValue(__instance)!;
  OutpostLeave(outpost, pawn.thingIDNumber);
  return false;
 }

 static void OutpostLeave(WorldObject outpost, int pawnId) {
  var pawn = Occupants(outpost).FirstOrDefault(p => p.thingIDNumber == pawnId);
  if (pawn == null) return;
  var closure = Activator.CreateInstance(leaveClosure!)!;
  AccessTools.Field(leaveClosure, "<>4__this").SetValue(closure, outpost); AccessTools.Field(leaveClosure, "p").SetValue(closure, pawn);
  MpApi.MpBridge.Executing++;
  try { leaveClosure!.GetMethods(AccessTools.all).Single(m => m.Name == "<GetGizmos>b__4").Invoke(closure, null); }
  finally { MpApi.MpBridge.Executing--; }
 }
}
}
