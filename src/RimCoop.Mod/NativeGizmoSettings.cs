using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// Settings that the game's own non-button gizmos write directly while they draw: the hemogen target
/// slider and the "allow hemogen packs" checkbox (Biotech), the suppression threshold and its checkbox
/// of an entity's activity (Anomaly), how many mechs a mech carrier keeps (Biotech), a refuelable
/// building's target fuel level and auto-refuel checkbox, and a Gauranlen tree's desired connection
/// strength (Ideology).
///
/// These gizmos are not commands (GizmoInput only sees Command buttons), so their changes stayed on
/// the editing player's game until a later desync. Now the object each one edits is recorded around
/// its GizmoOnGUI like a native window (EditWatch): a change is undone locally and sent as one Edit
/// command that every peer applies at the same tick. Sliders of mods are added by RimCoop Connector
/// (<see cref="ModHooks.EditedGizmos"/>); other mods' sliders are left alone.
/// </summary>
[HarmonyPatch]
static class GizmoSettingsEditPatch {
 // Gizmo type → the field holding the object it edits (an address EditAddress knows: a gene or a comp).
 static readonly Dictionary<Type, FieldInfo> edited = new Dictionary<Type, FieldInfo>();
 static int depth;

 static void Add(string type, string field) {
  var t = AccessTools.TypeByName(type);
  var f = t == null ? null : AccessTools.Field(t, field);
  if (f != null) edited[t!] = f;
 }

 static bool Prepare() {
  if (edited.Count == 0) {
   Add("RimWorld.GeneGizmo_Resource", "gene");
   Add("RimWorld.ActivityGizmo", "thing");
   Add("RimWorld.MechCarrierGizmo", "carrier");
   Add("RimWorld.Gizmo_SetFuelLevel", "refuelable");
   Add("RimWorld.Gizmo_PruningConfig", "connection");
   // Sliders of mods (RimCoop Connector names them): the same recording around their drawing.
   foreach (var pair in ModHooks.EditedGizmos?.Invoke() ?? Enumerable.Empty<KeyValuePair<Type, FieldInfo>>()) edited[pair.Key] = pair.Value;
  }
  return edited.Count > 0;
 }

 static IEnumerable<MethodBase> TargetMethods() {
  var types = new HashSet<Type>();
  foreach (var t in edited.Keys) {
   types.Add(t);
   foreach (var sub in GenTypes.AllSubclasses(t)) if (sub.Assembly == t.Assembly) types.Add(sub);
  }
  // The slider base class draws the bar for the gene and activity gizmos.
  types.Add(typeof(Gizmo_Slider));
  foreach (var t in types) {
   var m = AccessTools.DeclaredMethod(t, nameof(Gizmo.GizmoOnGUI));
   if (m != null && !m.IsAbstract && m.GetMethodBody() != null) yield return m;
  }
 }

 static object? Edited(Gizmo gizmo) {
  for (var t = gizmo.GetType(); t != null && t != typeof(Gizmo); t = t.BaseType) {
   if (!edited.TryGetValue(t, out var field)) continue;
   var value = field.GetValue(gizmo);
   // The activity gizmo holds the thing; the setting lives on its activity comp.
   return t.Name == "ActivityGizmo" ? (value as ThingWithComps)?.GetComp<CompActivity>() : value;
  }
  return null;
 }

 static void Prefix(Gizmo __instance, out EditWatch.Scope? __state) {
  __state = null;
  // An override that calls the base method is recorded once (by the outer call).
  if (depth > 0 || !EditWatch.Active) return;
  var root = Edited(__instance);
  if (root == null) return;
  __state = EditWatch.Begin(root);
  if (__state != null) depth++;
 }

 static void Finalizer(EditWatch.Scope? __state) {
  if (__state == null) return;
  depth--;
  EditWatch.End(__state);
 }
}
}
