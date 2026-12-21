using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// Ariandel Library.
///  - Its story dialogue window applies every option's effects itself (goodwill, items, pawns, further dialogues):
///    it is the host's alone (HostOnlyWindows.AddSolo).
///  - The clicks that call one method of the mod are sent as commands: the weather ability's choice (and closing it
///    without one), equipping and removing a psionic ability, summoning, recalling and clearing a special pawn, and
///    choosing an option of a situation.
/// Developer tools of the mod's windows are not synchronized.
/// </summary>
internal static class AriandelSupport {
 internal const string PackageId = "Ariandel.AriandelLibrary";
 const char Sep = '|';

 static Type? T(string name) => AccessTools.TypeByName("AriandelLibrary." + name);
 static readonly Type? weatherWindow = T("Dialog_WeatherSelect");
 static readonly Type? weatherComp = T("CompAbilityWeatherSelect");
 static readonly Type? psionic = T("PsionicManager");
 static readonly Type? special = T("SpecialPawnManager");
 static readonly Type? situations = T("SituationManager");

 internal static MethodInfo? Method(Type? type, string name, params Type[] args) => type == null ? null : AccessTools.Method(type, name, args.Length == 0 ? null : args);
 internal static MethodInfo? WeatherSelected => Method(weatherWindow, "OnWeatherSelected");
 internal static MethodInfo? WeatherClosed => weatherWindow == null ? null : AccessTools.DeclaredMethod(weatherWindow, "PostClose");
 internal static MethodInfo? Give => Method(psionic, "TryGiveAbilityToPawn", typeof(Pawn), typeof(AbilityDef));
 internal static MethodInfo? Remove => Method(psionic, "TryRemoveAbilityFromPawn", typeof(Pawn), typeof(AbilityDef));
 internal static MethodInfo? Summon => Method(special, "TrySummonPawnByStaticID", typeof(string), typeof(IntVec3), typeof(Map));
 internal static MethodInfo? Recall => Method(special, "RecallPawnGlobalByStaticID", typeof(string));
 internal static MethodInfo? Clear => Method(special, "TryClearStaticID", typeof(string), typeof(string).MakeByRefType());
 internal static MethodInfo? Choose => Method(situations, "TrySelectOption", typeof(int), typeof(string), typeof(string));

 internal static void Register() {
  HostOnlyWindows.AddSolo("AriandelLibrary.Dialog");
  ModSupport.Register("ar.weather", ApplyWeather);
  ModSupport.Register("ar.ability", ApplyAbility);
  ModSupport.Register("ar.special", ApplySpecial);
  ModSupport.Register("ar.situation", ApplySituation);
  foreach (var (method, name) in new[] { (WeatherSelected, "weather"), (WeatherClosed, "weather window"), (Give, "ability"), (Remove, "ability removal"), (Summon, "summoning"), (Recall, "recall"), (Clear, "clearing"), (Choose, "situation") })
   if (method == null) Log.Warning("[RimCoop] Ariandel Library has changed, not synchronized: " + name + ".");
 }

 // ---- where the mod keeps its managers ----

 static object? Instance(string component) => T(component) is Type t ? AccessTools.Property(t, "Instance")?.GetValue(null) : null;
 static object? Manager(string field) => Instance("AriandelLibrary_GameComponent") is object c ? AccessTools.Field(c.GetType(), field)?.GetValue(c) : null;
 static object? Psionics() => Instance("AriandelLibrary_GameComponent_PsionicManager") is object c ? AccessTools.Property(c.GetType(), "ActiveManager")?.GetValue(c) : null;

