using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RimCoop {
/// <summary>
/// Fortified Features Framework, what its own Multiplayer API calls and RimCoop's buttons do not reach:
///  - dropping a thing from the contents tab of its containers;
///  - its relocation tool (made by a button for one building, so it cannot be named as a designator);
///  - a group flight of several pawns (the cursor opens after the button's press);
///  - the preview pawn of the paint window;
///  - random parts of its structures, chosen once per game launch and then reused.
/// </summary>
internal static class FortifiedSyncC {
 static FieldInfo? relocated, facing, members;
 static MethodInfo? setOrder, launch, flightComp;
 static Type? relocateTool, flightGroup;

 internal static void Register() {
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(FortifiedSyncC), nameof(DropFromContents)));

  relocateTool = AccessTools.TypeByName("Fortified.Designator_Relocate");
  relocated = relocateTool == null ? null : AccessTools.Field(relocateTool, "comp");
  facing = AccessTools.Field(typeof(Designator_Place), "placingRot");
  setOrder = AccessTools.TypeByName("Fortified.CompRelocatable") is Type relocatable ? AccessTools.Method(relocatable, "SetOrder") : null;
  if (relocated != null && facing != null && setOrder != null) {
   MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(FortifiedSyncC), nameof(Relocate)));
   DesignatorHooks.All.Add(RelocateHook);
  } else Log.Warning("[RimCoop] Fortified Features Framework has changed: relocation is not synchronized.");

  flightGroup = AccessTools.TypeByName("Fortified.WorldFlightGroup");
  members = flightGroup == null ? null : AccessTools.Field(flightGroup, "members");
  launch = flightGroup == null ? null : AccessTools.Method(flightGroup, "Launch");
  flightComp = flightGroup == null ? null : AccessTools.Method(flightGroup, "FlightCompOfDef");
  if (members != null && launch != null && flightComp != null) MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(FortifiedSyncC), nameof(LaunchGroup)));
  else Log.Warning("[RimCoop] Fortified Features Framework has changed: group flights are not synchronized.");
 }

 // ---- contents tab ----

 /// <summary>Takes the place of ThingOwner.TryDrop in the tab's drop button.</summary>
 internal static bool DropButton(ThingOwner owner, Thing thing, IntVec3 cell, Map map, ThingPlaceMode mode, int count, out Thing? result, Action<Thing, int>? placed, Predicate<IntVec3>? validator) {
  result = null;
  if (MpApi.MpBridge.Capturing && owner.Owner is Thing holder) { DropFromContents(holder, thing.thingIDNumber); return false; }
  return owner.TryDrop(thing, cell, map, mode, count, out result, placed, validator);
 }

 static void DropFromContents(Thing holder, int id) {
  if (holder is not IThingHolder contents || !holder.Spawned) return;
  var owner = contents.GetDirectlyHeldThings();
  var thing = owner?.FirstOrDefault(t => t.thingIDNumber == id);
  if (thing == null) return;
  if (!GenAdj.OccupiedRect(holder).AdjacentCells.Where(c => c.InBounds(holder.Map) && c.Walkable(holder.Map)).TryRandomElement(out var cell)) cell = holder.Position;
  if (owner!.TryDrop(thing, cell, holder.Map, ThingPlaceMode.Near, thing.stackCount, out var dropped) && dropped.TryGetComp(out CompForbiddable forbiddable)) forbiddable.Forbidden = false;
 }

 // ---- relocation ----

 static DesignatorHook RelocateHook(Designator tool, string method, object[] args) {
  if (tool.GetType() != relocateTool || method != "DesignateSingleCell") return DesignatorHook.None;
  if (relocated!.GetValue(tool) is ThingComp comp) Relocate(comp.parent, (IntVec3)args[0], (Rot4)facing!.GetValue(tool)!);
  Find.DesignatorManager.Deselect();
  return DesignatorHook.Handled;
 }

 static void Relocate(Thing building, IntVec3 cell, Rot4 rot) {
  if (building is not ThingWithComps thing || !thing.Spawned) return;
  var comp = thing.AllComps.FirstOrDefault(c => setOrder!.DeclaringType!.IsInstanceOfType(c));
  if (comp != null) setOrder!.Invoke(comp, new object[] { cell, rot });
 }

 // ---- group flight ----

 internal static bool CaptureLaunch(object group, PlanetTile tile, TransportersArrivalAction action) {
  if (!MpApi.MpBridge.Capturing || members?.GetValue(group) is not IList list || list.Count == 0) return true;
  var comps = list.OfType<ThingComp>().ToList();
  var pawns = comps.Select(c => AccessTools.Property(c.GetType(), "Holder")?.GetValue(c) as Pawn).OfType<Pawn>().ToList();
  if (pawns.Count != comps.Count) return true;
  LaunchGroup(pawns, comps[0].parent.def, tile.tileId, tile.Layer?.LayerID ?? 0, action);
  return false;
 }

 static void LaunchGroup(List<Pawn> pawns, ThingDef gear, int tile, int layer, TransportersArrivalAction action) {
  var comps = (IList)Activator.CreateInstance(members!.FieldType)!;
  foreach (var pawn in pawns)
   if (pawn != null && flightComp!.Invoke(null, new object[] { pawn, gear }) is object comp) comps.Add(comp);
  if (comps.Count == 0 || comps.Count != pawns.Count) return;
  launch!.Invoke(Activator.CreateInstance(flightGroup!, comps), new object[] { new PlanetTile(tile, layer), action });
 }
}

