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
/// Finds the same designator instance on every peer. Architect designators are addressed by their
/// category and position (identical defs give identical lists); other designators by type, recreated
/// with their parameterless constructor.
/// </summary>
internal static class DesignatorRegistry {
 static List<KeyValuePair<string, Designator>>? architect;

 static List<KeyValuePair<string, Designator>> Architect() {
  if (architect != null) return architect;
  var list = new List<KeyValuePair<string, Designator>>();
  foreach (var cat in DefDatabase<DesignationCategoryDef>.AllDefsListForReading) {
   int index = 0;
   foreach (var d in cat.AllResolvedDesignators) {
    list.Add(new KeyValuePair<string, Designator>("cat:" + cat.defName + ":" + index, d));
    if (d is Designator_Dropdown dropdown) {
     int sub = 0;
     foreach (var element in dropdown.Elements) list.Add(new KeyValuePair<string, Designator>("cat:" + cat.defName + ":" + index + ":" + sub++, element));
    }
    index++;
   }
  }
  architect = list;
  return list;
 }

 internal static string? KeyOf(Designator d) {
  foreach (var entry in Architect()) if (ReferenceEquals(entry.Value, d)) return entry.Key;
  var type = d.GetType();
  if (type.GetConstructor(Type.EmptyTypes) != null) return "type:" + type.FullName;
  // A designator that a selected object's button made (mods): named by that object and its place among
  // the object's designators of the same type.
  foreach (var o in Find.Selector.SelectedObjectsListForReading) {
   if (!(o is ISelectable selectable)) continue;
   var address = EditAddress.Of(o);
   if (address == null) continue;
   int n = 0;
   foreach (var g in selectable.GetGizmos()) {
    if (!(g is Designator other) || other.GetType() != type) continue;
    if (ReferenceEquals(other, d) || SameKind(other, d)) return "giz:" + address + "|" + type.FullName + "|" + n;
    n++;
   }
  }
  return null;
 }

 static bool SameKind(Designator a, Designator b) => a.Label == b.Label && (a as Designator_Place)?.PlacingDef == (b as Designator_Place)?.PlacingDef;

 internal static Designator? Resolve(string key) {
  if (key.StartsWith("cat:", StringComparison.Ordinal)) {
   foreach (var entry in Architect()) if (entry.Key == key) return entry.Value;
   return null;
  }
  if (key.StartsWith("giz:", StringComparison.Ordinal)) {
   var p = key.Substring(4).Split('|');
   if (p.Length != 3 || !(EditAddress.Resolve(p[0]) is ISelectable owner)) return null;
   int want = int.Parse(p[2]), n = 0;
   foreach (var g in owner.GetGizmos()) if (g is Designator d && d.GetType().FullName == p[1] && n++ == want) return d;
   return null;
  }
  if (key.StartsWith("type:", StringComparison.Ordinal)) {
   var type = GenTypes.GetTypeInAnyAssembly(key.Substring(5));
   if (type == null || !typeof(Designator).IsAssignableFrom(type) || type.GetConstructor(Type.EmptyTypes) == null) return null;
   return (Designator)Activator.CreateInstance(type);
  }
  return null;
 }
}

/// <summary>
/// Generic co-op bridge for every designator except building placement (which has its own grouped
/// command): zones, home/roof/allowed areas, smoothing, taming, slaughter, plant and wall cutting, and
/// designators added by other mods. The player's designation is not applied locally; it becomes one
/// <see cref="ActionKind.Designator"/> command that every peer replays with the same designator.
/// </summary>
[HarmonyPatch]
static class NativeDesignatorInputPatch {
 internal enum Mode { SingleCell = 0, MultiCell = 1, Thing = 2 }

