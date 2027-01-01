using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>
/// The golem tabs, the ability window and the master list of A RimWorld of Magic write straight into the golem. The same
/// approach as for the ability points: read, let the mod draw, put back what changed and send it.
/// </summary>
internal static class TorannMagicGolems {
 internal static void Register() {
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(TorannMagicGolems), nameof(Send)));
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(TorannMagicGolems), nameof(Closed)));
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(TorannMagicGolems), nameof(Rename)));
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(TorannMagicGolems), nameof(Toggle)));
 }

 static object? Member(object? target, string name) =>
  target == null ? null : AccessTools.Property(target.GetType(), name) is { } p ? p.GetValue(target) : AccessTools.Field(target.GetType(), name)?.GetValue(target);
 static void Set(object target, string name, object? value) => AccessTools.Field(target.GetType(), name)?.SetValue(target, value);
 static List<object> Items(object? list) => list is IEnumerable e ? e.Cast<object>().ToList() : new List<object>();
 static bool Flag(object? target, string name) => Member(target, name) is true;

 internal static ThingComp? CompOf(Thing? thing) => (thing as ThingWithComps)?.AllComps.FirstOrDefault(c => c.GetType().Name == "CompGolem");

 static List<object> Upgrades(object comp) => Items(Member(comp, "Upgrades"));
 static List<object> WorkTypes(object comp) => Items(Member(Member(Member(comp, "Golem"), "golemDef"), "golemWorkTypes"));

 // Checkboxes and sliders of the golem tabs.
 static readonly string[] Switches = { "followsMaster", "followsMasterDrafted", "checkThreatPath", "remainDormantWhenUpgrading", "useAbilitiesWhenDormant" };
 static readonly string[] Sliders = { "threatRange", "minEnergyPctForAbilities", "energyPctShouldRest", "energyPctShouldAwaken" };

 internal sealed class State { public ThingComp Comp = null!; public object? Master; public object?[] Values = null!; public bool[] Upgrades = null!, Work = null!; }

 internal static State? Watch(ThingComp? comp) => comp == null || !MpApi.MpBridge.Capturing ? null : new State {
  Comp = comp, Master = Member(comp, "pawnMaster"), Values = Switches.Concat(Sliders).Select(n => Member(comp, n)).ToArray(),
  Upgrades = Upgrades(comp).Select(u => Flag(u, "enabled")).ToArray(), Work = WorkTypes(comp).Select(w => Flag(w, "enabled")).ToArray(),
 };

 static string Changes(List<object> items, bool[] before) {
  var changed = new List<string>();
  for (int i = 0; i < items.Count && i < before.Length; i++) {
   bool now = Flag(items[i], "enabled");
   if (now == before[i]) continue;
   changed.Add(i.ToString(CultureInfo.InvariantCulture) + (now ? "+" : "-"));
   Set(items[i], "enabled", before[i]);
  }
  return string.Join(",", changed);
 }

 internal static void Changed(State? s) {
  if (s == null) return;
  var master = Member(s.Comp, "pawnMaster");
  bool masterChanged = !ReferenceEquals(master, s.Master);
  var names = Switches.Concat(Sliders).ToArray();
  var values = new List<string>();
  for (int i = 0; i < names.Length; i++) {
   var now = Member(s.Comp, names[i]);
   if (now == null || Equals(now, s.Values[i])) continue;
   values.Add(names[i] + "=" + Convert.ToString(now, CultureInfo.InvariantCulture));
   Set(s.Comp, names[i], s.Values[i]);
  }
  string upgrades = Changes(Upgrades(s.Comp), s.Upgrades), work = Changes(WorkTypes(s.Comp), s.Work);
  if (!masterChanged && values.Count == 0 && upgrades.Length == 0 && work.Length == 0) return;
  Set(s.Comp, "pawnMaster", s.Master);
  Send(s.Comp.parent, masterChanged, masterChanged ? master as Pawn : null, string.Join(";", values), upgrades, work);
 }

 static void Apply(List<object> items, string changes) {
  foreach (var part in changes.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)) {
   int i = int.Parse(part.Substring(0, part.Length - 1), CultureInfo.InvariantCulture);
   if (i >= 0 && i < items.Count) Set(items[i], "enabled", part[part.Length - 1] == '+');
  }
 }

 // Upgrades of the hollow golem that its window turns into switches of the golem itself when it is closed.
 static readonly (string def, string field)[] Hollow = {
  ("TM_Golem_HollowPGIce", "hasSlipStreamUpgrade"), ("TM_Golem_HollowPGDeath", "hasDeathCloakUpgrade"),
  ("TM_Golem_HollowPGDoom", "doomFieldHediffEnabled"), ("TM_Golem_HollowFGDeath", "deathFieldHediffEnabled"),
 };

 static void Send(Thing golem, bool setMaster, Pawn? master, string values, string upgrades, string work) {
  if (CompOf(golem) is not { } comp) return;
  if (setMaster) Set(comp, "pawnMaster", master);
  foreach (var part in values.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)) {
   var p = part.Split('=');
   if (Switches.Contains(p[0])) Set(comp, p[0], bool.Parse(p[1]));
   else if (Sliders.Contains(p[0])) Set(comp, p[0], float.Parse(p[1], CultureInfo.InvariantCulture));
  }
  Apply(WorkTypes(comp), work);
  if (upgrades.Length == 0 && work.Length == 0) return;
  Apply(Upgrades(comp), upgrades);
  Refresh(comp);
 }

 /// <summary>What the ability window does to the golem when it is closed.</summary>
 static void Refresh(ThingComp comp) {
  if (Member(comp, "PawnGolem") is not Pawn pawn) return;
  foreach (var u in Upgrades(comp))
   foreach (var (def, field) in Hollow)
    if (Member(u, "golemUpgradeDef") is Def d && d.defName == def) Set(pawn, field, Flag(u, "enabled"));
  if (pawn.Spawned) {
   (Member(pawn, "verbCommands") as IList)?.Clear();
   if (AccessTools.Method(pawn.GetType(), "ValidRangedVerbs") is { } verbs) verbs.Invoke(pawn, verbs.GetParameters().Select(p => p.ParameterType == typeof(bool) ? (object)true : p.DefaultValue).ToArray());
  }
  AccessTools.Method(pawn.GetType(), "SetGolemWorkPrioritiesAndSkills")?.Invoke(pawn, null);
 }

 internal static void Rename(Thing golem, string name) {
  if (CompOf(golem) is not { } comp || Member(comp, "PawnGolem") is not Pawn pawn) return;
  var full = NameTriple.FromString(name);
  AccessTools.Property(comp.GetType(), "GolemName")?.SetValue(comp, full);
  AccessTools.Field(comp.GetType(), "GolemName")?.SetValue(comp, full);
  pawn.Name = full;
 }

 /// <summary>The "active" checkbox of the golem list: go dormant, or wake up in the station.</summary>
 internal static void Toggle(Pawn golem) {
  if (CompOf(golem) is not { } comp) return;
  if (golem.Spawned) Set(comp, "shouldDespawn", true);
  else if (golem.ParentHolder is Thing station) Set(station, "activating", true);
 }

 internal static void Closed(Thing golem) { if (CompOf(golem) is { } comp) Refresh(comp); }

 /// <summary>The golem comp a closure of the mod holds.</summary>
 internal static ThingComp? FromClosure(object? closure, int depth = 0) {
  if (closure == null || depth > 2) return null;
  foreach (var f in AccessTools.GetDeclaredFields(closure.GetType())) {
   var value = f.GetValue(closure);
   if (value is ThingComp c && c.GetType().Name == "CompGolem") return c;
   if (value != null && f.FieldType.Name.Contains("<>") && FromClosure(value, depth + 1) is { } found) return found;
  }
  return null;
 }
}

