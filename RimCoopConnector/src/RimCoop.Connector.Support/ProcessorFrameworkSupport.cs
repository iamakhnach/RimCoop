using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// Processor Framework (Medieval Overhaul's barrels, tanning drums and the like): the tick boxes of what a processor
/// takes, "allow all" and "clear all", the quality dropdown of a batch, the settings button that replaces the game's
/// barrels, and an answer of the hauling search that the right-click menu left behind for the shared game.
/// </summary>
internal static class ProcessorFrameworkSupport {
 internal const string PackageId = "syrchalis.processor.framework";
 static readonly Harmony harmony = new Harmony("stickeers.rimcoop.processorframework");

 static bool Capturing => MpApi.MpBridge.Capturing;
 static bool Shared => Session.LockstepControllingClock || Session.LockstepInputActive;
 static HarmonyMethod Own(string name) => new HarmonyMethod(typeof(ProcessorFrameworkSupport), name);
 static Type Named(string name) => AccessTools.TypeByName("ProcessorFramework." + name) ?? throw new MissingMemberException("ProcessorFramework." + name);
 static MethodInfo Method(Type type, string name) => AccessTools.Method(type, name) ?? throw new MissingMethodException(type.FullName, name);
 static FieldInfo Field(Type type, string name) => AccessTools.Field(type, name) ?? throw new MissingFieldException(type.FullName, name);
 static void Sync(string name) => MpApi.MpBridge.SyncMethod(Method(typeof(ProcessorFrameworkSupport), name));

 static void Try(string name, Action register) {
  try { register(); }
  catch (Exception e) { Log.Warning("[RimCoop] Processor Framework " + name + ": not synchronized, using it will desynchronize the game: " + e); }
 }

 static Type? compType;
 static MethodInfo? toggleProcess, toggleIngredient, enableAll, replaceBarrels;
 static PropertyInfo? targetQuality;
 static FieldInfo? enabledProcesses, activeProcesses, batchOwner, batchDef, searchTick, cachedQualities, usesQuality;

 internal static void Register() {
  Try("processor tab", () => {
   compType = Named("CompProcessor");
   var tab = Named("ITab_ProcessSelection");
   enabledProcesses = Field(compType, "enabledProcesses");
   toggleProcess = Method(compType, "ToggleProcess"); toggleIngredient = Method(compType, "ToggleIngredient"); enableAll = Method(compType, "EnableAllProcesses");
   Sync(nameof(ToggleProcess)); Sync(nameof(ToggleIngredient)); Sync(nameof(AllowAll)); Sync(nameof(ClearAll));
   harmony.Patch(toggleProcess, prefix: Own(nameof(ProcessPrefix)));
   harmony.Patch(toggleIngredient, prefix: Own(nameof(IngredientPrefix)));
   harmony.Patch(enableAll, prefix: Own(nameof(AllowAllPrefix)));
   // "Clear all" empties the list in the middle of the tab's own drawing.
   harmony.Patch(Method(tab, "FillTab"), prefix: Own(nameof(TabPrefix)), postfix: Own(nameof(TabPostfix)));
   ModWindowWatch.LeaveAlone(tab);
  });
  Try("batch quality", () => {
   var batch = Named("ActiveProcess");
   batchOwner = Field(batch, "processor"); batchDef = Field(batch, "processDef");
   activeProcesses = Field(Named("CompProcessor"), "activeProcesses");
   targetQuality = AccessTools.Property(batch, "TargetQuality") ?? throw new MissingMemberException("ActiveProcess.TargetQuality");
   Sync(nameof(SetQuality));
   harmony.Patch(targetQuality.GetSetMethod(true), prefix: Own(nameof(QualityPrefix)));
  });
  Try("quality button", () => {
   cachedQualities = Field(Named("CompProcessor"), "cachedTargetQualities");
   usesQuality = Field(Named("ProcessDef"), "usesQuality");
   Sync(nameof(SetAllQuality));
   harmony.Patch(Method(Named("Command_Quality"), "ChangeQuality"), prefix: Own(nameof(SelectionQualityPrefix)));
  });
  Try("barrel replacement", () => {
   replaceBarrels = Method(Named("ProcessorFramework_Core"), "ReplaceVanillaBarrels");
   Sync(nameof(ReplaceBarrels));
   harmony.Patch(replaceBarrels, prefix: Own(nameof(BarrelsPrefix)));
  });
  Try("ingredient search", () => {
   var giver = Named("WorkGiver_FillProcessor");
   searchTick = Field(giver, "lastSearchTick");
   harmony.Patch(Method(giver, "FindIngredient"), prefix: Own(nameof(SearchPrefix)));
  });
 }

 // ---- what a processor takes --------------------------------------------------------------

