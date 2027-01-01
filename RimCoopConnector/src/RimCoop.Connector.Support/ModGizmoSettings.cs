using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// Sliders and switches that mods draw as gizmos which are not buttons (GizmoInput only sees Command buttons), so
/// a change made by one player stayed on that computer. They join the game's own list of such gizmos
/// (GizmoSettingsEditPatch): the object a gizmo edits is recorded around its drawing, a change is undone locally and sent
/// as one Edit command every peer applies at the same tick.
///  - Vanilla Expanded Framework: the target level and the auto-refuel switch of the second fuel (Gizmo_SetSecondaryFuelLevel);
///  - Vehicle Framework: the fuel level a vehicle fills up to (Gizmo_RefuelableFuelTravel);
///  - every gizmo of a mod that extends one of the game's setting gizmos (a gene resource bar, the activity bar, the
///    mech carrier's, the fuel level's, the pruning one's) and draws on its own.
///  - Vanilla Psycasts Expanded: the psyfocus target and the neural heat limit; Vanilla Gravship Expanded: the oxygen tank.
/// </summary>
static class ModGizmoSettings {
 static readonly (string type, string field)[] Named = {
  ("VEF.Buildings.Gizmo_SetSecondaryFuelLevel", "refuelable"),
  ("Vehicles.Rendering.Gizmo_RefuelableFuelTravel", "refuelable"),
  // Psyfocus target and neural heat limit of a psycaster; the recharge level of an oxygen tank.
  ("VanillaPsycastsExpanded.UI.PsychicStatusGizmo", "tracker"), ("VanillaGravshipExpanded.Gizmo_OxygenProvider", "oxygenProvider"),
  ("AncotLibrary.Gizmo_ApparelReloadable_Custom", "compReloadable"), ("AncotLibrary.DroneGizmo", "powerCell"),
  ("AncotLibrary.ThingCarrierGizmo", "carrier"), ("AncotLibrary.MechCarrierGizmo_Custom", "carrier"),
  ("AncotLibrary.Gizmo_SetFuelLevelAerocraftNotGrounded", "refuelable"),
  ("AncotLibrary.Gizmo_TurretGun", "comps"), ("AncotLibrary.Gizmo_TurretGunBuilding", "comps"),
  // The cleanup threshold of a recycling bin.
  ("VanillaFurnitureEC.Command_CleanupTarget", "comp"),
 };

 // The game's setting gizmos and the field of each that holds what it edits.
 static readonly (string type, string field)[] GameBases = {
  ("RimWorld.GeneGizmo_Resource", "gene"), ("RimWorld.ActivityGizmo", "thing"), ("RimWorld.MechCarrierGizmo", "carrier"),
  ("RimWorld.Gizmo_SetFuelLevel", "refuelable"), ("RimWorld.Gizmo_PruningConfig", "connection"),
 };

 internal static IEnumerable<KeyValuePair<Type, FieldInfo>> Find() {
  var found = new Dictionary<Type, FieldInfo>();
  foreach (var (typeName, fieldName) in Named) {
   var type = AccessTools.TypeByName(typeName);
   var field = type == null ? null : AccessTools.Field(type, fieldName);
   if (type != null && field != null) found[type] = field;
  }
  var bases = GameBases.Select(b => (type: AccessTools.TypeByName(b.type), field: b.type == null ? null : AccessTools.TypeByName(b.type) is Type t ? AccessTools.Field(t, b.field) : null)).Where(b => b.type != null && b.field != null).ToList();
  foreach (var pack in LoadedModManager.RunningModsListForReading) {
   if (pack.IsOfficialMod) continue;
   foreach (var assembly in pack.assemblies.loadedAssemblies) {
    if (assembly.IsDynamic || assembly.GetName().Name.StartsWith("RimCoop", StringComparison.Ordinal)) continue;
    Type[] types;
    try { types = assembly.GetTypes(); } catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray()!; } catch { continue; }
    foreach (var type in types) {
     if (type.IsAbstract || found.ContainsKey(type)) continue;
     foreach (var b in bases) if (b.type!.IsAssignableFrom(type) && type != b.type) { found[type] = b.field!; break; }
    }
   }
  }
  return found;
 }
}
}
