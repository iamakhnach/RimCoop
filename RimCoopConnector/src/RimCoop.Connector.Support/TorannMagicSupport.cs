using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// A RimWorld of Magic spends ability points, learns and resets powers and switches autocast straight from the code that
/// draws its tabs and buttons, so there is no method to send. What a draw call changed is read off the pawn afterwards,
/// put back, and sent; every computer makes the same change.
/// </summary>
internal static class TorannMagicSupport {
 internal const string PackageId = "Torann.ARimworldOfMagic";
 static readonly string[] Schools = { "Magic", "Might" };

 internal static void Register() {
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(TorannMagicSupport), nameof(Send)));
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(TorannMagicRefractionPatch), nameof(TorannMagicRefractionPatch.Send)));
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(TorannMagicPassionPatch), nameof(TorannMagicPassionPatch.Send)));
 }

 static object? Get(object target, string name) => AccessTools.Property(target.GetType(), name)?.GetValue(target);

 /// <summary>What a draw call of this mod may change on one pawn, in one school.</summary>
 internal sealed class State {
  public Pawn Pawn = null!; public string School = ""; public ThingComp Comp = null!; public object Data = null!;
  public int Points;
  public Dictionary<string, (int level, bool learned, bool autocast)> Powers = new Dictionary<string, (int, bool, bool)>(StringComparer.Ordinal);
  public List<Def> Abilities = new List<Def>();
 }

 static IEnumerable<(string key, object power)> Entries(object data) {
  foreach (var f in AccessTools.GetDeclaredFields(data.GetType()).OrderBy(f => f.Name, StringComparer.Ordinal)) {
   if (!f.FieldType.IsGenericType || f.FieldType.GetGenericTypeDefinition() != typeof(List<>)) continue;
   string item = f.FieldType.GetGenericArguments()[0].Name;
   if (item != "MagicPower" && item != "MagicPowerSkill" && item != "MightPower" && item != "MightPowerSkill") continue;
   if (f.GetValue(data) is not IList list) continue;
   for (int i = 0; i < list.Count; i++) if (list[i] != null) yield return (f.Name + "#" + i.ToString(CultureInfo.InvariantCulture), list[i]!);
  }
 }

 static (int, bool, bool) Read(object power) {
  var t = power.GetType();
  return ((int)(AccessTools.Field(t, "level")?.GetValue(power) ?? 0), (bool)(AccessTools.Field(t, "learned")?.GetValue(power) ?? false), (bool)(AccessTools.Field(t, "autocast")?.GetValue(power) ?? false));
 }

 static int? Max(object power) => (AccessTools.Field(power.GetType(), "levelMax") ?? AccessTools.Field(power.GetType(), "maxLevel"))?.GetValue(power) as int?;

 static void Write(object power, int level, bool learned, bool autocast) {
  var t = power.GetType();
  AccessTools.Field(t, "level")?.SetValue(power, level);
  AccessTools.Field(t, "learned")?.SetValue(power, learned);
  AccessTools.Field(t, "autocast")?.SetValue(power, autocast);
 }

 static List<Def> Abilities(ThingComp comp) =>
  Get(comp, "AbilityData") is { } data && Get(data, "Powers") is IEnumerable powers ? powers.Cast<object>().Select(p => Get(p, "Def") as Def).Where(d => d != null).Select(d => d!).ToList() : new List<Def>();

 static int Points(object data, string school) => (int)(Get(data, school + "AbilityPoints") ?? 0);
 static void SetPoints(object data, string school, int value) => AccessTools.Property(data.GetType(), school + "AbilityPoints")?.SetValue(data, value);

 internal static State? Take(Pawn pawn, string school) {
  var comp = pawn.AllComps.FirstOrDefault(c => c.GetType().Name == "CompAbilityUser" + school);
  if (comp == null || Get(comp, school + "Data") is not { } data) return null;
  // The lists are made when first asked for: all of them, before anything is compared.
  foreach (var p in data.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public))
   if (p.PropertyType.IsGenericType && p.PropertyType.GetGenericArguments()[0].Name.StartsWith(school + "Power", StringComparison.Ordinal))
    try { p.GetValue(data); } catch (TargetInvocationException) { }
  var state = new State { Pawn = pawn, School = school, Comp = comp, Data = data, Points = Points(data, school), Abilities = Abilities(comp) };
  foreach (var (key, power) in Entries(data)) state.Powers[key] = Read(power);
  return state;
 }

 static void Ability(ThingComp comp, Def def, bool add) {
  var method = AccessTools.Method(comp.GetType(), add ? "AddPawnAbility" : "RemovePawnAbility");
  var ps = method.GetParameters();
  method.Invoke(comp, ps.Select((p, i) => i == 0 ? def : p.HasDefaultValue ? p.DefaultValue : null).ToArray());
 }

 /// <summary>Puts back what changed since <paramref name="before"/> and sends it.</summary>
 internal static void SendChanges(State before) {
  var powers = new List<string>();
  foreach (var (key, power) in Entries(before.Data)) {
   if (!before.Powers.TryGetValue(key, out var old)) continue;
   var now = Read(power);
   if (now.Equals(old)) continue;
   powers.Add(string.Join(",", key, (now.Item1 - old.level).ToString(CultureInfo.InvariantCulture),
    now.Item2 == old.learned ? "-" : now.Item2 ? "1" : "0", now.Item3 == old.autocast ? "-" : now.Item3 ? "1" : "0"));
   Write(power, old.level, old.learned, old.autocast);
  }
  var after = Abilities(before.Comp);
  var added = after.Where(d => !before.Abilities.Contains(d)).ToList();
  var removed = before.Abilities.Where(d => !after.Contains(d)).ToList();
  int points = Points(before.Data, before.School) - before.Points;
  if (powers.Count == 0 && added.Count == 0 && removed.Count == 0 && points == 0) return;
  SetPoints(before.Data, before.School, before.Points);
  foreach (var def in added) Ability(before.Comp, def, false);
  foreach (var def in removed) Ability(before.Comp, def, true);
  Resolve(before.Pawn);
  Send(before.Pawn, before.School, string.Join(";", powers), string.Join(";", added.Select(d => d.defName)), string.Join(";", removed.Select(d => d.defName)), points);
 }

 static void Send(Pawn pawn, string school, string powers, string added, string removed, int points) {
  if (pawn == null || !Schools.Contains(school) || Take(pawn, school) is not { } state) return;
  var byKey = Entries(state.Data).ToDictionary(e => e.key, e => e.power, StringComparer.Ordinal);
  var changes = new List<(object power, int level, bool learned, bool autocast)>();
  foreach (var part in powers.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)) {
   var p = part.Split(',');
   if (p.Length != 4 || !byKey.TryGetValue(p[0], out var power)) continue;
   var now = Read(power);
   int delta = int.Parse(p[1], CultureInfo.InvariantCulture), level = now.Item1 + delta;
   // The same button pressed again before the first press arrived, here or by another player.
   if (delta > 0 && Max(power) is int max && max > 0 && level > max || delta < 0 && level < 0 || points < 0 && p[2] == "1" && now.Item2) return;
   changes.Add((power, level, p[2] == "-" ? now.Item2 : p[2] == "1", p[3] == "-" ? now.Item3 : p[3] == "1"));
  }
  if (points < 0 && state.Points + points < 0) return;
  foreach (var c in changes) Write(c.power, c.level, c.learned, c.autocast);
  if (points != 0) SetPoints(state.Data, school, state.Points + points);
  var type = AccessTools.TypeByName("AbilityUser.AbilityDef");
  foreach (var (list, add) in new[] { (removed, false), (added, true) })
   foreach (var name in list.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
    if (GenDefDatabase.GetDefSilentFail(type, name, false) is { } def && state.Abilities.Contains(def) != add) Ability(state.Comp, def, add);
  Resolve(pawn);
 }

 /// <summary>A skill bought on a tab may make a fighter of a mage or the other way round (level 15 of the cantrips and
 /// of field training); the draw call resolves that on the computer that clicked only.</summary>
 static void Resolve(Pawn pawn) {
  if (AccessTools.TypeByName("TorannMagic.Utils.TM_PawnTracker") is { } tracker) AccessTools.Method(tracker, "ResolveComps")?.Invoke(null, new object[] { pawn });
 }

 internal static List<State>? Watch(Pawn? pawn) => pawn == null || !MpApi.MpBridge.Capturing ? null : Schools.Select(s => Take(pawn, s)).Where(s => s != null).Select(s => s!).ToList();
 internal static void Changed(List<State>? states) { if (states != null) foreach (var s in states) SendChanges(s); }
}