 static bool ProcessPrefix(ThingComp __instance, Def __0, bool __1) {
  if (!Capturing) return true;
  ToggleProcess(__instance, __0, __1);
  return false;
 }
 static bool IngredientPrefix(ThingComp __instance, Def __0, ThingDef __1, bool __2) {
  if (!Capturing) return true;
  ToggleIngredient(__instance, __0, __1, __2);
  return false;
 }
 static bool AllowAllPrefix(ThingComp __instance) {
  if (!Capturing) return true;
  AllowAll(__instance);
  return false;
 }

 static void ToggleProcess(ThingComp comp, Def process, bool on) { if (comp != null && process != null) toggleProcess!.Invoke(comp, new object[] { process, on }); }
 static void ToggleIngredient(ThingComp comp, Def process, ThingDef ingredient, bool on) { if (comp != null && process != null && ingredient != null) toggleIngredient!.Invoke(comp, new object[] { process, ingredient, on }); }
 static void AllowAll(ThingComp comp) { if (comp != null) enableAll!.Invoke(comp, null); }
 static void ClearAll(ThingComp comp) { if (comp != null) ((IDictionary)enabledProcesses!.GetValue(comp)!).Clear(); }

 static void TabPrefix(out List<(ThingComp comp, DictionaryEntry[] entries)>? __state) {
  __state = null;
  if (!Capturing) return;
  __state = new List<(ThingComp, DictionaryEntry[])>();
  foreach (var comp in SelectedProcessors()) {
   var list = (IDictionary)enabledProcesses!.GetValue(comp)!;
   var entries = new DictionaryEntry[list.Count];
   var e = list.GetEnumerator();
   for (int i = 0; e.MoveNext(); i++) entries[i] = e.Entry;
   __state.Add((comp, entries));
  }
 }

 static void TabPostfix(List<(ThingComp comp, DictionaryEntry[] entries)>? __state) {
  if (__state == null) return;
  foreach (var (comp, entries) in __state) {
   var list = (IDictionary)enabledProcesses!.GetValue(comp)!;
   if (list.Count != 0 || entries.Length == 0) continue;
   foreach (var entry in entries) list.Add(entry.Key, entry.Value);
   ClearAll(comp);
  }
 }

 // ---- the quality a batch is left to reach ------------------------------------------------

 static bool QualityPrefix(object __instance, QualityCategory value) {
  if (!Capturing || !(batchOwner!.GetValue(__instance) is ThingComp comp)) return true;
  SetQuality(comp, ((IList)activeProcesses!.GetValue(comp)!).IndexOf(__instance), (Def)batchDef!.GetValue(__instance)!, (int)value);
  return false;
 }

 static void SetQuality(ThingComp comp, int index, Def process, int quality) {
  if (comp == null) return;
  var batches = (IList)activeProcesses!.GetValue(comp)!;
  // The batch may have been taken out since the click: then the first one of the same kind, if any.
  var batch = index >= 0 && index < batches.Count && Equals(batchDef!.GetValue(batches[index]), process) ? batches[index]
   : batches.Cast<object>().FirstOrDefault(b => Equals(batchDef.GetValue(b), process));
  if (batch != null) targetQuality!.SetValue(batch, (QualityCategory)quality);
 }

 // Right-clicking a quality button opens its menu outside the button's press, so the core does not send the choice.
 static bool SelectionQualityPrefix(QualityCategory quality) {
  if (!Capturing) return true;
  foreach (var comp in SelectedProcessors()) SetAllQuality(comp, (int)quality);
  return false;
 }

 static void SetAllQuality(ThingComp comp, int quality) {
  if (comp == null) return;
  var used = (IDictionary)cachedQualities!.GetValue(comp)!;
  foreach (var batch in (IList)activeProcesses!.GetValue(comp)!) {
   var process = batchDef!.GetValue(batch);
   if (process == null || !(bool)usesQuality!.GetValue(process)!) continue;
   targetQuality!.SetValue(batch, (QualityCategory)quality);
   used[process] = (QualityCategory)quality;
  }
 }

 static IEnumerable<ThingComp> SelectedProcessors() =>
  Find.Selector.SelectedObjects.OfType<ThingWithComps>().SelectMany(t => t.AllComps).Where(c => compType!.IsInstanceOfType(c));

 // ---- settings button and search ----------------------------------------------------------

 static bool BarrelsPrefix() {
  if (!Capturing) return true;
  ReplaceBarrels();
  return false;
 }
 static void ReplaceBarrels() {
  var mod = LoadedModManager.ModHandles.FirstOrDefault(m => m.GetType() == replaceBarrels!.DeclaringType);
  if (mod != null) replaceBarrels!.Invoke(mod, null);
 }

 // The right-click menu of one player ran the search this tick: the shared game would take its answer there only.
 static void SearchPrefix(object __instance) { if (Shared) searchTick!.SetValue(__instance, -1); }
}
}
