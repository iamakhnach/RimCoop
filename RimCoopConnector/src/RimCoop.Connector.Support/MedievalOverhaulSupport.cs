using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// Medieval Overhaul: the "target fuel / nutrition level" buttons, names of named weapons (made up when first shown),
/// a quest faction remembered between saves and the answer "is there a schematic in a bookcase", which the research
/// window remembered for the shared game on one computer only. Without a co-op game every patch steps aside.
/// </summary>
internal static class MedievalOverhaulSupport {
 internal const string PackageId = "DankPyon.Medieval.Overhaul";
 static readonly Harmony harmony = new Harmony("stickeers.rimcoop.medievaloverhaul");

 static bool Shared => Session.LockstepControllingClock || Session.LockstepInputActive;
 static HarmonyMethod Own(string name) => new HarmonyMethod(typeof(MedievalOverhaulSupport), name);
 static Type Named(string name) => AccessTools.TypeByName("MedievalOverhaul." + name) ?? throw new MissingMemberException("MedievalOverhaul." + name);
 static MethodInfo Method(Type type, string name) => AccessTools.Method(type, name) ?? throw new MissingMethodException(type.FullName, name);
 static FieldInfo Field(Type type, string name) => AccessTools.Field(type, name) ?? throw new MissingFieldException(type.FullName, name);

 static void Try(string name, Action register) {
  try { register(); }
  catch (Exception e) { Log.Warning("[RimCoop] Medieval Overhaul " + name + ": not synchronized, using it will desynchronize the game: " + e); }
 }

 internal static void Register() {
  Try("target fuel level", () => FuelButton("Command_SetTargetFuelLevelCustom", "CompRefuelableCustom"));
  Try("target nutrition level", () => FuelButton("Command_SetTargetNutritionLevel", "CompRefuelableStat"));
  Try("weapon names", () => harmony.Patch(Method(Named("Comp_RandomName"), "TransformLabel"), prefix: Own(nameof(NamePrefix)), finalizer: Own(nameof(NameFinalizer))));
  Try("fuel filter tabs", FilterTabs);
  Try("cultist faction", () => {
   var utility = Named("QuestFinderUtility");
   cultistFaction = Field(utility, "_cachedCultistFaction");
   harmony.Patch(Method(utility, "CultistFaction"), prefix: Own(nameof(FactionPrefix)));
  });
  Try("research schematics", () => {
   // Both are switched off by the mod's own setting with Biotech: the classes are there all the same.
   foreach (var name in new[] { "Patches.ResearchProjectDef_CanBeResearchedAt", "Patches.ResearchProjectsDefs+ResearchProjectDef_CanStartNow" }) {
    var type = Named(name);
    harmony.Patch(Method(type, "HasBook"), prefix: Own(nameof(SchematicPrefix)));
    schematicAge[type] = Field(type, "cacheStaleAfterTicks");
   }
  });
 }

 // ---- "target level" buttons: a slider over every selected building of the kind ----------

 static readonly Dictionary<Type, FieldInfo> groups = new Dictionary<Type, FieldInfo>();
 static readonly Dictionary<Type, PropertyInfo> levels = new Dictionary<Type, PropertyInfo>();
 static readonly AccessTools.FieldRef<Dialog_Slider, Action<int>> confirm = AccessTools.FieldRefAccess<Dialog_Slider, Action<int>>("confirmAction");

 static void FuelButton(string command, string comp) {
  var button = Named(command);
  var compType = Named(comp);
  groups[button] = Field(button, "refuelables");
  levels[compType] = AccessTools.Property(compType, "TargetFuelLevel") ?? throw new MissingMemberException(comp + ".TargetFuelLevel");
  MpApi.MpBridge.SyncMethod(Method(typeof(MedievalOverhaulSupport), nameof(SetTargetLevel)));
  harmony.Patch(Method(button, "ProcessInput"), postfix: Own(nameof(FuelButtonPostfix)));
  SharedCalls.OwnButtons.Add(button);
 }

 static void FuelButtonPostfix(Command __instance) {
  if (!SharedCalls.Capturing || !(Find.WindowStack.Windows.LastOrDefault(w => w is Dialog_Slider) is Dialog_Slider slider)) return;
  if (!(groups[__instance.GetType()].GetValue(__instance) is IEnumerable group)) return;
  var comps = group.Cast<ThingComp>().Distinct().ToList();
  confirm(slider) = level => { foreach (var comp in comps) SetTargetLevel(comp, level); };
 }

 static void SetTargetLevel(ThingComp comp, int level) {
  if (comp?.parent != null && levels.TryGetValue(comp.GetType(), out var property)) property.SetValue(comp, (float)level);
 }

 // ---- fuel and nutrition filter tabs ----------------------------------------------------

 // The tabs have their own copy of the game's filter list, which writes into every selected building. What one drawing
 // of a tab changed is taken back and sent to everyone as a command.
 static readonly Dictionary<Type, PropertyInfo> filters = new Dictionary<Type, PropertyInfo>();