[ForMod(TorannMagicSupport.PackageId)]
[HarmonyPatch]
static class TorannMagicGolemTabPatch {
 static IEnumerable<MethodBase> Methods() {
  foreach (var name in new[] { "TorannMagic.Golems.ITab_GolemPawn:FillTab", "TorannMagic.Golems.ITab_GolemWorkstation:FillTab", "TorannMagic.Golems.GolemAbilitiesWindow:DoWindowContents" }) {
   var parts = name.Split(':');
   var type = AccessTools.TypeByName(parts[0]) ?? AccessTools.TypeByName(parts[0].Replace(".Golems.", "."));
   if (type != null && AccessTools.DeclaredMethod(type, parts[1]) is { } method) yield return method;
  }
 }
 static bool Prepare() => Methods().Any();
 static IEnumerable<MethodBase> TargetMethods() => Methods();
 static void Prefix(object __instance, out TorannMagicGolems.State? __state) =>
  __state = TorannMagicGolems.Watch(AccessTools.Field(__instance.GetType(), "cg")?.GetValue(__instance) as ThingComp ?? TorannMagicGolems.CompOf(Find.Selector.SingleSelectedThing));
 static void Postfix(TorannMagicGolems.State? __state) => TorannMagicGolems.Changed(__state);
}

/// <summary>Closing the ability window rewrites the golem's switches, verbs and work: on every computer, or on none.</summary>
[ForMod(TorannMagicSupport.PackageId)]
[HarmonyPatch]
static class TorannMagicGolemClosePatch {
 static MethodBase? Target =>
  (AccessTools.TypeByName("TorannMagic.Golems.GolemAbilitiesWindow") ?? AccessTools.TypeByName("TorannMagic.GolemAbilitiesWindow")) is { } t ? AccessTools.DeclaredMethod(t, "Close") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix(Window __instance, bool __0) {
  if (!MpApi.MpBridge.Capturing) return true;
  if (AccessTools.Field(__instance.GetType(), "cg")?.GetValue(__instance) is ThingComp comp) TorannMagicGolems.Closed(comp.parent);
  Find.WindowStack.TryRemove(__instance, __0);
  return false;
 }
}