 static Pawn? FindPawn(string id) => int.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)
  ? EditAddress.FindThing(n) as Pawn ?? PawnsFinder.AllMapsWorldAndTemporary_Alive.FirstOrDefault(p => p.thingIDNumber == n) : null;

 static void Send(string kind, params string[] parts) => ModSupport.Submit(kind, Find.CurrentMap, string.Join(Sep.ToString(), parts));

 static string? Invoke(Func<string?> run) {
  try { return run(); }
  catch (TargetInvocationException e) { return "Ariandel Library: " + (e.InnerException?.Message ?? e.Message); }
 }

 // ---- weather ability ----

 static readonly HashSet<Window> answered = new HashSet<Window>();
 // Casts whose question is not answered yet, the same on every computer (cleared on load: StaticStateReset). Only the
 // first answer counts: without this a late "closed" after a choice would give the cooldown back.
 static readonly HashSet<string> asked = new HashSet<string>(StringComparer.Ordinal);
 static string Cast(Pawn caster, Def ability) => caster.thingIDNumber.ToString(CultureInfo.InvariantCulture) + Sep + ability.defName;
 internal static MethodInfo? WeatherCast => weatherComp == null ? null : AccessTools.DeclaredMethod(weatherComp, "Apply", new[] { typeof(LocalTargetInfo), typeof(LocalTargetInfo) });
 internal static void Asked(AbilityComp comp) { if (comp.parent?.pawn is Pawn pawn) asked.Add(Cast(pawn, comp.parent.def)); }

 static object? Field(object source, string name) => AccessTools.Field(source.GetType(), name)?.GetValue(source);

 internal static bool SendWeather(Window window, object option) {
  if (!MpApi.MpBridge.Capturing) return true;
  if (Field(window, "caster") is Pawn caster && Field(window, "ability") is Ability ability && Field(option, "weatherDef") is Def weather)
   Send("ar.weather", caster.thingIDNumber.ToString(CultureInfo.InvariantCulture), ability.def.defName, weather.defName);
  answered.Add(window);
  window.Close(false);
  return false;
 }

 /// <summary>Closing without a choice gives the cooldown back: for everyone, or for nobody.</summary>
 internal static bool SendWeatherClosed(Window window) {
  // Closed by a choice that was sent, or by the replay of one: the mod's own "nothing chosen" must not run here.
  if (answered.Remove(window)) return false;
  if (Field(window, "selectionMade") is true || !MpApi.MpBridge.Capturing) return true;
  if (Field(window, "caster") is Pawn caster && Field(window, "ability") is Ability ability)
   Send("ar.weather", caster.thingIDNumber.ToString(CultureInfo.InvariantCulture), ability.def.defName, "");
  return false;
 }

 static string? ApplyWeather(Intent c) {
  var p = c.Option.Split(Sep);
  var caster = p.Length == 3 ? FindPawn(p[0]) : null;
  var def = p.Length == 3 ? DefDatabase<AbilityDef>.GetNamedSilentFail(p[1]) : null;
  var ability = def == null ? null : caster?.abilities?.GetAbility(def, includeTemporary: true);
  if (caster == null || ability == null || weatherWindow == null) return "The caster is no longer there";
  // The same question is on every screen: the first answer closes the others.
  var mine = Find.WindowStack.Windows.Where(w => w.GetType() == weatherWindow && ReferenceEquals(Field(w, "ability"), ability)).ToList();
  foreach (var w in mine) { answered.Add(w); w.Close(false); }
  answered.RemoveWhere(w => !Find.WindowStack.IsOpen(w));
  if (WeatherCast != null && !asked.Remove(Cast(caster, ability.def))) return "The weather has already been chosen";
  if (p[2].Length == 0) { ability.ResetCooldown(); return null; }
  var comp = ability.comps?.FirstOrDefault(x => x.GetType() == weatherComp);
  if (comp == null || !(AccessTools.Property(comp.GetType(), "PropsI")?.GetValue(comp) is object props) || !(Field(props, "weathers") is System.Collections.IEnumerable options)) return "The ability has changed";
  var option = options.Cast<object>().FirstOrDefault(o => (Field(o, "weatherDef") as Def)?.defName == p[2]);
  var resolved = Field(comp, "resolvedWeathers");
  if (option == null) return "That weather is not offered any more";
  return Invoke(() => {
   var window = Activator.CreateInstance(weatherWindow, caster, ability, resolved ?? Field(props, "weathers"));
   WeatherSelected!.Invoke(window, new[] { option });
   return null;
  });
 }

 // ---- psionic abilities ----

 internal static bool SendAbility(Pawn pawn, AbilityDef ability, bool give, ref bool result) {
  if (!MpApi.MpBridge.Capturing || pawn == null || ability == null) return true;
  Send("ar.ability", give ? "1" : "0", pawn.thingIDNumber.ToString(CultureInfo.InvariantCulture), ability.defName);
  result = false;
  return false;
 }

 static string? ApplyAbility(Intent c) {
  var p = c.Option.Split(Sep);
  var pawn = p.Length == 3 ? FindPawn(p[1]) : null;
  var def = p.Length == 3 ? DefDatabase<AbilityDef>.GetNamedSilentFail(p[2]) : null;
  var method = p[0] == "1" ? Give : Remove;
  var manager = Psionics();
  if (pawn == null || def == null || method == null || manager == null) return "The pawn is no longer there";
  return Invoke(() => { method.Invoke(manager, new object[] { pawn, def }); return null; });
 }

 // ---- special pawns ----

 internal static bool SendSpecial(string what, string id, IntVec3 cell, Map? map) {
  if (!MpApi.MpBridge.Capturing || id == null || id.IndexOf(Sep) >= 0) return true;
  ModSupport.Submit("ar.special", map ?? Find.CurrentMap, string.Join(Sep.ToString(), what, id, cell.x.ToString(CultureInfo.InvariantCulture), cell.z.ToString(CultureInfo.InvariantCulture), map?.uniqueID.ToString(CultureInfo.InvariantCulture) ?? ""));
  return false;
 }

 static string? ApplySpecial(Intent c) {
  var p = c.Option.Split(Sep);
  var manager = Manager("specialPawnManager");
  if (p.Length != 5 || manager == null) return "Invalid command";
  return Invoke(() => {
   if (p[0] == "recall") Recall?.Invoke(manager, new object[] { p[1] });
   else if (p[0] == "clear") Clear?.Invoke(manager, new object?[] { p[1], null });
   else {
    var map = Find.Maps.FirstOrDefault(m => m.uniqueID.ToString(CultureInfo.InvariantCulture) == p[4]);
    if (map == null || !int.TryParse(p[2], out int x) || !int.TryParse(p[3], out int z) || Summon == null) return "The place is no longer there";
    MapContext.Run(map, () => Summon.Invoke(manager, new object[] { p[1], new IntVec3(x, 0, z), map }));
   }
   return null;
  });
 }

 // ---- situations ----

 internal static bool SendSituation(int id, string node, string option, ref bool result) {
  if (!MpApi.MpBridge.Capturing || node?.IndexOf(Sep) >= 0 || option?.IndexOf(Sep) >= 0) return true;
  Send("ar.situation", id.ToString(CultureInfo.InvariantCulture), node ?? "", option ?? "");
  result = false;
  return false;
 }

 static string? ApplySituation(Intent c) {
  var p = c.Option.Split(Sep);
  var manager = Manager("situationManager");
  if (p.Length != 3 || !int.TryParse(p[0], out int id) || manager == null || Choose == null) return "Invalid command";
  return Invoke(() => { Choose.Invoke(manager, new object[] { id, p[1], p[2] }); return null; });
 }
}

