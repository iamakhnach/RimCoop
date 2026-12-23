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