 static IEnumerable<MethodBase> TargetMethods() {
  var seen = new HashSet<MethodBase>();
  foreach (var type in GenTypes.AllSubclasses(typeof(Designator)).Concat(new[] { typeof(Designator) })) {
   if (typeof(Designator_Build).IsAssignableFrom(type)) continue;
   // The eyedropper only picks a material, style or colour for this player's own tool.
   if (typeof(Designator_Eyedropper).IsAssignableFrom(type)) continue;
   foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)) {
    if (method.IsAbstract || method.GetMethodBody() == null) continue;
    var p = method.GetParameters();
    bool match = method.Name == "DesignateSingleCell" && p.Length == 1 && p[0].ParameterType == typeof(IntVec3)
     || method.Name == "DesignateMultiCell" && p.Length == 1 && p[0].ParameterType == typeof(IEnumerable<IntVec3>)
     || method.Name == "DesignateThing" && p.Length == 1 && p[0].ParameterType == typeof(Thing);
    if (match && seen.Add(method)) yield return method;
   }
  }
 }

 static bool Prefix(Designator __instance, MethodBase __originalMethod, object[] __args) {
  if (!Session.LockstepInputActive || Session.ApplyingNativeSnapshot || !NativeInputEvent.IsPlayerInput()) return true;
  // Mods that handle a designator themselves (ModSupport.cs): kept local, or already sent.
  switch (DesignatorHooks.Run(__instance, __originalMethod.Name, __args)) { case DesignatorHook.Local: return true; case DesignatorHook.Handled: return false; }
  // Building placement has a dedicated grouped command; the base drag loop must reach it per cell.
  if (__instance is Designator_Build || __instance is Designator_Eyedropper) return true;
  if (__instance is Designator_Install install && __originalMethod.Name == "DesignateSingleCell") return InstallInput.Submit(install, (IntVec3)__args[0]);
  if (__instance is Designator_MoveGravship move) { if (__originalMethod.Name == "DesignateSingleCell") GravshipSync.CaptureMove(move, (IntVec3)__args[0]); return false; }
  if (PlanPaste.Is(__instance) && __originalMethod.Name == "DesignateSingleCell" && (__instance.Map ?? Find.CurrentMap) is Map pasteMap) return PlanPaste.Submit(__instance, (IntVec3)__args[0], pasteMap);
  string? key = DesignatorRegistry.KeyOf(__instance);
  var map = __instance.Map ?? Find.CurrentMap;
  if (key == null || map == null) { Log.Message("[RimCoop] Unsynchronized designator " + __instance.GetType().FullName + " \"" + __instance.Label + "\" (" + __originalMethod.Name + ")"); Session.Notify("This designator is not synchronized in co-op yet; it was not applied"); return false; }
  var targets = new List<BatchTarget>();
  Mode mode;
  switch (__originalMethod.Name) {
   case "DesignateSingleCell": mode = Mode.SingleCell; var cell = (IntVec3)__args[0]; targets.Add(new BatchTarget { X = cell.x, Z = cell.z }); break;
   case "DesignateMultiCell": mode = Mode.MultiCell; foreach (var c in (IEnumerable<IntVec3>)__args[0]) targets.Add(new BatchTarget { X = c.x, Z = c.z }); break;
   default: mode = Mode.Thing; if (__args[0] is Thing t && t.thingIDNumber > 0) targets.Add(new BatchTarget { Thing = t.thingIDNumber }); break;
  }
  if (targets.Count == 0) return false;
  int context = Context(__instance);
  string mapId = map.uniqueID.ToString();
  // Placement designators of mods read their rotation and often the selection: both travel with the command.
  string selection = __instance is Designator_ZoneAdd ? "" : GizmoInput.EncodeSelection();
  if (__instance is Designator_Place place) context = placingRot(place).AsInt;
  // A dragged area travels as runs of cells, in one command: split, each part of a new zone would be a zone of its own.
  if (mode == Mode.MultiCell) {
   string runs = CellRuns.Encode(targets.Select(t => (t.X, t.Z)), map.Size.x);
   if (Wire.TextBytes(runs) <= Wire.MaxTextBytes) {
    Session.SubmitLockstep(ActionKind.Designator, 0, ModSupport.Modifiers(), value: (int)mode, def: WithColor(__instance, key), stuff: selection, target: context, mapId: mapId, option: runs);
    return false;
   }
  }
  // Too ragged for one command (or a list of things): several commands of at most TargetList.MaxEntries each.
  for (int i = 0; i < targets.Count; i += TargetList.MaxEntries) {
   var part = targets.GetRange(i, Math.Min(TargetList.MaxEntries, targets.Count - i));
   Session.SubmitLockstep(ActionKind.Designator, 0, ModSupport.Modifiers(), value: (int)mode, def: WithColor(__instance, key), stuff: selection, target: context, mapId: mapId, option: TargetList.Encode(part));
  }
  return false;
 }

 static readonly AccessTools.FieldRef<Designator_Place, Rot4> placingRot = AccessTools.FieldRefAccess<Designator_Place, Rot4>("placingRot");

 // A paint or plan tool keeps the colour picked by this player in its own field, and a mod's tool may keep the material
 // or quality picked in its menu the same way: it travels with the command, after the tool's key, or every computer
 // would use what was picked there.
 const char ColorMark = '\u001e';
 /// <summary>Fields of mods' designators that hold this player's choice (RimCoop Connector): type name to field name.</summary>
 internal static readonly Dictionary<string, string> PickFields = new Dictionary<string, string>(StringComparer.Ordinal);
 // A mod's paint tool with a free colour (Vanilla Gravship Expanded's vacuum roof) keeps a Color in "color".
 static FieldInfo? ColorField(Designator d) =>
  PickFields.TryGetValue(d.GetType().FullName, out var pick) && AccessTools.Field(d.GetType(), pick) is { } picked ? picked
  : AccessTools.Field(d.GetType(), "colorDef") is { } f && f.FieldType == typeof(ColorDef) ? f
  : d is DesignatorWithEyedropper && AccessTools.Field(d.GetType(), "color") is { } free && free.FieldType == typeof(Color) ? free : null;
 static string WithColor(Designator d, string key) => ColorField(d) is not { } f ? key : key + ColorMark + PickText(f.GetValue(d));
 static string PickText(object? value) => value is Color c ? ColorText(c) : value is Def def ? def.defName : value?.ToString() ?? "";
 static string ColorText(Color c) => string.Join(",", new[] { c.r, c.g, c.b, c.a }.Select(v => v.ToString("R", System.Globalization.CultureInfo.InvariantCulture)));
 static object? ColorValue(FieldInfo field, string text) {
  if (typeof(Def).IsAssignableFrom(field.FieldType)) return GenDefDatabase.GetDefSilentFail(field.FieldType, text, false);
  var type = Nullable.GetUnderlyingType(field.FieldType) ?? field.FieldType;
  if (type.IsEnum) return text.Length == 0 ? null : Enum.Parse(type, text);
  if (type == typeof(bool)) return bool.Parse(text);
  var parts = text.Split(',').Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
  return new Color(parts[0], parts[1], parts[2], parts[3]);
 }

 /// <summary>UI state the designator reads: the selected zone (zone add/expand) or the selected allowed area.</summary>
 static int Context(Designator d) {
  if (d is Designator_ZoneAdd) { var zone = Find.Selector.SelectedZone; return zone == null ? 0 : zone.ID + 1; }
  if (d is Designator_AreaAllowed) { var area = Designator_AreaAllowed.selectedArea; return area == null ? 0 : area.ID + 1; }
  return 0;
 }

 /// <summary>Executes a <see cref="ActionKind.Designator"/> command on this peer (inside the shared simulation).</summary>
 internal static string? Apply(Intent c, Map map) {
  if (c.Def.StartsWith(InstallInput.Prefix, StringComparison.Ordinal)) return InstallInput.Apply(c, map);
  if (c.Def == PlanPaste.Prefix) return PlanPaste.Apply(c, map);
  // Shift/Ctrl the issuing player held (mods' designators read them, e.g. Allow Tool's harvest filter).
  return ModSupport.WithModifiers(c.X, () => {
   if (string.IsNullOrEmpty(c.Stuff)) return ApplyWithSelection(c, map);
   string? result = null;
   GizmoInput.WithSelection(c.Stuff, () => result = ApplyWithSelection(c, map));
   return result;
  });
 }

 static string? ApplyWithSelection(Intent c, Map map) {
  int mark = c.Def.IndexOf(ColorMark);
  var designator = DesignatorRegistry.Resolve(mark < 0 ? c.Def : c.Def.Substring(0, mark));
  if (designator == null) return "Designator unavailable on this peer";
  List<BatchTarget> targets;
  try {
   targets = c.Option != null && c.Option.Length > 0 && c.Option[0] == CellRuns.Mark
    ? CellRuns.Decode(c.Option).Select(cell => new BatchTarget { X = cell.x, Z = cell.z }).ToList()
    : TargetList.Decode(c.Option);
  } catch (System.IO.InvalidDataException) { return "Invalid target list"; }
  // The build menu's own tool may be in this player's hand: its rotation is put back afterwards.
  var place = designator as Designator_Place;
  var previousRot = place == null ? default : placingRot(place);
  var selector = Find.Selector;
  var previousSelection = selector.SelectedObjects.ToArray();
  var previousArea = Designator_AreaAllowed.selectedArea;
  var colorField = mark < 0 ? null : ColorField(designator);
  var previousColor = colorField?.GetValue(designator);
  try {
   if (place != null) placingRot(place) = new Rot4(c.Target & 3);
   colorField?.SetValue(designator, ColorValue(colorField, c.Def.Substring(mark + 1)));
   if (designator is Designator_ZoneAdd) {
    selector.ClearSelection();
    var zone = c.Target == 0 ? null : map.zoneManager.AllZones.FirstOrDefault(z => z.ID + 1 == c.Target);
    if (zone != null) selector.Select(zone, false, false);
   }
   if (designator is Designator_AreaAllowed) {
    Designator_AreaAllowed.selectedArea = c.Target == 0 ? null : map.areaManager.AllAreas.FirstOrDefault(a => a.ID + 1 == c.Target);
    if (c.Target != 0 && Designator_AreaAllowed.selectedArea == null) return "Allowed area no longer exists";
   }
   switch ((Mode)c.Value) {
    case Mode.MultiCell:
     designator.DesignateMultiCell(targets.Where(t => !t.IsThing).Select(t => new IntVec3(t.X, 0, t.Z)).Where(cell => cell.InBounds(map)).ToList());
     return null;
    case Mode.SingleCell: {
     var t = targets[0];
     var cell = new IntVec3(t.X, 0, t.Z);
     if (t.IsThing || !cell.InBounds(map)) return "Invalid cell";
     var accepted = designator.CanDesignateCell(cell);
     if (!accepted.Accepted) return string.IsNullOrEmpty(accepted.Reason) ? "Cannot designate this cell" : accepted.Reason;
     designator.DesignateSingleCell(cell);
     designator.Finalize(true);
     return null;
    }
    case Mode.Thing: {
     int applied = 0;
     foreach (var t in targets.Where(x => x.IsThing)) {
      var thing = map.listerThings.AllThings.FirstOrDefault(x => x.thingIDNumber == t.Thing);
      if (thing == null || !thing.Spawned || !designator.CanDesignateThing(thing).Accepted) continue;
      designator.DesignateThing(thing);
      applied++;
     }
     if (applied == 0) return "Target no longer accepts this designation";
     designator.Finalize(true);
     return null;
    }
    default: return "Unknown designation mode";
   }
  } finally {
   if (place != null) placingRot(place) = previousRot;
   colorField?.SetValue(designator, previousColor);
   if (designator is Designator_AreaAllowed) Designator_AreaAllowed.selectedArea = previousArea;
   if (designator is Designator_ZoneAdd) {
    // Selection is per-player UI state; put back what this player had selected.
    selector.ClearSelection();
    foreach (var o in previousSelection) if (o is Thing th ? th.Spawned : true) selector.Select(o, false, false);
   }
  }
 }
}

