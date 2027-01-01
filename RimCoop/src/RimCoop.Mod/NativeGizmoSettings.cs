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
/// building's target fuel level and auto-refuel checkbox, a Gauranlen tree's desired connection
/// strength (Ideology), and a psycaster's meditation target and neural heat limit (Royalty).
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
   Add("RimWorld.PsychicEntropyGizmo", "tracker");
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
  // A gizmo of several objects (a list of turrets, drones merged into one gizmo): all of them are recorded.
  var roots = root is System.Collections.IEnumerable many && !(root is Thing) ? many.Cast<object?>().ToList() : new List<object?> { root };
  if (AccessTools.Field(__instance.GetType(), "groupedComps")?.GetValue(__instance) is System.Collections.IEnumerable group) roots.AddRange(group.Cast<object?>().Where(o => !roots.Contains(o)));
  __state = EditWatch.Begin(roots.ToArray());
  if (__state != null) depth++;
 }

 static void Finalizer(EditWatch.Scope? __state) {
  if (__state == null) return;
  depth--;
  EditWatch.End(__state);
 }
}

/// <summary>
/// A slider gizmo (hemogen and other gene resources, an entity's activity) copies its target once and then
/// writes the copy back every frame. After another player moved the mark, a player who had already selected
/// the same object would overwrite it with the stale copy on the next selection: the copy follows the object
/// instead, except while this player drags the bar.
/// </summary>
[HarmonyPatch(typeof(Gizmo_Slider), nameof(Gizmo.GizmoOnGUI))]
static class SliderGizmoRefreshPatch {
 static readonly MethodInfo target = AccessTools.PropertyGetter(typeof(Gizmo_Slider), "Target");
 static readonly MethodInfo range = AccessTools.PropertyGetter(typeof(Gizmo_Slider), "DragRange");
 static readonly MethodInfo dragging = AccessTools.PropertyGetter(typeof(Gizmo_Slider), "DraggingBar");

 [HarmonyPriority(Priority.First)]
 static void Prefix(Gizmo_Slider __instance, ref float ___targetValuePct, bool ___initialized) {
  if (!EditWatch.Active || !___initialized || (bool)dragging.Invoke(__instance, null)) return;
  var limits = (FloatRange)range.Invoke(__instance, null);
  ___targetValuePct = UnityEngine.Mathf.Clamp((float)target.Invoke(__instance, null), limits.min, limits.max);
 }
}

/// <summary>The same for the mech carrier's own slider, or other players would see the old mark.</summary>
[HarmonyPatch(typeof(MechCarrierGizmo), nameof(Gizmo.GizmoOnGUI))]
static class MechCarrierGizmoRefreshPatch {
 static readonly FieldInfo dragging = AccessTools.Field(typeof(MechCarrierGizmo), "draggingBar");

 [HarmonyPriority(Priority.First)]
 static void Prefix(CompMechCarrier ___carrier, ref float ___targetValue, ref float ___lastTargetValue) {
  if (!EditWatch.Active || (bool)dragging.GetValue(null)) return;
  ___targetValue = ___lastTargetValue = (float)___carrier.maxToFill / ___carrier.Props.maxIngredientCount;
 }
}

/// <summary>
/// The psyfocus gizmo keeps its own copy of the target, read once when it is made: after a shared edit
/// the copy is brought up to date, or the other players would see the old mark. Not while this player
/// drags the bar: the mark must stay under the mouse.
/// </summary>
internal static class PsyfocusGizmo {
 static readonly AccessTools.FieldRef<Pawn_PsychicEntropyTracker, Gizmo> gizmo = AccessTools.FieldRefAccess<Pawn_PsychicEntropyTracker, Gizmo>("gizmo");
 static readonly AccessTools.FieldRef<PsychicEntropyGizmo, float> target = AccessTools.FieldRefAccess<PsychicEntropyGizmo, float>("targetValue");
 static readonly FieldInfo dragging = AccessTools.Field(typeof(PsychicEntropyGizmo), "draggingBar");

 internal static void Refresh(Pawn_PsychicEntropyTracker tracker) {
  if (gizmo(tracker) is PsychicEntropyGizmo shown && !(bool)dragging.GetValue(null)) target(shown) = tracker.TargetPsyfocus;
 }
}
}