[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedContentsDropPatch {
 static MethodBase? Target => AccessTools.TypeByName("Fortified.ITab_Contents") is Type t ? AccessTools.DeclaredMethod(t, "DoRow") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;

 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
  foreach (var i in instructions) {
   if (i.operand is MethodInfo { Name: nameof(ThingOwner.TryDrop) } m && m.DeclaringType == typeof(ThingOwner) && m.GetParameters().Length == 8 && m.GetParameters()[4].ParameterType == typeof(int)) {
    i.opcode = System.Reflection.Emit.OpCodes.Call;
    i.operand = AccessTools.Method(typeof(FortifiedSyncC), nameof(FortifiedSyncC.DropButton));
   }
   yield return i;
  }
 }
}

[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedGroupFlightPatch {
 static MethodBase? Target => AccessTools.TypeByName("Fortified.WorldFlightGroup") is Type t ? AccessTools.DeclaredMethod(t, "Launch") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix(object __instance, PlanetTile __0, TransportersArrivalAction __1) => FortifiedSyncC.CaptureLaunch(__instance, __0, __1);
}

/// <summary>
/// The paint window makes a copy of the pawn to show the colours on. The game could hand it a colonist's
/// relative or a pawn of the world, on the computer of the player who opened the window only: in co-op the
/// copy is always a new pawn with no relatives, and its random draws are given back.
/// </summary>
[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedPaintPreviewPatch {
 internal static bool Building;
 static MethodBase? Target => AccessTools.TypeByName("Fortified.Dialog_PaintConfig") is Type t ? AccessTools.GetDeclaredConstructors(t, false).FirstOrDefault() : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;

 static void Prefix(out bool __state) {
  __state = MpApi.MpBridge.Capturing;
  if (!__state) return;
  Building = true;
  Rand.PushState();
 }

 static void Finalizer(bool __state) {
  if (!__state) return;
  Building = false;
  Rand.PopState();
 }
}

[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch(typeof(PawnGenerator), nameof(PawnGenerator.GeneratePawn), new[] { typeof(PawnGenerationRequest) })]
static class FortifiedPreviewPawnPatch {
 static void Prefix(ref PawnGenerationRequest request) {
  if (!FortifiedPaintPreviewPatch.Building) return;
  request.CanGeneratePawnRelations = false;
  request.ForceGenerateNewPawn = true;
 }
}

/// <summary>
/// Structures with random parts keep what they rolled on the definition itself, for as long as the game
/// runs: a computer that had already built such a structure built the old choice, the others rolled a new
/// one. In co-op every map generation starts with nothing remembered.
/// </summary>
[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedStructureRollPatch {
 static readonly string[] Remembered = { "rolled", "cachedSub", "instances", "cachedSketch" };
 static IEnumerable<MethodBase> TargetMethods() => AccessTools.GetDeclaredMethods(typeof(MapGenerator)).Where(m => m.Name == nameof(MapGenerator.GenerateMap));
 static bool Prepare() => AccessTools.TypeByName("Fortified.Structures.FFF_StructureDef") != null;

 static void Prefix() {
  if (!Session.LockstepControllingClock) return;
  var type = AccessTools.TypeByName("Fortified.Structures.FFF_StructureDef");
  var elements = type == null ? null : AccessTools.Field(type, "elements");
  if (elements == null) return;
  foreach (var def in GenDefDatabase.GetAllDefsInDatabaseForDef(type)) {
   Forget(def);
   if (elements.GetValue(def) is IEnumerable list)
    foreach (var element in list) if (element != null) Forget(element);
  }
 }

 static void Forget(object target) {
  foreach (var name in Remembered)
   for (var t = target.GetType(); t != null && t != typeof(object); t = t.BaseType)
    if (t.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly) is FieldInfo field)
     field.SetValue(target, field.FieldType.IsValueType ? Activator.CreateInstance(field.FieldType) : null);
 }
}
}