/// <summary>
/// Installing a minified thing or reinstalling a building: the install designator reads the thing
/// from this player's selection, so the command carries the thing, the cell and the rotation, and
/// every peer places the same install blueprint.
/// </summary>
// Picking "reinstall" removes the old install blueprint at once, on the computer that clicked only.
[HarmonyPatch(typeof(InstallBlueprintUtility), nameof(InstallBlueprintUtility.CancelBlueprintsFor))]
static class NativeInstallCancelPatch {
 static bool Prefix(Thing th) {
  if (!Session.LockstepInputActive || Session.InSimulation || Session.ApplyingNativeSnapshot || th == null) return true;
  var blueprint = InstallBlueprintUtility.ExistingBlueprintFor(th);
  if (blueprint?.Map != null) Session.SubmitLockstep(ActionKind.Cancel, blueprint.thingIDNumber, mapId: blueprint.Map.uniqueID.ToString());
  return false;
 }
}
internal static class InstallInput {
 internal const string Prefix = "install:";
 static readonly MethodInfo thingToPlace = AccessTools.PropertyGetter(typeof(Designator_Install), "MiniToInstallOrBuildingToReinstall");
 static readonly AccessTools.FieldRef<Designator_Place, Rot4> placingRot = AccessTools.FieldRefAccess<Designator_Place, Rot4>("placingRot");

