using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>
/// The aircraft sortie window, opened for an operation that is already confirmed, writes the operation itself. In
/// co-op it works on a copy that only this player has; closing it sends the result to everyone.
/// </summary>
internal static class FortifiedSorties {
 sealed class Edit { public ThingWithComps Console = null!; public IList Sorties = null!; public object Copy = null!; public object? Original; public string Before = ""; }
 static readonly ConditionalWeakTable<object, Edit> edits = new ConditionalWeakTable<object, Edit>();
 /// <summary>Copy of a sortie to the sortie it was copied from: the lists of free gates and rounds count both as this one.</summary>
 static readonly ConditionalWeakTable<object, object> originals = new ConditionalWeakTable<object, object>();

 internal static void Register() {
  if (FortifiedSyncA.T("StrikeSortie") != null) MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(FortifiedSorties), nameof(Apply)));
 }

 static FieldInfo F(object o, string name) => AccessTools.Field(o.GetType(), name);
 static IList Loads(object sortie) => (IList)F(sortie, "loads").GetValue(sortie)!;

 static object Clone(object source) => AccessTools.Method(typeof(object), "MemberwiseClone").Invoke(source, null)!;

 static object CopyLoad(int slot, Thing? round) {
  var load = Activator.CreateInstance(FortifiedSyncA.T("SortieLoad")!)!;
  F(load, "slot").SetValue(load, slot);
  F(load, "round").SetValue(load, round);
  return load;
 }

 static void SetLoads(object sortie, List<int> slots, List<Thing?> rounds) {
  var list = (IList)Activator.CreateInstance(F(sortie, "loads").FieldType)!;
  for (int i = 0; i < slots.Count; i++) list.Add(CopyLoad(slots[i], rounds[i]));
  F(sortie, "loads").SetValue(sortie, list);
 }

 static List<int> Slots(object sortie) => Loads(sortie).Cast<object>().Select(l => (int)F(l, "slot").GetValue(l)!).ToList();
 static List<Thing?> Rounds(object sortie) => Loads(sortie).Cast<object>().Select(l => (Thing?)F(l, "round").GetValue(l)).ToList();
 static string State(object sortie) => string.Join(";", new[] { "gate", "launchTile", "timing", "afterWave", "afterAction" }.Select(n => F(sortie, n).GetValue(sortie)?.ToString()))
  + "|" + string.Join(",", Slots(sortie)) + "|" + string.Join(",", Rounds(sortie).Select(r => r?.thingIDNumber ?? -1));

 internal static void Open(object window, ref object mission, ref object sortie) {
  if (!FortifiedSyncA.InCoop || Session.InSimulation || F(mission, "state").GetValue(mission)!.ToString() == "Planning") return;
  var own = mission;
  var console = Find.Maps.SelectMany(m => m.listerBuildings.allBuildingsColonist)
   .FirstOrDefault(b => b.AllComps.Any(c => c.GetType() == FortifiedSyncA.T("CompStrikeConsole") && AccessTools.Field(c.GetType(), "mission")?.GetValue(c) == own));
  if (console == null) return;
  var sorties = (IList)F(mission, "sorties").GetValue(mission)!;
  var edit = new Edit { Console = console };
  var list = (IList)Activator.CreateInstance(sorties.GetType())!;
  if (sorties.Contains(sortie)) {
   edit.Original = sortie;
   var copy = Clone(sortie);
   SetLoads(copy, Slots(sortie), Rounds(sortie));
   originals.Add(copy, sortie);
   foreach (var other in sorties) list.Add(other == sortie ? copy : other);
   sortie = copy;
  }
  else foreach (var other in sorties) list.Add(other);
  var fake = Clone(mission);
  F(fake, "sorties").SetValue(fake, list);
  edit.Sorties = list;
  edit.Copy = sortie;
  edit.Before = State(sortie);
  edits.Add(window, edit);
  mission = fake;
 }

 internal static void Close(object window) {
  if (!edits.TryGetValue(window, out var edit)) return;
  edits.Remove(window);
  var sortie = edit.Copy;
  bool kept = edit.Sorties.Contains(sortie);
  if (edit.Original == null ? !kept : kept && State(sortie) == edit.Before) return;
  Apply(edit.Console, (Thing)F(sortie, "airframe").GetValue(sortie)!, edit.Original == null, !kept, (Thing?)F(sortie, "gate").GetValue(sortie),
   Slots(sortie), Rounds(sortie), (RimWorld.Planet.PlanetTile)F(sortie, "launchTile").GetValue(sortie)!, Convert.ToInt32(F(sortie, "timing").GetValue(sortie)),
   (int)F(sortie, "afterWave").GetValue(sortie)!, Convert.ToInt32(F(sortie, "afterAction").GetValue(sortie)));
 }

 static void Apply(ThingWithComps console, Thing airframe, bool add, bool remove, Thing? gate, List<int> slots, List<Thing?> rounds, RimWorld.Planet.PlanetTile launchTile, int timing, int afterWave, int afterAction) {
  var comp = console?.AllComps.FirstOrDefault(c => c.GetType() == FortifiedSyncA.T("CompStrikeConsole"));
  if (comp == null || airframe == null || AccessTools.Field(comp.GetType(), "mission").GetValue(comp) is not object mission) return;
  var sorties = (IList)F(mission, "sorties").GetValue(mission)!;
  var sortie = sorties.Cast<object>().FirstOrDefault(s => F(s, "airframe").GetValue(s) == airframe);
  if (remove) { if (sortie != null) sorties.Remove(sortie); return; }
  if (sortie == null) {
   if (!add) return;
   sortie = Activator.CreateInstance(FortifiedSyncA.T("StrikeSortie")!)!;
   F(sortie, "airframe").SetValue(sortie, airframe);
   sorties.Add(sortie);
  }
  else if (add) return;
  F(sortie, "gate").SetValue(sortie, gate);
  F(sortie, "launchTile").SetValue(sortie, launchTile);
  F(sortie, "timing").SetValue(sortie, Enum.ToObject(F(sortie, "timing").FieldType, timing));
  F(sortie, "afterWave").SetValue(sortie, afterWave);
  F(sortie, "afterAction").SetValue(sortie, Enum.ToObject(F(sortie, "afterAction").FieldType, afterAction));
  SetLoads(sortie, slots, rounds);
 }

 /// <summary>While the window asks which gates and rounds are free, the sortie it edits takes none away from itself.</summary>
 internal static void Hide(object self, out Action? restore) {
  restore = null;
  if (self == null || !originals.TryGetValue(self, out var original)) return;
  var gate = F(original, "gate").GetValue(original);
  var loads = F(original, "loads").GetValue(original);
  F(original, "gate").SetValue(original, null);
  F(original, "loads").SetValue(original, Activator.CreateInstance(F(original, "loads").FieldType));
  restore = () => { F(original, "gate").SetValue(original, gate); F(original, "loads").SetValue(original, loads); };
 }
}