/// <summary>The "Apply" button of the golem name window.</summary>
[ForMod(TorannMagicSupport.PackageId)]
[HarmonyPatch]
static class TorannMagicGolemNamePatch {
 static MethodBase? Target =>
  (AccessTools.TypeByName("TorannMagic.Golems.GolemNameWindow") ?? AccessTools.TypeByName("TorannMagic.GolemNameWindow")) is { } t ? AccessTools.DeclaredMethod(t, "DoWindowContents") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static ThingComp? Comp(Window window) => AccessTools.Field(window.GetType(), "cg")?.GetValue(window) as ThingComp;
 static Pawn? Golem(ThingComp? comp) => comp == null ? null : AccessTools.Property(comp.GetType(), "PawnGolem")?.GetValue(comp) as Pawn ?? AccessTools.Field(comp.GetType(), "PawnGolem")?.GetValue(comp) as Pawn;
 static object? Stored(ThingComp comp) => AccessTools.Property(comp.GetType(), "GolemName") is { } p ? p.GetValue(comp) : AccessTools.Field(comp.GetType(), "GolemName")?.GetValue(comp);
 static void Prefix(Window __instance, out (object? stored, Name? name) __state) {
  var comp = !MpApi.MpBridge.Capturing ? null : Comp(__instance);
  __state = comp == null ? default : (Stored(comp), Golem(comp)?.Name);
 }
 static void Postfix(Window __instance, (object? stored, Name? name) __state) {
  if (!MpApi.MpBridge.Capturing || Comp(__instance) is not { } comp || Golem(comp) is not { } pawn || ReferenceEquals(pawn.Name, __state.name)) return;
  AccessTools.Property(comp.GetType(), "GolemName")?.SetValue(comp, __state.stored);
  AccessTools.Field(comp.GetType(), "GolemName")?.SetValue(comp, __state.stored);
  pawn.Name = __state.name;
  if (AccessTools.Field(__instance.GetType(), "golemName")?.GetValue(__instance) is string text) TorannMagicGolems.Rename(comp.parent, text);
 }
}

/// <summary>The sliders of the golem list.</summary>
[ForMod(TorannMagicSupport.PackageId)]
[HarmonyPatch]
static class TorannMagicGolemColumnPatch {
 static IEnumerable<MethodBase> Methods() {
  foreach (var name in new[] { "RestPercent", "AwakenPercent", "ThreatRange" }) {
   var type = AccessTools.TypeByName("TorannMagic.Golems.PawnColumnWorker_Golem" + name) ?? AccessTools.TypeByName("TorannMagic.PawnColumnWorker_Golem" + name);
   if (type != null && AccessTools.DeclaredMethod(type, "DoCell") is { } method) yield return method;
  }
 }
 static bool Prepare() => Methods().Any();
 static IEnumerable<MethodBase> TargetMethods() => Methods();
 static void Prefix(Pawn __1, out TorannMagicGolems.State? __state) => __state = TorannMagicGolems.Watch(TorannMagicGolems.CompOf(__1));
 static void Postfix(TorannMagicGolems.State? __state) => TorannMagicGolems.Changed(__state);
}