 internal static bool Submit(Designator_Install designator, IntVec3 cell) {
  var thing = thingToPlace.Invoke(designator, null) as Thing;
  var map = designator.Map;
  if (thing == null || thing.thingIDNumber <= 0 || map == null) { Session.Notify("Nothing selected to install"); return false; }
  var targets = new List<BatchTarget> { new BatchTarget { X = cell.x, Z = cell.z } };
  Session.SubmitLockstep(ActionKind.Designator, 0, value: (int)NativeDesignatorInputPatch.Mode.SingleCell, def: Prefix + thing.thingIDNumber, target: placingRot(designator).AsInt, mapId: map.uniqueID.ToString(), option: TargetList.Encode(targets));
  // The game drops the tool after one placement; its own method, which does that, does not run here.
  Find.DesignatorManager.Deselect();
  return false;
 }

 internal static string? Apply(Intent c, Map map) {
  if (!int.TryParse(c.Def.Substring(Prefix.Length), out int id)) return "Invalid install target";
  var thing = EditAddress.FindThing(id);
  if (thing == null || thing.Destroyed) return "The thing to install no longer exists";
  if (thing is not MinifiedThing && thing is not Building) return "This thing cannot be installed";
  if (thing.MapHeld != map) return "The thing to install is no longer on this map";
  List<BatchTarget> targets;
  try { targets = TargetList.Decode(c.Option); } catch (System.IO.InvalidDataException) { return "Invalid target list"; }
  if (targets.Count != 1 || targets[0].IsThing) return "Invalid cell";
  var cell = new IntVec3(targets[0].X, 0, targets[0].Z);
  if (!cell.InBounds(map)) return "Invalid cell";
  var rot = new Rot4(c.Target & 3);
  var inner = MinifyUtility.GetInnerIfMinified(thing);
  var def = inner?.def;
  if (def?.installBlueprintDef == null) return "This thing cannot be installed";
  // The game's lister indexes install blueprints by the underlying thing throughout the map.
  // Reject a second order before wiping the target cell or spawning an unregistered blueprint.
  if (map.listerBuildings.TryGetReinstallBlueprint(inner, out _))
   return "This thing already has an install blueprint";
  // The cell may have been built on since the player pointed at it: the game's own placing check, as the tool does.
  var accepted = GenConstruct.CanPlaceBlueprintAt(def, cell, rot, map, DebugSettings.godMode, thing, inner);
  if (!accepted.Accepted) return string.IsNullOrEmpty(accepted.Reason) ? "Cannot designate this cell" : accepted.Reason;
  GenSpawn.WipeExistingThings(cell, rot, def.installBlueprintDef, map, (DestroyMode)4); // the value Designator_Install passes
  if (thing is MinifiedThing minified) GenConstruct.PlaceBlueprintForInstall(minified, cell, map, rot, Faction.OfPlayer);
  else GenConstruct.PlaceBlueprintForReinstall((Building)thing, cell, map, rot, Faction.OfPlayer);
  return null;
 }
}
}