[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedSortieOpenPatch {
 static MethodBase? Target => FortifiedSyncA.T("Dialog_StrikeSortie") is Type t ? AccessTools.GetDeclaredConstructors(t).FirstOrDefault() : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static void Postfix(object __instance) {
  var draft = AccessTools.Field(__instance.GetType(), "draft");
  var sortie = AccessTools.Field(__instance.GetType(), "sortie");
  object mission = draft.GetValue(__instance)!, edited = sortie.GetValue(__instance)!;
  FortifiedSorties.Open(__instance, ref mission, ref edited);
  draft.SetValue(__instance, mission);
  sortie.SetValue(__instance, edited);
 }
}

[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedSortieClosePatch {
 static MethodBase? Target => FortifiedSyncA.M("Dialog_StrikeSortie", "PostClose");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static void Postfix(object __instance) => FortifiedSorties.Close(__instance);
}

[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedSortieChoicesPatch {
 static IEnumerable<MethodBase> Targets() => new[] { FortifiedSyncA.M("SortiePlanning", "Gates"), FortifiedSyncA.M("SortiePlanning", "FreeRounds") }.OfType<MethodBase>();
 static bool Prepare() => Targets().Any();
 static IEnumerable<MethodBase> TargetMethods() => Targets();
 static void Prefix(object[] __args, out Action? __state) => FortifiedSorties.Hide(__args[__args.Length - 1], out __state);
 static void Finalizer(Action? __state) => __state?.Invoke();
}
}