[ForMod(TorannMagicSupport.PackageId)]
[HarmonyPatch]
static class TorannMagicGolemActivePatch {
 static MethodBase? Target =>
  (AccessTools.TypeByName("TorannMagic.Golems.PawnColumnWorker_GolemActive") ?? AccessTools.TypeByName("TorannMagic.PawnColumnWorker_GolemActive")) is { } t ? AccessTools.DeclaredMethod(t, "SetValue") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix(Pawn __0) {
  if (!MpApi.MpBridge.Capturing) return true;
  TorannMagicGolems.Toggle(__0); return false;
 }
}

/// <summary>A line of the list of masters.</summary>
[ForMod(TorannMagicSupport.PackageId)]
[HarmonyPatch]
static class TorannMagicGolemMasterPatch {
 static IEnumerable<MethodBase> Methods() {
  var owner = AccessTools.TypeByName("TorannMagic.TorannMagicMod");
  if (owner == null) yield break;
  foreach (var type in AccessTools.GetTypesFromAssembly(owner.Assembly).Where(t => t.DeclaringType?.Name == "GolemUtility" || t.DeclaringType?.DeclaringType?.Name == "GolemUtility"))
   foreach (var method in AccessTools.GetDeclaredMethods(type))
    if (method.Name.StartsWith("<MasterButton>b__", StringComparison.Ordinal) && method.ReturnType == typeof(void)) yield return method;
 }
 static bool Prepare() => Methods().Any();
 static IEnumerable<MethodBase> TargetMethods() => Methods();
 static void Prefix(object __instance, out TorannMagicGolems.State? __state) => __state = TorannMagicGolems.Watch(TorannMagicGolems.FromClosure(__instance));
 static void Postfix(TorannMagicGolems.State? __state) => TorannMagicGolems.Changed(__state);
}

/// <summary>The temperature buttons of a golem station round their step in the units of the player's own settings, like
/// the game's coolers, and a replayed press applied every computer's own. In the shared game the step is in Celsius.</summary>
[ForMod(TorannMagicSupport.PackageId)]
[HarmonyPatch]
static class TorannMagicGolemTemperaturePatch {
 static MethodBase? Target =>
  AccessTools.TypeByName("TorannMagic.Golems.Building_TMGolemBase") is { } t ? AccessTools.DeclaredMethod(t, "RoundedToCurrentTempModeOffset") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix(float __0, ref float __result) {
  if (!Session.LockstepControllingClock) return true;
  __result = __0;
  return false;
 }
}

/// <summary>Which kinds of work a golem does is switched in its window, but the switch belongs to the golem's def: one for
/// the whole program and not saved. A player who joined had the mod's own values and the host the switched ones, so the
/// mod's values come back at every load, on every computer.</summary>
[ForMod(TorannMagicSupport.PackageId)]
[HarmonyPatch]
static class TorannMagicGolemWorkResetPatch {
 static List<(object work, FieldInfo field, object? value)>? initial;

 static bool Prepare() => AccessTools.TypeByName("TorannMagic.TMDefs.TM_GolemDef") != null;
 static IEnumerable<MethodBase> TargetMethods() => new[] { AccessTools.Method(typeof(Game), nameof(Game.LoadGame)), AccessTools.Method(typeof(Game), nameof(Game.InitNewGame)) };

 static void Prefix() {
  if (initial != null) {
   foreach (var (work, field, value) in initial) field.SetValue(work, value);
   return;
  }
  // The first call is before the first game of the launch: the values are the mod's own.
  initial = new List<(object, FieldInfo, object?)>();
  var type = AccessTools.TypeByName("TorannMagic.TMDefs.TM_GolemDef");
  if (type == null || AccessTools.Field(type, "golemWorkTypes") is not { } list) return;
  foreach (var def in GenDefDatabase.GetAllDefsInDatabaseForDef(type))
   if (list.GetValue(def) is IEnumerable works)
    foreach (var work in works)
     if (AccessTools.Field(work.GetType(), "enabled") is { } field) initial.Add((work, field, field.GetValue(work)));
 }
}
}