[ForMod(AriandelSupport.PackageId)]
[HarmonyPatch]
static class AriandelWeatherPatch {
 static bool Prepare() => AriandelSupport.WeatherSelected != null;
 static MethodBase TargetMethod() => AriandelSupport.WeatherSelected!;
 static bool Prefix(Window __instance, object __0) => AriandelSupport.SendWeather(__instance, __0);
}

[ForMod(AriandelSupport.PackageId)]
[HarmonyPatch]
static class AriandelWeatherClosePatch {
 static bool Prepare() => AriandelSupport.WeatherClosed != null;
 static MethodBase TargetMethod() => AriandelSupport.WeatherClosed!;
 static bool Prefix(Window __instance) => AriandelSupport.SendWeatherClosed(__instance);
}

[ForMod(AriandelSupport.PackageId)]
[HarmonyPatch]
static class AriandelWeatherCastPatch {
 static bool Prepare() => AriandelSupport.WeatherCast != null;
 static MethodBase TargetMethod() => AriandelSupport.WeatherCast!;
 static void Postfix(AbilityComp __instance) => AriandelSupport.Asked(__instance);
}

[ForMod(AriandelSupport.PackageId)]
[HarmonyPatch]
static class AriandelGiveAbilityPatch {
 static bool Prepare() => AriandelSupport.Give != null;
 static MethodBase TargetMethod() => AriandelSupport.Give!;
 static bool Prefix(Pawn __0, AbilityDef __1, ref bool __result) => AriandelSupport.SendAbility(__0, __1, true, ref __result);
}

[ForMod(AriandelSupport.PackageId)]
[HarmonyPatch]
static class AriandelRemoveAbilityPatch {
 static bool Prepare() => AriandelSupport.Remove != null;
 static MethodBase TargetMethod() => AriandelSupport.Remove!;
 static bool Prefix(Pawn __0, AbilityDef __1, ref bool __result) => AriandelSupport.SendAbility(__0, __1, false, ref __result);
}

[ForMod(AriandelSupport.PackageId)]
[HarmonyPatch]
static class AriandelSummonPatch {
 static bool Prepare() => AriandelSupport.Summon != null;
 static MethodBase TargetMethod() => AriandelSupport.Summon!;
 static bool Prefix(string __0, IntVec3 __1, Map __2) => AriandelSupport.SendSpecial("summon", __0, __1, __2);
}

[ForMod(AriandelSupport.PackageId)]
[HarmonyPatch]
static class AriandelRecallPatch {
 static bool Prepare() => AriandelSupport.Recall != null;
 static MethodBase TargetMethod() => AriandelSupport.Recall!;
 static bool Prefix(string __0) => AriandelSupport.SendSpecial("recall", __0, IntVec3.Zero, null);
}

[ForMod(AriandelSupport.PackageId)]
[HarmonyPatch]
static class AriandelClearPatch {
 static bool Prepare() => AriandelSupport.Clear != null;
 static MethodBase TargetMethod() => AriandelSupport.Clear!;
 static bool Prefix(string __0, ref string __1, ref bool __result) {
  if (AriandelSupport.SendSpecial("clear", __0, IntVec3.Zero, null)) return true;
  __1 = "";
  __result = false;
  return false;
 }
}

[ForMod(AriandelSupport.PackageId)]
[HarmonyPatch]
static class AriandelSituationPatch {
 static bool Prepare() => AriandelSupport.Choose != null;
 static MethodBase TargetMethod() => AriandelSupport.Choose!;
 static bool Prefix(int __0, string __1, string __2, ref bool __result) => AriandelSupport.SendSituation(__0, __1, __2, ref __result);
}
}