/// <summary>The character tabs.</summary>
[ForMod(TorannMagicSupport.PackageId)]
[HarmonyPatch]
static class TorannMagicTabPatch {
 static IEnumerable<MethodBase> Tabs() {
  foreach (var name in new[] { "TorannMagic.ITab_Pawn_Magic", "TorannMagic.ITab_Pawn_Might" })
   if (AccessTools.TypeByName(name) is { } tab && AccessTools.DeclaredMethod(tab, "FillTab") is { } fill) yield return fill;
 }
 static bool Prepare() => Tabs().Any();
 static IEnumerable<MethodBase> TargetMethods() => Tabs();
 static void Prefix(out List<TorannMagicSupport.State>? __state) {
  var thing = Find.Selector.SingleSelectedThing;
  __state = TorannMagicSupport.Watch(thing as Pawn ?? (thing as Corpse)?.InnerPawn);
 }
 static void Postfix(List<TorannMagicSupport.State>? __state) => TorannMagicSupport.Changed(__state);
}

/// <summary>The right click on an ability button that switches its autocast.</summary>
[ForMod(TorannMagicSupport.PackageId)]
[HarmonyPatch]
static class TorannMagicAutocastPatch {
 static MethodBase? Target => AccessTools.TypeByName("TorannMagic.TM_Action") is { } t ? AccessTools.Method(t, "DrawAutoCastForGizmo") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static void Prefix(Command __0, out List<TorannMagicSupport.State>? __state) {
  var ability = AccessTools.Field(__0.GetType(), "pawnAbility")?.GetValue(__0);
  __state = TorannMagicSupport.Watch(ability == null ? null : AccessTools.Property(ability.GetType(), "Pawn")?.GetValue(ability) as Pawn);
 }
 static void Postfix(List<TorannMagicSupport.State>? __state) => TorannMagicSupport.Changed(__state);
}
}