 static void FilterTabs() {
  foreach (var name in new[] { "CompRefuelableCustom", "CompRefuelableStat", "CompStoreFuelThing" }) {
   var type = Named(name);
   filters[type] = AccessTools.Property(type, "AllowedFuelFilter") ?? throw new MissingMemberException(name + ".AllowedFuelFilter");
  }
  MpApi.MpBridge.SyncMethod(Method(typeof(MedievalOverhaulSupport), nameof(ChangeFilter)));
  foreach (var name in new[] { "ITab_Fuel", "ITab_StewPot" }) {
   var tab = Named(name);
   harmony.Patch(Method(tab, "FillTab"), prefix: Own(nameof(FilterTabPrefix)), postfix: Own(nameof(FilterTabPostfix)));
   ModWindowWatch.LeaveAlone(tab);
  }
 }

 static ThingFilter? FilterOf(ThingComp comp) => filters.TryGetValue(comp.GetType(), out var property) ? (ThingFilter?)property.GetValue(comp) : null;

 static HashSet<string> Allowed(ThingFilter filter) => new HashSet<string>(filter.AllowedThingDefs.Select(d => d.defName));
 static HashSet<string> AllowedSpecial(ThingFilter filter) =>
  new HashSet<string>(DefDatabase<SpecialThingFilterDef>.AllDefsListForReading.Where(filter.Allows).Select(d => d.defName));

 static void FilterTabPrefix(out List<(ThingComp comp, HashSet<string> things, HashSet<string> special)>? __state) {
  __state = null;
  if (!SharedCalls.Capturing) return;
  __state = new List<(ThingComp, HashSet<string>, HashSet<string>)>();
  foreach (var comp in Find.Selector.SelectedObjects.OfType<ThingWithComps>().SelectMany(t => t.AllComps))
   if (FilterOf(comp) is { } filter) __state.Add((comp, Allowed(filter), AllowedSpecial(filter)));
 }

 static void FilterTabPostfix(List<(ThingComp comp, HashSet<string> things, HashSet<string> special)>? __state) {
  if (__state == null) return;
  foreach (var (comp, things, special) in __state) {
   var filter = FilterOf(comp)!;
   var thingsNow = Allowed(filter);
   var specialNow = AllowedSpecial(filter);
   if (thingsNow.SetEquals(things) && specialNow.SetEquals(special)) continue;
   string on = string.Join(",", thingsNow.Except(things)), off = string.Join(",", things.Except(thingsNow));
   string specialOn = string.Join(",", specialNow.Except(special)), specialOff = string.Join(",", special.Except(specialNow));
   Apply(filter, off, on, specialOff, specialOn);   // back to what it was
   ChangeFilter(comp, on, off, specialOn, specialOff);
  }
 }

 static void ChangeFilter(ThingComp comp, string on, string off, string specialOn, string specialOff) {
  if (comp != null && FilterOf(comp) is { } filter) Apply(filter, on, off, specialOn, specialOff);
 }

 static void Apply(ThingFilter filter, string on, string off, string specialOn, string specialOff) {
  foreach (var (names, allow) in new[] { (on, true), (off, false) })
   foreach (var name in names.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
    if (DefDatabase<ThingDef>.GetNamedSilentFail(name) is { } def) filter.SetAllow(def, allow);
  foreach (var (names, allow) in new[] { (specialOn, true), (specialOff, false) })
   foreach (var name in names.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
    if (DefDatabase<SpecialThingFilterDef>.GetNamedSilentFail(name) is { } def) filter.SetAllow(def, allow);
 }

 // ---- names of named weapons -------------------------------------------------------------

 // The name is drawn the first time the label is asked for, which may be by one player's screen only, and is saved:
 // the same weapon gets the same name on every computer, whoever asks first.
 static void NamePrefix(ThingComp __instance, string ___randomName, out bool __state) {
  __state = false;
  if (!Shared || !___randomName.NullOrEmpty() || __instance.parent == null || __instance.parent.thingIDNumber < 0 || Find.World == null) return;
  Rand.PushState(Gen.HashCombineInt(Find.World.info.Seed, __instance.parent.thingIDNumber));
  __state = true;
 }

 static void NameFinalizer(bool __state) { if (__state) Rand.PopState(); }

 // ---- answers remembered between calls ----------------------------------------------------

 static FieldInfo? cultistFaction;
 static readonly Dictionary<Type, FieldInfo> schematicAge = new Dictionary<Type, FieldInfo>();

 // Kept in a static field: it survived loading another game on the computer that had one loaded.
 static void FactionPrefix() { if (Shared) cultistFaction!.SetValue(null, null); }

 // One answer for every project, kept for 250 ticks and filled by the research window too: look every time.
 static void SchematicPrefix(MethodBase __originalMethod) {
  if (Shared && schematicAge.TryGetValue(__originalMethod.DeclaringType!, out var age)) age.SetValue(null, -1);
 }
}
}
