using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using Verse;
using Color = UnityEngine.Color;

namespace RimCoop {
/// <summary>
/// Addresses for objects that native windows edit, equal on every lockstep peer (game ids, not
/// object identity): things, zones, areas, storage groups, policies, bills, comps and storage settings.
/// </summary>
internal static class EditAddress {
 /// <summary>Objects only a mod's support knows how to name and find again (Connector).</summary>
 internal static Func<object, string?>? CustomOf;
 internal static Func<string, object?>? CustomResolve;

 internal static string? Of(object? o) {
  switch (o) {
   case null: return null;
   case Bill bill: { var giver = bill.billStack?.billGiver as Thing; return giver == null ? null : "bill:" + giver.thingIDNumber + ":" + bill.GetUniqueLoadID(); }
   case Policy policy: { var kind = PolicyKind(policy); return kind == null ? null : "policy:" + kind + ":" + policy.id; }
   case Zone zone: return zone.Map == null ? null : "zone:" + zone.Map.uniqueID + ":" + zone.ID;
   case Area area: return area.Map == null ? null : "area:" + area.Map.uniqueID + ":" + area.ID;
   case StorageGroup group: { var map = group.Map; if (map == null) return null; return map.storageGroups.StorageGroupsForReading.Contains(group) ? "sgroup:" + map.uniqueID + ":" + group.loadID : null; }
   case SlotGroup slot: { var parent = Of(slot.parent); return parent == null ? null : "slot:" + parent; }
   case ThingComp comp: return comp.parent == null || comp.parent.thingIDNumber <= 0 ? null : "comp:" + comp.parent.thingIDNumber + ":" + comp.GetType().FullName;
   case Thing thing: return thing.thingIDNumber > 0 ? "thing:" + thing.thingIDNumber : null;
   case Precept precept: return "precept:" + precept.GetUniqueLoadID();
   case StorageSettings settings: { var owner = Of(settings.owner); return owner == null ? null : "storage:" + owner; }
   case AutoSlaughterManager slaughter: return SlaughterMap(slaughter) is Map m ? "slaughter:" + m.uniqueID : null;
   case RimWorld.Planet.WorldObject wobj: return "wobj:" + wobj.ID;
   case RimWorld.Planet.WorldObjectComp wcomp: return wcomp.parent == null ? null : "wcomp:" + wcomp.parent.ID + ":" + wcomp.GetType().FullName;
   case Pawn_PlayerSettings ps: return SettingsPawn(ps) is Pawn spp && spp.thingIDNumber > 0 ? "psettings:" + spp.thingIDNumber : null;
   case Pawn_GuestTracker gt: return GuestPawn(gt) is Pawn gp && gp.thingIDNumber > 0 ? "guest:" + gp.thingIDNumber : null;
   case Pawn_TrainingTracker tt: return TrainingPawn(tt) is Pawn tp && tp.thingIDNumber > 0 ? "training:" + tp.thingIDNumber : null;
   case Storyteller st: return ReferenceEquals(st, Find.Storyteller) ? "storyteller:0" : null;
   case Ideo ideo: return "ideo:" + ideo.id;
   case Letter letter: return "letter:" + letter.ID;
   case Map map: return "map:" + map.uniqueID;
   case Faction faction: return "faction:" + faction.loadID;
   case IdeoManager im: return ReferenceEquals(im, Find.IdeoManager) ? "ideomgr:0" : null;
   case MechanitorControlGroup group: { var mech = group.Tracker?.Pawn; int i = mech?.mechanitor?.controlGroups.IndexOf(group) ?? -1; return mech == null || mech.thingIDNumber <= 0 || i < 0 ? null : "mcg:" + mech.thingIDNumber + ":" + i; }
   // A pawn's gene (Biotech): its pawn and the gene's load id.
   case Gene gene: return gene.pawn != null && gene.pawn.thingIDNumber > 0 && gene.pawn.genes != null && gene.pawn.genes.GenesListForReading.Contains(gene) ? "gene:" + gene.pawn.thingIDNumber + ":" + gene.loadID : null;
   // Components of the game, the world and a map (one of each type): mods keep their state there.
   case GameComponent gc: return Current.Game != null && Current.Game.components.Contains(gc) ? "gamecomp:" + gc.GetType().FullName : null;
   case RimWorld.Planet.WorldComponent wc: return Find.World != null && Find.World.components.Contains(wc) ? "worldcomp:" + wc.GetType().FullName : null;
   case MapComponent mc: return mc.map != null && mc.map.components.Contains(mc) ? "mapcomp:" + mc.map.uniqueID + ":" + mc.GetType().FullName : null;
   default: return PawnPartAddress(o) ?? (CustomOf?.Invoke(o) is string custom ? "custom:" + custom : null);
  }
 }

 /// <summary>A pawn's tracker (Pawn_StyleTracker, Pawn_StoryTracker, …): named by its pawn and the Pawn field that holds it.</summary>
 static readonly Dictionary<Type, (FieldInfo owner, FieldInfo[] slots)?> pawnParts = new Dictionary<Type, (FieldInfo, FieldInfo[])?>();
 static string? PawnPartAddress(object o) {
  var type = o.GetType();
  if (!pawnParts.TryGetValue(type, out var info)) {
   var owner = AccessTools.Field(type, "pawn");
   var slots = typeof(Pawn).GetFields(BindingFlags.Public | BindingFlags.Instance).Where(f => f.FieldType.IsAssignableFrom(type) && f.FieldType != typeof(object)).ToArray();
   info = owner != null && owner.FieldType == typeof(Pawn) && slots.Length > 0 ? (owner, slots) : ((FieldInfo, FieldInfo[])?)null;
   pawnParts[type] = info;
  }
  if (info == null || !(info.Value.owner.GetValue(o) is Pawn pawn) || pawn.thingIDNumber <= 0) return null;
  foreach (var slot in info.Value.slots) if (ReferenceEquals(slot.GetValue(pawn), o)) return "ppart:" + pawn.thingIDNumber + ":" + slot.Name;
  return null;
 }

 static readonly AccessTools.FieldRef<Pawn_PlayerSettings, Pawn> settingsPawn = AccessTools.FieldRefAccess<Pawn_PlayerSettings, Pawn>("pawn");
 static readonly AccessTools.FieldRef<Pawn_GuestTracker, Pawn> guestPawn = AccessTools.FieldRefAccess<Pawn_GuestTracker, Pawn>("pawn");
 static readonly AccessTools.FieldRef<Pawn_TrainingTracker, Pawn> trainingPawn = AccessTools.FieldRefAccess<Pawn_TrainingTracker, Pawn>("pawn");
 internal static Pawn? SettingsPawn(Pawn_PlayerSettings s) => settingsPawn(s);
 internal static Pawn? GuestPawn(Pawn_GuestTracker g) => guestPawn(g);
 internal static Pawn? TrainingPawn(Pawn_TrainingTracker t) => trainingPawn(t);

 internal static object? Resolve(string address) {
  if (string.IsNullOrEmpty(address)) return null;
  int colon = address.IndexOf(':');
  if (colon < 0) return null;
  string kind = address.Substring(0, colon), rest = address.Substring(colon + 1);
  switch (kind) {
   case "custom": return CustomResolve?.Invoke(rest);
   case "thing": return int.TryParse(rest, out int id) ? FindThing(id) : null;
   case "bill": {
    int c = rest.IndexOf(':'); if (c < 0 || !int.TryParse(rest.Substring(0, c), out int giver)) return null;
    var stack = (FindThing(giver) as IBillGiver)?.BillStack; string key = rest.Substring(c + 1);
    return stack?.Bills.FirstOrDefault(b => b.GetUniqueLoadID() == key);
   }
   case "policy": {
    int c = rest.IndexOf(':'); if (c < 0 || !int.TryParse(rest.Substring(c + 1), out int pid)) return null;
    return Policies(rest.Substring(0, c))?.FirstOrDefault(p => p.id == pid);
   }
   case "zone": { var (map, n) = MapAnd(rest); return map?.zoneManager.AllZones.FirstOrDefault(z => z.ID == n); }
   case "area": { var (map, n) = MapAnd(rest); return map?.areaManager.AllAreas.FirstOrDefault(a => a.ID == n); }
   case "sgroup": { var (map, n) = MapAnd(rest); return map?.storageGroups.StorageGroupsForReading.FirstOrDefault(g => g.loadID == n); }
   case "slot": return (Resolve(rest) as ISlotGroupParent)?.GetSlotGroup();
   case "comp": {
    int c = rest.IndexOf(':'); if (c < 0 || !int.TryParse(rest.Substring(0, c), out int tid)) return null;
    string type = rest.Substring(c + 1);
    return (FindThing(tid) as ThingWithComps)?.AllComps.FirstOrDefault(x => x.GetType().FullName == type);
   }
   case "precept": return Find.IdeoManager.IdeosListForReading.SelectMany(i => i.PreceptsListForReading).FirstOrDefault(p => p.GetUniqueLoadID() == rest);
   case "storage": return (Resolve(rest) as IStoreSettingsParent)?.GetStoreSettings();
   case "slaughter": return Find.Maps.FirstOrDefault(m => m.uniqueID.ToString() == rest)?.autoSlaughterManager;
   case "wobj": return int.TryParse(rest, out int wid) ? Find.WorldObjects.AllWorldObjects.FirstOrDefault(o => o.ID == wid) : null;
   case "psettings": return int.TryParse(rest, out int psid) ? (FindThing(psid) as Pawn)?.playerSettings : null;
   case "guest": return int.TryParse(rest, out int gid) ? (FindThing(gid) as Pawn)?.guest : null;
   case "training": return int.TryParse(rest, out int trid) ? (FindThing(trid) as Pawn)?.training : null;
   case "storyteller": return Find.Storyteller;
   case "ideo": return int.TryParse(rest, out int iid) ? Find.IdeoManager.IdeosListForReading.FirstOrDefault(i => i.id == iid) : null;
   case "wcomp": { int c2 = rest.IndexOf(':'); if (c2 < 0 || !int.TryParse(rest.Substring(0, c2), out int wcid)) return null; var w = Find.WorldObjects.AllWorldObjects.FirstOrDefault(o => o.ID == wcid); var ct = rest.Substring(c2 + 1); return w?.AllComps.FirstOrDefault(k => k.GetType().FullName == ct); }
   case "map": return int.TryParse(rest, out int mid) ? Find.Maps.FirstOrDefault(m => m.uniqueID == mid) : null;
   case "faction": return int.TryParse(rest, out int fid) ? Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => f.loadID == fid) : null;
   case "ideomgr": return Find.IdeoManager;
   case "mcg": {
    var p = rest.Split(':');
    if (p.Length != 2 || !int.TryParse(p[0], out int mid2) || !int.TryParse(p[1], out int gi)) return null;
    var groups = (FindThing(mid2) as Pawn)?.mechanitor?.controlGroups;
    return groups != null && gi >= 0 && gi < groups.Count ? groups[gi] : null;
   }
   case "gene": {
    var p = rest.Split(':');
    if (p.Length != 2 || !int.TryParse(p[0], out int gpid) || !int.TryParse(p[1], out int gload)) return null;
    return (FindThing(gpid) as Pawn)?.genes?.GenesListForReading.FirstOrDefault(g => g.loadID == gload);
   }
   case "ppart": {
    int c = rest.IndexOf(':'); if (c < 0 || !int.TryParse(rest.Substring(0, c), out int pid)) return null;
    var field = AccessTools.Field(typeof(Pawn), rest.Substring(c + 1));
    return field != null && FindThing(pid) is Pawn owner ? field.GetValue(owner) : null;
   }
   case "gamecomp": return Current.Game?.components.FirstOrDefault(x => x.GetType().FullName == rest);
   case "worldcomp": return Find.World?.components.FirstOrDefault(x => x.GetType().FullName == rest);
   case "mapcomp": {
    int c = rest.IndexOf(':'); if (c < 0 || !int.TryParse(rest.Substring(0, c), out int mcid)) return null;
    string type = rest.Substring(c + 1);
    return Find.Maps.FirstOrDefault(m => m.uniqueID == mcid)?.components.FirstOrDefault(x => x.GetType().FullName == type);
   }
   case "letter": return int.TryParse(rest, out int lid) ? Find.LetterStack.LettersListForReading.FirstOrDefault(l => l.ID == lid) ?? Find.Archive.ArchivablesListForReading.OfType<Letter>().FirstOrDefault(l => l.ID == lid) : null;
   default: return null;
  }
 }

 static readonly AccessTools.FieldRef<AutoSlaughterManager, Map> slaughterMap = AccessTools.FieldRefAccess<AutoSlaughterManager, Map>("map");
 static Map? SlaughterMap(AutoSlaughterManager m) => slaughterMap(m);

 static (Map?, int) MapAnd(string rest) {
  int c = rest.LastIndexOf(':');
  if (c < 0 || !int.TryParse(rest.Substring(c + 1), out int n)) return (null, -1);
  string map = rest.Substring(0, c);
  return (Find.Maps.FirstOrDefault(m => m.uniqueID.ToString() == map), n);
 }

 internal static Thing? FindThing(int id) {
  foreach (var map in Find.Maps) {
   var t = map.listerThings.AllThings.FirstOrDefault(x => x.thingIDNumber == id);
   if (t != null) return t;
  }
  // Things held by something (a pawn's inventory or gear, a container) and things in caravans.
  var held = new List<Thing>();
  foreach (var map in Find.Maps) {
   held.Clear();
   ThingOwnerUtility.GetAllThingsRecursively(map, ThingRequest.ForGroup(ThingRequestGroup.Everything), held, true, null, false);
   var t = held.FirstOrDefault(x => x.thingIDNumber == id);
   if (t != null) return t;
  }
  foreach (var caravan in Find.WorldObjects.Caravans)
   foreach (var pawn in caravan.PawnsListForReading) {
    if (pawn.thingIDNumber == id) return pawn;
    held.Clear();
    ThingOwnerUtility.GetAllThingsRecursively(pawn, held, true, null);
    var t = held.FirstOrDefault(x => x.thingIDNumber == id);
    if (t != null) return t;
   }
  return null;
 }

 internal static string? PolicyKind(Policy p) => p switch { ApparelPolicy _ => "apparel", FoodPolicy _ => "food", DrugPolicy _ => "drug", ReadingPolicy _ => "reading", _ => null };

 internal static IEnumerable<Policy>? Policies(string kind) => kind switch {
  "apparel" => Current.Game.outfitDatabase.AllOutfits.Cast<Policy>(),
  "food" => Current.Game.foodRestrictionDatabase.AllFoodRestrictions.Cast<Policy>(),
  "drug" => Current.Game.drugPolicyDatabase.AllPolicies.Cast<Policy>(),
  "reading" => Current.Game.readingPolicyDatabase.AllReadingPolicies.Cast<Policy>(),
  _ => null,
 };
}

/// <summary>
/// Turns the editable state of an object into flat "path = value" pairs and applies such pairs back.
/// Covers what native windows change: plain fields (numbers, flags, enums, text, ranges), defs and
/// references to addressable objects, lists of plain entries (drug policy rows) and item filters
/// (allowed things and special filters, as sets; hit point and quality ranges).
/// </summary>
internal static class EditState {
 internal const char Pair = '\u001e', Sep = '\u001f';
 const int MaxDepth = 3;
 static readonly HashSet<string> Skip = new HashSet<string>(StringComparer.Ordinal) {
  "billStack", "recipe", "loadID", "deleted", "xenogerm", "owner", "id", "sourceDef", "lastIngredientSearchFailTicks", "nextTickToSearchForIngredients",
  "boundUftInt", "boundWorkerInt", "settingsChangedCallback", "map", "members", "zoneManager", "cells", "parent", "cacheDirty", "props",
  // Pawn_PsychicEntropyTracker: values its getters cache per tick, also while the gizmo is drawn.
  "psylinkCached", "psylinkCachedForTick", "psychicSensitivityCached", "psychicSensitivityCachedTick",
 };
 static readonly Dictionary<Type, FieldInfo[]> fieldCache = new Dictionary<Type, FieldInfo[]>();

 static FieldInfo[] Fields(Type type) {
  if (fieldCache.TryGetValue(type, out var found)) return found;
  var list = new List<FieldInfo>();
  for (var t = type; t != null && t != typeof(object); t = t.BaseType)
   foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
    if (!f.IsInitOnly && !f.Name.Contains("<") && !Skip.Contains(f.Name) && !typeof(Delegate).IsAssignableFrom(f.FieldType)) list.Add(f);
  return fieldCache[type] = list.ToArray();
 }

 /// <summary>
 /// The same plus the hidden fields of auto-properties ("&lt;Enabled&gt;k__BackingField"): other mods keep
 /// settings in properties more often than the game does. Used for mods' objects (<see cref="Collections"/>),
 /// and to find a field by name when an edit is applied.
 /// </summary>
 static readonly Dictionary<Type, FieldInfo[]> fieldCacheAll = new Dictionary<Type, FieldInfo[]>();
 static FieldInfo[] FieldsAll(Type type) {
  if (fieldCacheAll.TryGetValue(type, out var found)) return found;
  var list = new List<FieldInfo>(Fields(type));
  for (var t = type; t != null && t != typeof(object); t = t.BaseType)
   foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
    if (!f.IsInitOnly && f.Name.EndsWith(">k__BackingField", StringComparison.Ordinal) && !typeof(Delegate).IsAssignableFrom(f.FieldType)) list.Add(f);
  return fieldCacheAll[type] = list.ToArray();
 }

 static FieldInfo? FieldNamed(Type type, string name) => Fields(type).FirstOrDefault(f => f.Name == name) ?? (name.StartsWith("<", StringComparison.Ordinal) ? FieldsAll(type).FirstOrDefault(f => f.Name == name) : null);

 static bool Recurse(Type t) => t == typeof(StorageSettings) || t == typeof(DrugPolicyEntry) || t == typeof(AutoSlaughterConfig) || t == typeof(Difficulty);

 /// <summary>
 /// Also record lists, sets and dictionaries of plain values, defs and addressable objects (whole, as
 /// one value). On for the objects of other mods' windows (ModWindowWatch), whose state often lives in
 /// such collections; off for the game's own windows, which never needed it.
 /// </summary>
 [ThreadStatic] internal static bool Collections;
 internal const char Item = '\u001d', KeyValue = '\u001c';
 const int MaxCollectionText = 3000;

 internal static Dictionary<string, string> Take(object root) {
  var state = new Dictionary<string, string>(StringComparer.Ordinal);
  Walk(root, "", 0, state);
  return state;
 }

 /// <summary>The same into a dictionary that is used again, without reading the fields named in <paramref name="skip"/>.</summary>
 internal static void Take(object root, Dictionary<string, string> state, HashSet<string> skip) {
  state.Clear();
  Walk(root, "", 0, state, skip);
 }

 static void Walk(object o, string path, int depth, Dictionary<string, string> state, HashSet<string>? skip = null) {
  if (o is ThingFilter filter) { TakeFilter(filter, path, state); return; }
  foreach (var f in Collections ? FieldsAll(o.GetType()) : Fields(o.GetType())) {
   if (skip != null && skip.Contains(f.Name)) continue;
   object? value = f.GetValue(o);
   string p = path.Length == 0 ? f.Name : path + "." + f.Name;
   var type = f.FieldType;
   if (typeof(ThingFilter).IsAssignableFrom(type)) { if (value is ThingFilter tf) TakeFilter(tf, p, state); continue; }
   if (Recurse(type)) { if (value != null && depth < MaxDepth) Walk(value, p, depth + 1, state); continue; }
   if (value is IList list && type.IsGenericType && Recurse(type.GetGenericArguments()[0])) {
    state[p + ".#"] = list.Count.ToString(CultureInfo.InvariantCulture);
    for (int i = 0; i < list.Count; i++) if (list[i] != null && depth < MaxDepth) Walk(list[i], p + "[" + i + "]", depth + 1, state);
    continue;
   }
   if (TryEncode(value, type, out string text)) state[p] = text;
  }
 }

 static void TakeFilter(ThingFilter filter, string path, Dictionary<string, string> state) {
  string p = path.Length == 0 ? "" : path + ".";
  state[p + "@defs"] = string.Join(",", filter.AllowedThingDefs.Select(d => d.defName).OrderBy(n => n, StringComparer.Ordinal));
  state[p + "@sf"] = string.Join(",", DisallowedSpecial(filter).Select(d => d.defName).OrderBy(n => n, StringComparer.Ordinal));
  state[p + "@hp"] = Encode(filter.AllowedHitPointsPercents);
  state[p + "@quality"] = Encode(filter.AllowedQualityLevels);
 }

 static readonly AccessTools.FieldRef<ThingFilter, List<SpecialThingFilterDef>> disallowedSpecial = AccessTools.FieldRefAccess<ThingFilter, List<SpecialThingFilterDef>>("disallowedSpecialFilters");
 static IEnumerable<SpecialThingFilterDef> DisallowedSpecial(ThingFilter f) => disallowedSpecial(f) ?? Enumerable.Empty<SpecialThingFilterDef>();

 // ---- value codec ----

 static bool TryEncode(object? value, Type type, out string text) {
  text = "";
  if (value == null) {
   if (type.IsValueType) return false;
   if (type == typeof(string) || typeof(Def).IsAssignableFrom(type) || Addressable(type) || DefList(type) != null || (Collections && CollectionKind(type) != null)) { text = "~"; return true; }
   return false;
  }
  switch (value) {
   case string s: text = "s" + s; return true;
   case bool b: text = b ? "1" : "0"; return true;
   case int i: text = i.ToString(CultureInfo.InvariantCulture); return true;
   case float f: text = f.ToString("R", CultureInfo.InvariantCulture); return true;
   case double d: text = d.ToString("R", CultureInfo.InvariantCulture); return true;
   case Enum e: text = Convert.ToInt64(e).ToString(CultureInfo.InvariantCulture); return true;
   case IntRange _: case FloatRange _: case QualityRange _: case IntVec3 _: case Color _: case ColorInt _: text = Encode(value); return true;
   case Def def: text = "d" + def.GetType().FullName + "|" + def.defName; return true;
   // A turret's or a comp's target: a thing by its id, else a cell.
   case LocalTargetInfo target: text = target.HasThing ? "t" + target.Thing.thingIDNumber.ToString(CultureInfo.InvariantCulture) : "c" + Encode(target.Cell); return true;
  }
  if (value is IList defs && DefList(type) != null) { text = "L" + string.Join(",", defs.OfType<Def>().Select(d => d.defName)); return true; }
  if (Addressable(type) || Addressable(value.GetType())) {
   var a = EditAddress.Of(value);
   if (a == null) return false;
   text = "@" + a; return true;
  }
  if (Collections && CollectionKind(type) != null) return TryEncodeCollection(value, type, out text);
  return false;
 }

 /// <summary>"list", "set" or "map" for List&lt;T&gt;, HashSet&lt;T&gt; and Dictionary&lt;K,V&gt; fields, else null.</summary>
 static string? CollectionKind(Type t) {
  if (!t.IsGenericType) return null;
  var d = t.GetGenericTypeDefinition();
  return d == typeof(List<>) ? "list" : d == typeof(HashSet<>) ? "set" : d == typeof(Dictionary<,>) ? "map" : null;
 }

 static bool Clean(string s) => s.IndexOf(Item) < 0 && s.IndexOf(KeyValue) < 0;

 static bool TryEncodeCollection(object value, Type type, out string text) {
  text = "";
  var args = type.GetGenericArguments();
  var parts = new List<string>();
  if (value is IDictionary map) {
   foreach (DictionaryEntry e in map) {
    if (!TryEncode(e.Key, args[0], out string k) || !TryEncode(e.Value, args[1], out string v) || !Clean(k) || !Clean(v)) return false;
    parts.Add(k + KeyValue + v);
   }
   parts.Sort(StringComparer.Ordinal);
   text = "M" + string.Join(Item.ToString(), parts);
  } else {
   foreach (object? e in (IEnumerable)value) {
    if (!TryEncode(e, args[0], out string item) || !Clean(item)) return false;
    parts.Add(item);
   }
   if (CollectionKind(type) == "set") parts.Sort(StringComparer.Ordinal);
   text = "C" + string.Join(Item.ToString(), parts);
  }
  return text.Length <= MaxCollectionText;
 }

 static object DecodeCollection(string text, Type type, object? into) {
  var args = type.GetGenericArguments();
  object target = into != null && into.GetType() == type ? into : Activator.CreateInstance(type);
  var items = text.Length <= 1 ? new string[0] : text.Substring(1).Split(Item);
  if (target is IDictionary map) {
   map.Clear();
   foreach (var item in items) { int kv = item.IndexOf(KeyValue); if (kv < 0) continue; map[Decode(item.Substring(0, kv), args[0])!] = Decode(item.Substring(kv + 1), args[1]); }
  } else if (target is IList list) {
   list.Clear();
   foreach (var item in items) list.Add(Decode(item, args[0]));
  } else {
   type.GetMethod("Clear")!.Invoke(target, null);
   var add = type.GetMethod("Add")!;
   foreach (var item in items) add.Invoke(target, new[] { Decode(item, args[0]) });
  }
  return target;
 }

 /// <summary>The element type of a List&lt;SomeDef&gt; field, or null.</summary>
 static Type? DefList(Type t) => t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>) && typeof(Def).IsAssignableFrom(t.GetGenericArguments()[0]) ? t.GetGenericArguments()[0] : null;

 static bool Addressable(Type t) => typeof(Ideo).IsAssignableFrom(t) || typeof(Thing).IsAssignableFrom(t) || typeof(Zone).IsAssignableFrom(t) || typeof(Area).IsAssignableFrom(t) || typeof(ISlotGroup).IsAssignableFrom(t)
  || typeof(Policy).IsAssignableFrom(t) || typeof(Precept).IsAssignableFrom(t) || typeof(ThingComp).IsAssignableFrom(t) || typeof(Faction).IsAssignableFrom(t);

 static string Encode(object v) => v switch {
  IntRange r => r.min + ";" + r.max,
  FloatRange r => r.min.ToString("R", CultureInfo.InvariantCulture) + ";" + r.max.ToString("R", CultureInfo.InvariantCulture),
  QualityRange r => (int)r.min + ";" + (int)r.max,
  IntVec3 c => c.x + ";" + c.y + ";" + c.z,
  Color c => string.Join(";", new[] { c.r, c.g, c.b, c.a }.Select(x => x.ToString("R", CultureInfo.InvariantCulture))),
  ColorInt c => c.r + ";" + c.g + ";" + c.b + ";" + c.a,
  _ => "",
 };

 static object? Decode(string text, Type type) {
  if (text == "~") return null;
  if (Nullable.GetUnderlyingType(type) is Type underlying) return Decode(text, underlying);
  if (type == typeof(string)) return text.Substring(1);
  if (type == typeof(LocalTargetInfo)) {
   if (text[0] == 'c') return new LocalTargetInfo((IntVec3)Decode(text.Substring(1), typeof(IntVec3))!);
   return new LocalTargetInfo(EditAddress.FindThing(int.Parse(text.Substring(1), CultureInfo.InvariantCulture)) ?? throw new InvalidOperationException("The target is no longer there"));
  }
  if (type == typeof(bool)) return text == "1";
  if (type == typeof(int)) return int.Parse(text, CultureInfo.InvariantCulture);
  if (type == typeof(float)) return float.Parse(text, CultureInfo.InvariantCulture);
  if (type == typeof(double)) return double.Parse(text, CultureInfo.InvariantCulture);
  if (type.IsEnum) return Enum.ToObject(type, long.Parse(text, CultureInfo.InvariantCulture));
  if (CollectionKind(type) != null && (text.StartsWith("C", StringComparison.Ordinal) || text.StartsWith("M", StringComparison.Ordinal))) return DecodeCollection(text, type, null);
  if (DefList(type) is Type elementType && text.StartsWith("L", StringComparison.Ordinal)) {
   var list = (IList)Activator.CreateInstance(type);
   foreach (var name in text.Substring(1).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)) list.Add(GenDefDatabase.GetDefSilentFail(elementType, name, false) ?? throw new InvalidOperationException("Unknown def " + name));
   return list;
  }
  var parts = text.Split(';');
  if (type == typeof(IntRange)) return new IntRange(int.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture));
  if (type == typeof(FloatRange)) return new FloatRange(float.Parse(parts[0], CultureInfo.InvariantCulture), float.Parse(parts[1], CultureInfo.InvariantCulture));
  if (type == typeof(QualityRange)) return new QualityRange((QualityCategory)int.Parse(parts[0], CultureInfo.InvariantCulture), (QualityCategory)int.Parse(parts[1], CultureInfo.InvariantCulture));
  if (type == typeof(Color)) return new Color(float.Parse(parts[0], CultureInfo.InvariantCulture), float.Parse(parts[1], CultureInfo.InvariantCulture), float.Parse(parts[2], CultureInfo.InvariantCulture), float.Parse(parts[3], CultureInfo.InvariantCulture));
  if (type == typeof(ColorInt)) return new ColorInt(int.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture), int.Parse(parts[2], CultureInfo.InvariantCulture), int.Parse(parts[3], CultureInfo.InvariantCulture));
  if (type == typeof(IntVec3)) return new IntVec3(int.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture), int.Parse(parts[2], CultureInfo.InvariantCulture));
  if (text.StartsWith("d", StringComparison.Ordinal)) {
   int bar = text.IndexOf('|');
   var defType = GenTypes.GetTypeInAnyAssembly(text.Substring(1, bar - 1));
   if (defType == null) throw new InvalidOperationException("Unknown def type");
   return GenDefDatabase.GetDefSilentFail(defType, text.Substring(bar + 1), false) ?? throw new InvalidOperationException("Unknown def " + text.Substring(bar + 1));
  }
  if (text.StartsWith("@", StringComparison.Ordinal)) return EditAddress.Resolve(text.Substring(1)) ?? throw new InvalidOperationException("Object no longer exists");
  throw new InvalidOperationException("Unsupported value");
 }

 // ---- diff and apply ----

 internal static List<KeyValuePair<string, string>> Diff(Dictionary<string, string> before, Dictionary<string, string> after) {
  var changes = new List<KeyValuePair<string, string>>();
  foreach (var entry in after) if (!before.TryGetValue(entry.Key, out string old) || old != entry.Value) changes.Add(new KeyValuePair<string, string>(entry.Key, entry.Value));
  // List row counts first, so rows exist before their fields are set.
  changes.Sort((a, b) => (b.Key.EndsWith(".#") ? 1 : 0) - (a.Key.EndsWith(".#") ? 1 : 0));
  return changes;
 }

 internal static string Pack(IEnumerable<KeyValuePair<string, string>> changes) => string.Join(Pair.ToString(), changes.Select(c => c.Key + Sep + c.Value));

 internal static List<KeyValuePair<string, string>> Unpack(string packed) {
  var list = new List<KeyValuePair<string, string>>();
  if (string.IsNullOrEmpty(packed)) return list;
  foreach (var item in packed.Split(Pair)) {
   int s = item.IndexOf(Sep);
   if (s > 0) list.Add(new KeyValuePair<string, string>(item.Substring(0, s), item.Substring(s + 1)));
  }
  return list;
 }

 /// <summary>Restores the "before" values on the local object (the edit only takes effect through the shared command).</summary>
 /// <summary>True while a local edit is being undone (the shared command will redo it on every peer).</summary>
 internal static bool Reverting;

 internal static void Revert(object root, List<KeyValuePair<string, string>> changes, Dictionary<string, string> before) {
  var undo = new List<KeyValuePair<string, string>>();
  foreach (var c in changes) if (before.TryGetValue(c.Key, out string old)) undo.Add(new KeyValuePair<string, string>(c.Key, old));
  Reverting = true;
  try { Apply(root, undo, quiet: true); } catch (Exception e) { Log.Warning("[RimCoop] Could not undo a local edit: " + e.Message); }
  finally { Reverting = false; }
 }

 internal static void Apply(object root, List<KeyValuePair<string, string>> changes, bool quiet = false) {
  foreach (var change in changes) {
   string path = change.Key;
   int dot = path.LastIndexOf('.');
   string last = dot < 0 ? path : path.Substring(dot + 1);
   if (last == "#") continue;
   object? target = dot < 0 ? root : Navigate(root, path.Substring(0, dot));
   if (target == null) throw new InvalidOperationException("Edit path " + path + " no longer exists");
   // Definitions are the same for everyone and never edited by a player; a thing does not turn into another.
   if (target is Def) throw new InvalidOperationException("Definitions cannot be edited");
   if (target is ThingFilter filter) { ApplyFilter(filter, last, change.Value); continue; }
   var field = FieldNamed(target.GetType(), last) ?? throw new InvalidOperationException("Unknown field " + last);
   if (field.Name == "def" && (target is Thing || target is Hediff || target is Gene || target is Faction || target is RimWorld.Planet.WorldObject))
    throw new InvalidOperationException("The kind of a thing cannot be edited");
   // What a thing is to the game (its number, place and amount) is never a setting of a window.
   if (target is Thing && identity.Contains(field.Name)) throw new InvalidOperationException("This field of a thing cannot be edited");
   // Only what Take can write as empty may be emptied.
   if (change.Value == "~" && !MayBeEmpty(field.FieldType)) throw new InvalidOperationException("This field cannot be emptied");
   // A collection is refilled in place: other objects may hold the same instance.
   if (CollectionKind(field.FieldType) != null && (change.Value.StartsWith("C", StringComparison.Ordinal) || change.Value.StartsWith("M", StringComparison.Ordinal))) {
    var existing = field.GetValue(target);
    var filled = DecodeCollection(change.Value, field.FieldType, existing);
    if (!ReferenceEquals(filled, existing)) field.SetValue(target, filled);
    continue;
   }
   object? value = Decode(change.Value, field.FieldType);
   if (target is StorageSettings settings && field.Name == "priorityInt") { settings.Priority = (StoragePriority)value!; continue; }
   field.SetValue(target, value);
  }
 }

 static readonly HashSet<string> identity = new HashSet<string>(StringComparer.Ordinal) { "thingIDNumber", "mapIndexOrState", "positionInt", "stackCount" };
 static bool MayBeEmpty(Type t) => !t.IsValueType && (t == typeof(string) || typeof(Def).IsAssignableFrom(t) || Addressable(t) || DefList(t) != null || CollectionKind(t) != null);

 /// <summary>A path goes only where <see cref="Walk"/> goes: into filters and into the few settings objects. It never
 /// leads from the edited object to another one it merely refers to.</summary>
 static object? Navigate(object root, string path) {
  object? current = root;
  foreach (var segment in path.Split('.')) {
   if (current == null) return null;
   string name = segment; int index = -1;
   int br = segment.IndexOf('[');
   if (br >= 0) { name = segment.Substring(0, br); index = int.Parse(segment.Substring(br + 1, segment.Length - br - 2), CultureInfo.InvariantCulture); }
   if (name.StartsWith("@", StringComparison.Ordinal)) return current;
   var field = FieldNamed(current.GetType(), name);
   if (field == null) return null;
   var type = field.FieldType;
   bool holds = index < 0 ? typeof(ThingFilter).IsAssignableFrom(type) || Recurse(type)
    : type.IsGenericType && typeof(IList).IsAssignableFrom(type) && Recurse(type.GetGenericArguments()[0]);
   if (!holds) return null;
   current = field.GetValue(current);
   if (index >= 0) current = current is IList list && index < list.Count ? list[index] : null;
   if (current is Def) return null;
  }
  return current;
 }

 static void ApplyFilter(ThingFilter filter, string key, string value) {
  switch (key) {
   case "@defs": {
    if (value.StartsWith(Delta, StringComparison.Ordinal)) {
     foreach (var (name, allow) in Deltas(value)) { var def = DefDatabase<ThingDef>.GetNamedSilentFail(name); if (def != null && filter.Allows(def) != allow) filter.SetAllow(def, allow); }
     return;
    }
    var wanted = new HashSet<string>(value.Length == 0 ? new string[0] : value.Split(','), StringComparer.Ordinal);
    foreach (var def in filter.AllowedThingDefs.ToList()) if (!wanted.Contains(def.defName)) filter.SetAllow(def, false);
    foreach (var name in wanted) { var def = DefDatabase<ThingDef>.GetNamedSilentFail(name); if (def != null && !filter.Allows(def)) filter.SetAllow(def, true); }
    return;
   }
   case "@sf": {
    if (value.StartsWith(Delta, StringComparison.Ordinal)) {
     foreach (var (name, allow) in Deltas(value)) { var sf = DefDatabase<SpecialThingFilterDef>.GetNamedSilentFail(name); if (sf != null && !DisallowedSpecial(filter).Contains(sf) != allow) filter.SetAllow(sf, allow); }
     return;
    }
    var off = new HashSet<string>(value.Length == 0 ? new string[0] : value.Split(','), StringComparer.Ordinal);
    foreach (var sf in DefDatabase<SpecialThingFilterDef>.AllDefsListForReading) {
     bool allowed = !DisallowedSpecial(filter).Contains(sf);
     bool want = !off.Contains(sf.defName);
     if (allowed != want) filter.SetAllow(sf, want);
    }
    return;
   }
   case "@hp": filter.AllowedHitPointsPercents = (FloatRange)Decode(value, typeof(FloatRange))!; return;
   case "@quality": filter.AllowedQualityLevels = (QualityRange)Decode(value, typeof(QualityRange))!; return;
   default: throw new InvalidOperationException("Unknown filter edit " + key);
  }
 }

 // Item filters travel as changes ("Δ+a,b;-c"): a stockpile filter can list a thousand things, and
 // the @sf set lists the disallowed special filters, so "+" there means "allow again".
 internal const string Delta = "\u0394";

 internal static IEnumerable<(string name, bool allow)> Deltas(string value) {
  foreach (var part in value.Substring(Delta.Length).Split(';')) {
   if (part.Length < 1) continue;
   bool allow = part[0] == '+';
   foreach (var name in part.Substring(1).Split(',')) if (name.Length > 0) yield return (name, allow);
  }
 }

 /// <summary>Rewrites full allowed/disallowed sets into the items that changed, split so no command grows too large.</summary>
 internal static List<KeyValuePair<string, string>> AsDeltas(List<KeyValuePair<string, string>> changes, Dictionary<string, string> before) {
  var result = new List<KeyValuePair<string, string>>();
  foreach (var c in changes) {
   bool defs = c.Key.EndsWith("@defs", StringComparison.Ordinal), special = c.Key.EndsWith("@sf", StringComparison.Ordinal);
   if (!defs && !special) { result.Add(c); continue; }
   var old = new HashSet<string>(before.TryGetValue(c.Key, out string o) && o.Length > 0 ? o.Split(',') : new string[0], StringComparer.Ordinal);
   var now = new HashSet<string>(c.Value.Length > 0 ? c.Value.Split(',') : new string[0], StringComparer.Ordinal);
   // For @defs the set holds allowed things; for @sf it holds disallowed special filters.
   var added = now.Where(n => !old.Contains(n)).OrderBy(n => n, StringComparer.Ordinal).ToList();
   var removed = old.Where(n => !now.Contains(n)).OrderBy(n => n, StringComparer.Ordinal).ToList();
   var allow = defs ? added : removed; var deny = defs ? removed : added;
   const int chunk = 150;
   for (int i = 0; i < Math.Max(allow.Count, deny.Count); i += chunk) {
    var a = allow.Skip(i).Take(chunk).ToList(); var d = deny.Skip(i).Take(chunk).ToList();
    result.Add(new KeyValuePair<string, string>(c.Key, Delta + (a.Count > 0 ? "+" + string.Join(",", a) : "") + (d.Count > 0 ? ";-" + string.Join(",", d) : "")));
   }
  }
  return result;
 }

 /// <summary>Digest of every setting the native windows edit (storage, bills, policies), for the 60-tick sync check.
 /// <paramref name="detail"/> receives the same settings one object at a time ("settings.…=hash"), to name the one that differs.</summary>
 internal static string ColonySettingsHash(List<string>? detail = null) {
  var parts = new List<string>();
  foreach (var (label, root, prefix) in SettingsObjects()) {
   string hash = Hash(root);
   parts.Add(prefix + hash); detail?.Add(label + "=" + hash.Substring(0, 12));
  }
  foreach (var (label, value) in PlainSettings()) { parts.Add(label + "=" + value); detail?.Add(label + "=" + SyncDigest.Combine(value).Substring(0, 12)); }
  return SyncDigest.Combine(parts.ToArray());
 }

 static readonly AccessTools.FieldRef<Pawn_PlayerSettings, Dictionary<Map, Area>> allowedAreas = AccessTools.FieldRefAccess<Pawn_PlayerSettings, Dictionary<Map, Area>>("allowedAreas");
 static readonly AccessTools.FieldRef<Pawn_WorkSettings, DefMap<WorkTypeDef, int>> workPriorities = AccessTools.FieldRefAccess<Pawn_WorkSettings, DefMap<WorkTypeDef, int>>("priorities");
 static readonly AccessTools.FieldRef<CompAnimalPenMarker, ThingFilter> penFilter = AccessTools.FieldRefAccess<CompAnimalPenMarker, ThingFilter>("animalFilter");
 static readonly AccessTools.FieldRef<AutoSlaughterManager, List<AutoSlaughterConfig>> slaughterConfigs = AccessTools.FieldRefAccess<AutoSlaughterManager, List<AutoSlaughterConfig>>("configs");
 static readonly System.Reflection.FieldInfo[] fishingFields = new[] { "allowed", "repeatMode", "repeatCount", "targetCount", "targetPopulationPct", "pauseWhenSatisfied", "unpauseAtCount" }
  .Select(n => AccessTools.Field(typeof(Zone).Assembly.GetType("RimWorld.Zone_Fishing"), n)).Where(f => f != null).ToArray();

 /// <summary>Settings outside storages, bills and policies, as short texts read straight from the fields (nothing is
 /// created or cached by reading them): growing and fishing zones, pens, auto-slaughter, each pawn's area, master,
 /// care, work priorities and schedule. Lists the game fills when a window opens are left out until they say something.</summary>
 static IEnumerable<(string label, string value)> PlainSettings() {
  foreach (var map in Find.Maps.OrderBy(x => x.uniqueID)) {
   string m = "settings.map" + map.uniqueID + ".";
   foreach (var zone in map.zoneManager.AllZones.OrderBy(z => z.ID)) {
    if (zone is Zone_Growing grow) yield return (m + "growing." + zone.ID, grow.GetPlantDefToGrow()?.defName + "," + grow.allowSow + "," + grow.allowCut);
    else if (zone.GetType().Name == "Zone_Fishing") yield return (m + "fishing." + zone.ID, string.Join(",", fishingFields.Select(f => Convert.ToString(f.GetValue(zone), System.Globalization.CultureInfo.InvariantCulture))));
   }
   foreach (var b in map.listerBuildings.allBuildingsColonist.OrderBy(x => x.thingIDNumber))
    if (b.TryGetComp<CompAnimalPenMarker>() is CompAnimalPenMarker pen)
     yield return (m + "pen." + b.thingIDNumber, pen.label + "," + string.Join("+", penFilter(pen).AllowedThingDefs.Select(d => d.defName).OrderBy(n => n, StringComparer.Ordinal)));
   foreach (var c in slaughterConfigs(map.autoSlaughterManager).Where(c => c.animal != null).OrderBy(c => c.animal.defName, StringComparer.Ordinal)) {
    if (c.maxTotal < 0 && c.maxMales < 0 && c.maxMalesYoung < 0 && c.maxFemales < 0 && c.maxFemalesYoung < 0 && !c.allowSlaughterPregnant && !c.allowSlaughterBonded) continue;
    yield return (m + "slaughter." + c.animal.defName, c.maxTotal + "," + c.maxMales + "," + c.maxMalesYoung + "," + c.maxFemales + "," + c.maxFemalesYoung + "," + c.allowSlaughterPregnant + "," + c.allowSlaughterBonded);
   }
   foreach (var held in LocalEditWatcher.Held(map).OrderBy(p => p.thingIDNumber)) yield return (m + "held." + held.thingIDNumber, ((int)held.playerSettings.medCare).ToString());
   foreach (var p in map.mapPawns.AllPawns.Where(p => p.Faction == Faction.OfPlayer || p.HostFaction == Faction.OfPlayer).OrderBy(p => p.thingIDNumber)) {
    var sb = new StringBuilder();
    if (p.playerSettings is Pawn_PlayerSettings s) {
     sb.Append((int)s.medCare).Append(',').Append((int)s.hostilityResponse).Append(',').Append(s.selfTend).Append(',').Append(s.followDrafted).Append(',').Append(s.followFieldwork).Append(',').Append(s.Master?.thingIDNumber ?? -1);
     var areas = allowedAreas(s);
     if (areas != null) foreach (var a in areas.Where(a => a.Key != null && a.Value != null).OrderBy(a => a.Key.uniqueID)) sb.Append(",a").Append(a.Key.uniqueID).Append(':').Append(a.Value.ID);
    }
    var work = p.workSettings == null ? null : workPriorities(p.workSettings);
    if (work != null) sb.Append(",w").Append(string.Join("", DefDatabase<WorkTypeDef>.AllDefsListForReading.Select(w => work[w].ToString())));
    if (p.timetable?.times is List<TimeAssignmentDef> hours) sb.Append(",t").Append(string.Join("+", hours.Select(h => h?.defName ?? "-")));
    yield return (m + "pawn." + p.thingIDNumber, sb.ToString());
   }
  }
 }

 /// <summary>The objects behind the settings digest: the breakdown's label, the object and what goes before its hash.</summary>
 internal static IEnumerable<(string label, object root, string prefix)> SettingsObjects() {
  foreach (var map in Find.Maps) {
   string m = "settings.map" + map.uniqueID + ".";
   foreach (var zone in map.zoneManager.AllZones.OfType<Zone_Stockpile>()) yield return (m + "stockpile." + zone.ID + " " + zone.label, zone.settings, "");
   int g = 0;
   foreach (var group in map.storageGroups.StorageGroupsForReading) { if (group.GetStoreSettings() is StorageSettings gs) yield return (m + "storagegroup." + g, gs, ""); g++; }
   foreach (var b in map.listerBuildings.allBuildingsColonist) {
    if (b is IStoreSettingsParent store && store.GetStoreSettings() is StorageSettings ss) yield return (m + "storage." + b.thingIDNumber + " " + b.def.defName, ss, "");
    if (b is IBillGiver giver && giver.BillStack != null) { int i = 0; foreach (var bill in giver.BillStack.Bills) yield return (m + "bill." + b.thingIDNumber + "." + i++ + " " + bill.recipe.defName, bill, ""); }
   }
  }
  foreach (var kind in new[] { "apparel", "food", "drug", "reading" }) foreach (var p in EditAddress.Policies(kind) ?? Enumerable.Empty<Policy>()) yield return ("settings.policy." + kind + "." + p.id + " " + p.label, p, p.id + ":");
 }

 internal static string Hash(object root) {
  var state = Take(root);
  var sb = new StringBuilder();
  foreach (var entry in state.OrderBy(e => e.Key, StringComparer.Ordinal)) sb.Append(entry.Key).Append('=').Append(entry.Value).Append(';');
  return SyncDigest.Combine(new[] { sb.ToString() });
 }
}

/// <summary>
/// D-06 (native windows): while a native window or tab that edits shared settings is drawn, the
/// object it edits is recorded before and compared after. Every difference is undone locally and sent
/// as one <see cref="ActionKind.Edit"/> command, which every peer applies at the same tick. This makes
/// the bill details dialog, the bills tab toggles, the storage tab (priority, item filter) and the
/// apparel, food, drug and reading policy dialogs work in co-op, on the host and on guests alike.
/// </summary>
/// <summary>
/// A storage edit made in a watched window is applied locally, recorded and undone at once; the shared command
/// then applies it on every peer. RimWorld reacts to every storage change right away
/// (StorageSettings.TryNotifyChanged → Notify_SettingsChanged → ListerHaulables.Notify_SlotGroupChanged, which
/// re-checks every stored thing and removes haul designations), so the local edit and its undo re-sorted the
/// hauling state of the editing player only: pawns then hauled differently (a HaulToCell desync right after a
/// stockpile filter change). Those notifications are skipped for the local edit and its undo; the shared
/// command sends them on every peer.
/// </summary>
[HarmonyPatch(typeof(StorageSettings), "TryNotifyChanged")]
static class SilentLocalStorageEditPatch {
 static bool Prefix() => Session.InSimulation || !(EditState.Reverting || (EditWatch.Depth > 0 && EditWatch.Active));
}

internal static class EditWatch {
 /// <summary>Set while a watched window draws: item filters may be edited there.</summary>
 internal static int Depth;

 internal sealed class Scope { public readonly List<(object root, string address, Dictionary<string, string> before)> Roots = new List<(object, string, Dictionary<string, string>)>(); public Scope? Previous; }

 /// <summary>The innermost watched window being drawn: a window it opens (a float menu, a slider) edits the same objects.</summary>
 internal static Scope? Drawing;
 static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Window, object[]> children = new System.Runtime.CompilerServices.ConditionalWeakTable<Window, object[]>();

 /// <summary>WindowStack.Add: a window opened while a watched one draws inherits what it edits.
 /// (The bill dialog's "repeat mode" menu sets the bill's mode from the menu's own window.)</summary>
 internal static void OnAdd(Window window) {
  var current = Drawing;
  if (current == null || current.Roots.Count == 0 || !Active) return;
  if (OwnCode.Is(window.GetType().Assembly) || children.TryGetValue(window, out _)) return;
  children.Add(window, current.Roots.Select(r => r.root).ToArray());
 }

 /// <summary>Around a child window's contents, on input events only: its edits become commands like its parent's.</summary>
 internal static Scope? BeginChild(Window window) {
  if (!children.TryGetValue(window, out var roots)) return null;
  var type = UnityEngine.Event.current?.type;
  if (type != UnityEngine.EventType.MouseDown && type != UnityEngine.EventType.MouseUp && type != UnityEngine.EventType.KeyDown && type != UnityEngine.EventType.KeyUp && type != UnityEngine.EventType.MouseDrag) return null;
  return Begin(roots);
 }

 /// <summary>Player input only: never while a game loads (a host reload builds a new Game, whose
 /// constructor makes the starting policies) or while any other long event runs.</summary>
 internal static bool Active => Session.LockstepInputActive && Session.DraftDepth == 0 && !Session.InSimulation && !Session.ApplyingNativeSnapshot && !LongEventHandler.AnyEventNowOrWaiting && Current.Game != null;

 internal static Scope? Begin(params object?[] roots) {
  if (!Active) return null;
  var scope = new Scope();
  foreach (var root in roots) {
   if (root == null) continue;
   var address = EditAddress.Of(root);
   if (address == null) continue;
   try { scope.Roots.Add((root, address, EditState.Take(root))); } catch (Exception e) { Log.Warning("[RimCoop] Could not record " + address + ": " + e.Message); }
  }
  Depth++;
  scope.Previous = Drawing;
  Drawing = scope;
  return scope;
 }

 internal static void End(Scope? scope) {
  if (scope == null) return;
  Depth--;
  if (ReferenceEquals(Drawing, scope)) Drawing = scope.Previous;
  foreach (var (root, address, before) in scope.Roots) {
   Dictionary<string, string> after;
   try { after = EditState.Take(root); } catch { continue; }
   // A value that can no longer be written down (a list grown too long, an emptied optional value, an object with no
   // address) would stay changed here only: it is put back.
   var lost = before.Keys.Where(k => k.IndexOf('[') < 0 && !after.ContainsKey(k)).Select(k => new KeyValuePair<string, string>(k, "")).ToList();
   if (lost.Count > 0) { EditState.Revert(root, lost, before); Session.Notify("This change cannot be synchronized in co-op yet; it was not applied"); }
   var changes = EditState.Diff(before, after);
   if (changes.Count == 0) continue;
   EditState.Revert(root, changes, before);
   Queue(address, EditState.AsDeltas(changes, before));
  }
 }

 // A text box or slider keeps writing its value every frame until the command has come back, and a
 // drag writes many values: an edit of the same field is sent at most every 0.25 s, the latest value
 // wins, and a value that was just sent is not sent again.
 sealed class Pending { public string Value = ""; public float SentAt = -10f; public string Sent = ""; public bool Due; }
 static readonly Dictionary<string, Pending> pending = new Dictionary<string, Pending>(StringComparer.Ordinal);
 const float Throttle = 0.25f, Resend = 2f;

 internal static void Queue(string address, List<KeyValuePair<string, string>> changes) {
  float now = UnityEngine.Time.realtimeSinceStartup;
  var send = new List<KeyValuePair<string, string>>();
  foreach (var c in changes) {
   bool delta = c.Value.StartsWith(EditState.Delta, StringComparison.Ordinal);
   if (delta) { send.Add(c); continue; }
   string key = address + "\n" + c.Key;
   if (!pending.TryGetValue(key, out var p)) pending[key] = p = new Pending();
   p.Value = c.Value;
   if (p.Sent == c.Value && now - p.SentAt < Resend) { p.Due = false; continue; }
   if (now - p.SentAt < Throttle) { p.Due = true; continue; }
   p.Sent = c.Value; p.SentAt = now; p.Due = false;
   send.Add(c);
  }
  if (send.Count > 0) Submit(address, send);
 }

 /// <summary>Called once per frame: sends throttled edits whose wait is over.</summary>
 internal static void Flush() {
  if (pending.Count == 0) return;
  float now = UnityEngine.Time.realtimeSinceStartup;
  foreach (var group in pending.Where(e => e.Value.Due && now - e.Value.SentAt >= Throttle).GroupBy(e => e.Key.Substring(0, e.Key.IndexOf('\n'))).ToList()) {
   var send = new List<KeyValuePair<string, string>>();
   foreach (var e in group) { e.Value.Due = false; e.Value.Sent = e.Value.Value; e.Value.SentAt = now; send.Add(new KeyValuePair<string, string>(e.Key.Substring(e.Key.IndexOf('\n') + 1), e.Value.Value)); }
   Submit(group.Key, send);
  }
  foreach (var stale in pending.Where(e => !e.Value.Due && now - e.Value.SentAt > 10f).Select(e => e.Key).ToList()) pending.Remove(stale);
 }

 internal static void Submit(string address, List<KeyValuePair<string, string>> changes, int op = 0, string extra = "") {
  string map = MapOf(address);
  // Several commands when the changes are long (big filter changes are already split into parts).
  var part = new List<KeyValuePair<string, string>>();
  int length = 0;
  foreach (var c in changes) {
   int size = Wire.TextBytes(c.Key) + Wire.TextBytes(c.Value) + 2;
   if (part.Count > 0 && length + size > 7000) { Send(address, part, op, extra, map); part = new List<KeyValuePair<string, string>>(); length = 0; }
   part.Add(c); length += size;
  }
  if (part.Count > 0 || changes.Count == 0) Send(address, part, op, extra, map);
 }

 static void Send(string address, List<KeyValuePair<string, string>> changes, int op, string extra, string map) {
  string packed = EditState.Pack(changes);
  if (Wire.TextBytes(packed) > 7900) { Session.Notify("This change is too large to synchronize at once; change fewer items at a time"); return; }
  Session.SubmitLockstep(ActionKind.Edit, 0, value: op, def: address, stuff: extra, mapId: map, option: packed);
 }

 static string MapOf(string address) {
  var o = EditAddress.Resolve(address);
  Map? map = o switch { AutoSlaughterManager m => Find.Maps.FirstOrDefault(x => x.autoSlaughterManager == m), Thing t => t.MapHeld, Zone z => z.Map, Area a => a.Map, StorageGroup g => g.Map, Bill b => (b.billStack?.billGiver as Thing)?.MapHeld, StorageSettings s => (s.owner as Thing)?.MapHeld ?? (s.owner as Zone)?.Map ?? (s.owner as StorageGroup)?.Map, ThingComp c => c.parent?.MapHeld, MapComponent mc => mc.map, Gene g => g.pawn?.MapHeld, _ => null };
  return (map ?? Find.CurrentMap ?? Find.AnyPlayerHomeMap)?.uniqueID.ToString() ?? "";
 }

 /// <summary>What the in-game storyteller page does when it closes: a new storyteller rebuilds its
 /// comps, a difficulty change recaches which build costs depend on difficulty.</summary>
 static void AfterStorytellerEdit(Storyteller storyteller, List<KeyValuePair<string, string>> changes) {
  if (changes.Any(c => c.Key == "def")) storyteller.Notify_DefChanged();
  foreach (var def in DefDatabase<ThingDef>.AllDefsListForReading) def.costListForDifficulty?.RecacheApplies();
 }

 // ---- command ops ----
 internal enum Op { Fields = 0, Rename = 1, NewPolicy = 2, DeletePolicy = 3, DefaultPolicy = 4, NewStorageGroup = 5 }

 /// <summary>Runs an <see cref="ActionKind.Edit"/> command (inside the shared simulation).</summary>
 internal static string? Apply(Intent c) {
  switch ((Op)c.Value) {
   case Op.Fields: {
    var root = EditAddress.Resolve(c.Def);
    if (root == null) return "The edited object no longer exists";
    var changes = EditState.Unpack(c.Option);
    try { EditState.Apply(root, changes); } catch (Exception e) { return "Edit not applied: " + e.Message; }
    if (root is AutoSlaughterManager slaughter) slaughter.Notify_ConfigChanged();
    if (root is Storyteller storyteller) AfterStorytellerEdit(storyteller, changes);
    // "Paused, enough fish" follows from the settings and the stock: every peer works it out at this tick.
    if (root is Zone_Fishing fishing) fishing.RecheckPausedDueToResourceCount();
    if (root is Pawn_PsychicEntropyTracker entropy) PsyfocusGizmo.Refresh(entropy);
    // The architect's style choice: the remembered styles of things are dropped for everyone, not only for who chose.
    if (root is IdeoManager) ArchitectStyles.Forget();
    return null;
   }
   case Op.Rename: {
    if (!(EditAddress.Resolve(c.Def) is IRenameable renameable)) return "The renamed object no longer exists";
    renameable.RenamableLabel = c.Option;
    return null;
   }
   case Op.NewStorageGroup: {
    // What the storage tab's "new linked group" dialog does when its name is accepted.
    if (!(EditAddress.Resolve(c.Def) is IStorageGroupMember member) || member.Map == null) return "The edited object no longer exists";
    var group = member.Map.storageGroups.NewGroup(null);
    group.RenamableLabel = c.Option;
    group.InitFrom(member);
    StorageGroupUtility.SetStorageGroup(member, group, true);
    return null;
   }
   case Op.NewPolicy: {
    var made = NewPolicy(c.Def);
    if (made == null) return "Unknown policy kind";
    if (!string.IsNullOrEmpty(c.Stuff)) {
     if (!(EditAddress.Resolve(c.Stuff) is Policy source)) return "The copied policy no longer exists";
     made.CopyFrom(source);
    }
    return null;
   }
   case Op.DeletePolicy: {
    if (!(EditAddress.Resolve(c.Def) is Policy p)) return "The policy no longer exists";
    var report = p switch {
     ApparelPolicy a => Current.Game.outfitDatabase.TryDelete(a),
     FoodPolicy f => Current.Game.foodRestrictionDatabase.TryDelete(f),
     DrugPolicy d => Current.Game.drugPolicyDatabase.TryDelete(d),
     ReadingPolicy r => Current.Game.readingPolicyDatabase.TryDelete(r),
     _ => AcceptanceReport.WasRejected,
    };
    return report.Accepted ? null : string.IsNullOrEmpty(report.Reason) ? "The policy cannot be deleted" : report.Reason;
   }
   case Op.DefaultPolicy: {
    switch (EditAddress.Resolve(c.Def)) {
     case ApparelPolicy a: Current.Game.outfitDatabase.SetDefault(a); return null;
     case FoodPolicy f: Current.Game.foodRestrictionDatabase.SetDefault(f); return null;
     case DrugPolicy d: Current.Game.drugPolicyDatabase.SetDefault(d); return null;
     case ReadingPolicy r: Current.Game.readingPolicyDatabase.SetDefault(r); return null;
     default: return "The policy no longer exists";
    }
   }
   default: return "Unknown edit";
  }
 }

 static Policy? NewPolicy(string kind) {
  PolicyCreation.Allowed = true;
  try {
   return kind switch {
    "apparel" => Current.Game.outfitDatabase.MakeNewOutfit(),
    "food" => Current.Game.foodRestrictionDatabase.MakeNewFoodRestriction(),
    "drug" => Current.Game.drugPolicyDatabase.MakeNewDrugPolicy(),
    "reading" => Current.Game.readingPolicyDatabase.MakeNewReadingPolicy(),
    _ => null,
   };
  } finally { PolicyCreation.Allowed = false; }
 }
}

// ---- watched windows ----------------------------------------------------------------------

/// <summary>
/// A window opened by a watched one (a float menu, a slider) edits the same objects: it inherits them when it is
/// added and is watched while it handles input. RimCoop Connector does the same inside its own window watch; its
/// inner recording takes the change first, and this one then finds nothing left to send.
/// </summary>
[HarmonyPatch(typeof(WindowStack), nameof(WindowStack.Add))]
static class ChildWindowAddPatch {
 static void Postfix(Window window) { if (window != null) EditWatch.OnAdd(window); }
}

[HarmonyPatch(typeof(Window), "InnerWindowOnGUI")]
static class ChildWindowContentsPatch {
 static void Prefix(Window __instance, out EditWatch.Scope? __state) => __state = EditWatch.BeginChild(__instance);
 static void Finalizer(EditWatch.Scope? __state) => EditWatch.End(__state);
}

[HarmonyPatch(typeof(Dialog_BillConfig), nameof(Dialog_BillConfig.DoWindowContents))]
static class BillConfigEditPatch {
 static readonly AccessTools.FieldRef<Dialog_BillConfig, Bill_Production> bill = AccessTools.FieldRefAccess<Dialog_BillConfig, Bill_Production>("bill");
 static void Prefix(Dialog_BillConfig __instance, out EditWatch.Scope? __state) => __state = EditWatch.Begin(bill(__instance));
 static void Finalizer(EditWatch.Scope? __state) => EditWatch.End(__state);
}

[HarmonyPatch(typeof(ITab_Bills), "FillTab")]
static class BillsTabEditPatch {
 static readonly MethodInfo selTable = AccessTools.PropertyGetter(typeof(ITab_Bills), "SelTable");
 static void Prefix(ITab_Bills __instance, out EditWatch.Scope? __state) {
  __state = null;
  if (!EditWatch.Active) return;
  var table = selTable.Invoke(__instance, null) as Building_WorkTable;
  __state = EditWatch.Begin(table?.billStack.Bills.Cast<object>().ToArray() ?? new object[0]);
 }
 static void Finalizer(EditWatch.Scope? __state) => EditWatch.End(__state);
}

/// <summary>A bill's own row outside a work table's tab: the health tab's operations, whose "suspend" button writes
/// the bill's field directly.</summary>
[HarmonyPatch(typeof(Bill), nameof(Bill.DoInterface))]
static class BillRowEditPatch {
 static void Prefix(Bill __instance, out EditWatch.Scope? __state) =>
  __state = EditWatch.Active && !(__instance.billStack?.billGiver is Building_WorkTable) ? EditWatch.Begin(__instance) : null;
 static void Finalizer(EditWatch.Scope? __state) => EditWatch.End(__state);
}

[HarmonyPatch(typeof(ITab_Storage), "FillTab")]
static class StorageTabEditPatch {
 static readonly MethodInfo selParent = AccessTools.PropertyGetter(typeof(ITab_Storage), "SelStoreSettingsParent");
 static void Prefix(ITab_Storage __instance, out EditWatch.Scope? __state) {
  __state = null;
  if (!EditWatch.Active) return;
  var parent = selParent.Invoke(__instance, null) as IStoreSettingsParent;
  __state = EditWatch.Begin(parent?.GetStoreSettings());
 }
 static void Finalizer(EditWatch.Scope? __state) => EditWatch.End(__state);
}

/// <summary>
/// Health card of a pawn that is not on a map (a caravan's health tab, a carried pawn): medical care and
/// self-tend. For pawns on a map ColonyInput compares these settings itself.
/// </summary>
[HarmonyPatch(typeof(HealthCardUtility), nameof(HealthCardUtility.DrawPawnHealthCard))]
static class OffMapHealthCardEditPatch {
 static void Prefix(Pawn pawn, out EditWatch.Scope? __state) => __state = EditWatch.Active && pawn != null && !pawn.Spawned ? EditWatch.Begin(pawn.playerSettings) : null;
 static void Finalizer(EditWatch.Scope? __state) => EditWatch.End(__state);
}

/// <summary>Caravan health tab: the "carry if sick" checkbox of each row.</summary>
[HarmonyPatch(typeof(RimWorld.Planet.WITab_Caravan_Health), "DoRow", new[] { typeof(UnityEngine.Rect), typeof(Pawn) })]
static class CaravanHealthRowEditPatch {
 static void Prefix(Pawn p, out EditWatch.Scope? __state) => __state = EditWatch.Active ? EditWatch.Begin(p.health) : null;
 static void Finalizer(EditWatch.Scope? __state) => EditWatch.End(__state);
}

/// <summary>Character card: the mark "to be executed" on a guilty colonist.</summary>
[HarmonyPatch(typeof(CharacterCardUtility), nameof(CharacterCardUtility.DrawCharacterCard))]
static class GuiltMarkEditPatch {
 static void Prefix(Pawn pawn, out EditWatch.Scope? __state) => __state = EditWatch.Active ? EditWatch.Begin(pawn?.guilt) : null;
 static void Finalizer(EditWatch.Scope? __state) => EditWatch.End(__state);
}

/// <summary>
/// Fishing zone tab (Odyssey): repeat mode, counts, pause and the population to keep. The repeat mode menu
/// is its own window and inherits the zone (<see cref="EditWatch.OnAdd"/>).
/// </summary>
[HarmonyPatch(typeof(ITab_Fishing), "FillTab")]
static class FishingTabEditPatch {
 static void Prefix(ITab_Fishing __instance, out EditWatch.Scope? __state) => __state = EditWatch.Active ? EditWatch.Begin(__instance.SelZone) : null;
 static void Finalizer(EditWatch.Scope? __state) => EditWatch.End(__state);
}

/// <summary>Mechs table, "auto repair" column: the checkbox writes the comp's field.</summary>
[HarmonyPatch(typeof(PawnColumnWorker_AutoRepair), nameof(PawnColumnWorker_AutoRepair.DoCell))]
static class AutoRepairColumnEditPatch {
 static void Prefix(Pawn pawn, out EditWatch.Scope? __state) => __state = EditWatch.Active ? EditWatch.Begin(pawn.GetComp<CompMechRepairable>()) : null;
 static void Finalizer(EditWatch.Scope? __state) => EditWatch.End(__state);
}

/// <summary>Study notes tab (Anomaly): its "study" checkbox writes the comp's field (the button of the same name is a command).</summary>
[HarmonyPatch(typeof(ITab_StudyNotes), "FillTab")]
static class StudyNotesEditPatch {
 static readonly MethodInfo studied = AccessTools.PropertyGetter(typeof(ITab_StudyNotes), "StudiableThing");
 static void Prefix(ITab_StudyNotes __instance, out EditWatch.Scope? __state) =>
  __state = EditWatch.Active ? EditWatch.Begin((studied.Invoke(__instance, null) as Thing)?.TryGetComp<CompStudiable>()) : null;
 static void Finalizer(EditWatch.Scope? __state) => EditWatch.End(__state);
}

/// <summary>Policy dialogs: the selected policy's contents (each dialog draws them in DoContentsRect).</summary>
[HarmonyPatch]
static class PolicyContentsEditPatch {
 static IEnumerable<MethodBase> TargetMethods() {
  foreach (var t in new[] { typeof(Dialog_ManageApparelPolicies), typeof(Dialog_ManageFoodPolicies), typeof(Dialog_ManageDrugPolicies), typeof(Dialog_ManageReadingPolicies) }) {
   var m = AccessTools.DeclaredMethod(t, "DoContentsRect");
   if (m != null) yield return m;
  }
 }
 static void Prefix(object __instance, out EditWatch.Scope? __state) {
  __state = null;
  if (!EditWatch.Active) return;
  var selected = AccessTools.Property(__instance.GetType(), "SelectedPolicy")?.GetValue(__instance);
  __state = EditWatch.Begin(selected);
 }
 static void Finalizer(EditWatch.Scope? __state) => EditWatch.End(__state);
}

/// <summary>
/// Creating, deleting and choosing the default policy. Outside the shared simulation the database
/// call becomes a command; the dialog gets a stand-in so it keeps working until the command has run
/// (a stand-in that was then copied from another policy turns the command into "duplicate").
/// </summary>
internal static class PolicyCreation {
 internal static bool Allowed;
 internal static Policy? PendingStandIn;
 internal static string PendingKind = "", PendingCopy = "";
 /// <summary>The policies that existed when a stand-in was made: none of them is the one that was asked for.</summary>
 internal static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Policy, HashSet<int>> Known = new System.Runtime.CompilerServices.ConditionalWeakTable<Policy, HashSet<int>>();

 /// <summary>Only while a policy dialog draws: the game itself makes policies too (starting policies
 /// in the Game constructor, policies from mods and scenarios), and those are never player input.</summary>
 internal static int DialogDepth;
 internal static bool Intercept => DialogDepth > 0 && EditWatch.Active && !Allowed;

 internal static void Flush() {
  if (PendingStandIn == null) return;
  EditWatch.Submit(PendingKind, new List<KeyValuePair<string, string>>(), (int)EditWatch.Op.NewPolicy, PendingCopy);
  PendingStandIn = null; PendingKind = ""; PendingCopy = "";
 }
}

[HarmonyPatch]
static class PolicyNewPatch {
 static IEnumerable<MethodBase> TargetMethods() {
  yield return AccessTools.Method(typeof(OutfitDatabase), nameof(OutfitDatabase.MakeNewOutfit));
  yield return AccessTools.Method(typeof(FoodRestrictionDatabase), nameof(FoodRestrictionDatabase.MakeNewFoodRestriction));
  yield return AccessTools.Method(typeof(DrugPolicyDatabase), nameof(DrugPolicyDatabase.MakeNewDrugPolicy));
  yield return AccessTools.Method(typeof(ReadingPolicyDatabase), nameof(ReadingPolicyDatabase.MakeNewReadingPolicy));
 }
 static bool Prefix(MethodBase __originalMethod, ref Policy __result) {
  if (!PolicyCreation.Intercept) return true;
  PolicyCreation.Flush();
  var type = __originalMethod.DeclaringType;
  string kind = type == typeof(OutfitDatabase) ? "apparel" : type == typeof(FoodRestrictionDatabase) ? "food" : type == typeof(DrugPolicyDatabase) ? "drug" : "reading";
  Policy standIn = kind switch {
   "apparel" => new ApparelPolicy(-1, "…"), "food" => new FoodPolicy(-1, "…"), "drug" => new DrugPolicy(-1, "…"), _ => new ReadingPolicy(-1, "…"),
  };
  PolicyCreation.Known.Add(standIn, new HashSet<int>(EditAddress.Policies(kind)?.Select(x => x.id) ?? Enumerable.Empty<int>()));
  PolicyCreation.PendingStandIn = standIn; PolicyCreation.PendingKind = kind; PolicyCreation.PendingCopy = "";
  __result = standIn;
  Session.Notify("New policy requested; it appears for every player in a moment");
  return false;
 }
}

[HarmonyPatch]
static class PolicyCopyPatch {
 static IEnumerable<MethodBase> TargetMethods() {
  foreach (var t in new[] { typeof(Policy), typeof(ApparelPolicy), typeof(FoodPolicy), typeof(DrugPolicy), typeof(ReadingPolicy) }) {
   var m = AccessTools.DeclaredMethod(t, nameof(Policy.CopyFrom));
   if (m != null && !m.IsAbstract) yield return m;
  }
 }
 static bool Prefix(Policy __instance, Policy other) {
  if (!PolicyCreation.Intercept || !ReferenceEquals(__instance, PolicyCreation.PendingStandIn)) return true;
  PolicyCreation.PendingCopy = EditAddress.Of(other) ?? "";
  return false;
 }
}

[HarmonyPatch]
static class PolicyDeletePatch {
 static IEnumerable<MethodBase> TargetMethods() {
  yield return AccessTools.Method(typeof(OutfitDatabase), nameof(OutfitDatabase.TryDelete));
  yield return AccessTools.Method(typeof(FoodRestrictionDatabase), nameof(FoodRestrictionDatabase.TryDelete));
  yield return AccessTools.Method(typeof(DrugPolicyDatabase), nameof(DrugPolicyDatabase.TryDelete));
  yield return AccessTools.Method(typeof(ReadingPolicyDatabase), nameof(ReadingPolicyDatabase.TryDelete));
 }
 static bool Prefix(object[] __args, ref AcceptanceReport __result) {
  if (!PolicyCreation.Intercept) return true;
  var address = EditAddress.Of(__args[0]);
  if (address == null) { __result = AcceptanceReport.WasRejected; return false; }
  EditWatch.Submit(address, new List<KeyValuePair<string, string>>(), (int)EditWatch.Op.DeletePolicy);
  __result = AcceptanceReport.WasAccepted;
  return false;
 }
}

[HarmonyPatch]
static class PolicyDefaultPatch {
 static IEnumerable<MethodBase> TargetMethods() {
  yield return AccessTools.Method(typeof(OutfitDatabase), nameof(OutfitDatabase.SetDefault));
  yield return AccessTools.Method(typeof(FoodRestrictionDatabase), nameof(FoodRestrictionDatabase.SetDefault));
  yield return AccessTools.Method(typeof(DrugPolicyDatabase), nameof(DrugPolicyDatabase.SetDefault));
  yield return AccessTools.Method(typeof(ReadingPolicyDatabase), nameof(ReadingPolicyDatabase.SetDefault));
 }
 static bool Prefix(object[] __args) {
  if (!PolicyCreation.Intercept) return true;
  var address = EditAddress.Of(__args[0]);
  if (address != null) EditWatch.Submit(address, new List<KeyValuePair<string, string>>(), (int)EditWatch.Op.DefaultPolicy);
  return false;
 }
}

/// <summary>Policy dialogs: the stand-in of a requested policy is replaced by the real one once it exists, and a pending request is sent at the end of the frame.</summary>
[HarmonyPatch]
static class PolicyDialogPatch {
 static IEnumerable<MethodBase> TargetMethods() {
  foreach (var t in new[] { typeof(Dialog_ManageApparelPolicies), typeof(Dialog_ManageFoodPolicies), typeof(Dialog_ManageDrugPolicies), typeof(Dialog_ManageReadingPolicies) })
   yield return AccessTools.Method(t, nameof(Window.DoWindowContents));
 }
 static void Prefix(object __instance, out bool __state) {
  __state = EditWatch.Active;
  if (!__state) return;
  PolicyCreation.DialogDepth++;
  var prop = AccessTools.Property(__instance.GetType(), "SelectedPolicy");
  if (prop?.GetValue(__instance) is Policy p && p.id == -1) {
   var kind = EditAddress.PolicyKind(p);
   PolicyCreation.Known.TryGetValue(p, out var known);
   var newest = kind == null ? null : EditAddress.Policies(kind)?.Where(x => known == null || !known.Contains(x.id)).OrderByDescending(x => x.id).FirstOrDefault();
   // Until the command has run there is nothing new: the stand-in stays, so no other policy gets these edits.
   if (newest != null) prop.SetValue(__instance, newest);
  }
 }
 static Exception? Finalizer(bool __state, Exception? __exception) {
  if (__state) { PolicyCreation.DialogDepth--; PolicyCreation.Flush(); }
  return __exception;
 }
}

internal enum RenameHook { None, Local, Handled }

/// <summary>A mod's renameable thing that has no address (RimCoop Connector): renamed locally, or sent by its support.</summary>
internal static class RenameHooks {
 internal static readonly List<Func<object, string, RenameHook>> All = new List<Func<object, string, RenameHook>>();
 internal static RenameHook Run(object target, string name) {
  foreach (var hook in All) { var result = hook(target, name); if (result != RenameHook.None) return result; }
  return RenameHook.None;
 }
}

/// <summary>Rename dialogs (zones, areas, policies, bills, storage, pens, gravships): the new name is a command.</summary>
[HarmonyPatch]
static class RenameEditPatch {
 static IEnumerable<MethodBase> TargetMethods() {
  var baseType = typeof(Dialog_RenameZone).BaseType!.GetGenericTypeDefinition();
  var shared = AccessTools.DeclaredMethod(typeof(Dialog_RenameZone).BaseType, "OnRenamed");
  if (shared != null) yield return shared;
  foreach (var type in GenTypes.AllSubclasses(typeof(Window)).Where(t => !t.IsAbstract && Inherits(t, baseType))) {
   var m = AccessTools.DeclaredMethod(type, "OnRenamed");
   if (m != null) yield return m;
  }
 }
 static bool Inherits(Type t, Type generic) { for (var x = t; x != null; x = x.BaseType) if (x.IsGenericType && x.GetGenericTypeDefinition() == generic) return true; return false; }
 static readonly Dictionary<Type, FieldInfo?> renaming = new Dictionary<Type, FieldInfo?>();
 static readonly AccessTools.FieldRef<Dialog_RenameBuildingStorage_CreateNew, IStorageGroupMember> createBuilding = AccessTools.FieldRefAccess<Dialog_RenameBuildingStorage_CreateNew, IStorageGroupMember>("building");

 static bool Prefix(object __instance, string name) {
  if (!EditWatch.Active) return true;
  if (__instance is Dialog_RenameBuildingStorage_CreateNew create) {
   var member = createBuilding(create) as Thing;
   var memberAddress = EditAddress.Of(member);
   if (memberAddress == null) { Session.Notify("Creating linked storage groups is not synchronized in co-op yet"); return false; }
   Session.SubmitLockstep(ActionKind.Edit, 0, value: (int)EditWatch.Op.NewStorageGroup, def: memberAddress, mapId: member!.MapHeld?.uniqueID.ToString() ?? "", option: name);
   return false;
  }
  var type = __instance.GetType();
  if (!renaming.TryGetValue(type, out var field)) renaming[type] = field = AccessTools.Field(type, "renaming");
  var target = field?.GetValue(__instance);
  if (target != null) switch (RenameHooks.Run(target, name)) { case RenameHook.Local: return true; case RenameHook.Handled: return false; }
  var address = EditAddress.Of(target);
  if (address == null) { Session.Notify("Renaming this is not synchronized in co-op yet"); return false; }
  Session.SubmitLockstep(ActionKind.Edit, 0, value: (int)EditWatch.Op.Rename, def: address, mapId: Find.CurrentMap?.uniqueID.ToString() ?? "", option: name);
  return false;
 }
}

[HarmonyPatch]
static class PenTabEditPatch {
 static IEnumerable<MethodBase> TargetMethods() {
  foreach (var t in GenTypes.AllSubclasses(typeof(ITab_PenBase))) {
   var m = AccessTools.DeclaredMethod(t, "FillTab");
   if (m != null && !m.IsAbstract) yield return m;
  }
 }
 static void Prefix(ITab_PenBase __instance, out EditWatch.Scope? __state) => __state = EditWatch.Active ? EditWatch.Begin(__instance.SelectedCompAnimalPenMarker) : null;
 static void Finalizer(EditWatch.Scope? __state) => EditWatch.End(__state);
}

/// <summary>Wind turbine tab: auto-cut options and the plant filter (CompAutoCut) are recorded like other native windows.</summary>
[HarmonyPatch(typeof(ITab_WindTurbineAutoCut), "FillTab")]
static class WindTurbineAutoCutEditPatch {
 static void Prefix(ITab_WindTurbineAutoCut __instance, out EditWatch.Scope? __state) => __state = EditWatch.Active ? EditWatch.Begin(__instance.AutoCut) : null;
 static void Finalizer(EditWatch.Scope? __state) => EditWatch.End(__state);
}

/// <summary>Entity tab (Anomaly): the containment mode (study, extract bioferrite, …) is written directly to the held entity's comp.</summary>
[HarmonyPatch(typeof(ITab_Entity), "FillTab")]
static class EntityTabEditPatch {
 static readonly MethodInfo? selPawn = AccessTools.DeclaredPropertyGetter(typeof(ITab_Entity), "SelPawn") ?? AccessTools.PropertyGetter(typeof(ITab), "SelPawn");
 static void Prefix(ITab_Entity __instance, out EditWatch.Scope? __state) {
  __state = null;
  if (!EditWatch.Active || selPawn == null) return;
  __state = EditWatch.Begin((selPawn.Invoke(__instance, null) as Pawn)?.GetComp<CompHoldingPlatformTarget>());
 }
 static void Finalizer(EditWatch.Scope? __state) => EditWatch.End(__state);
}

/// <summary>
/// Genepack holder tab (Biotech): the "load this genepack" checkbox of a row writes the genepack's target
/// container and the container's list of genepacks to load. Both are recorded around the row; the list
/// is a list of things, so collections are recorded for this scope.
/// </summary>
[HarmonyPatch(typeof(ITab_ContentsGenepackHolder), "DoRow")]
static class GenepackRowEditPatch {
 static readonly MethodInfo? container = AccessTools.PropertyGetter(typeof(ITab_ContentsGenepackHolder), "ContainerThing");
 static void Prefix(ITab_ContentsGenepackHolder __instance, object[] __args, out EditWatch.Scope? __state) {
  __state = null;
  if (!EditWatch.Active) return;
  var genepack = __args.OfType<Genepack>().FirstOrDefault();
  var comp = (container?.Invoke(__instance, null) as ThingWithComps)?.GetComp<CompGenepackContainer>();
  if (genepack == null && comp == null) return;
  bool old = EditState.Collections;
  EditState.Collections = true;
  try { __state = EditWatch.Begin(genepack, comp); } finally { EditState.Collections = old; }
 }
 static void Finalizer(EditWatch.Scope? __state) {
  if (__state == null) return;
  bool old = EditState.Collections;
  EditState.Collections = true;
  try { EditWatch.End(__state); } finally { EditState.Collections = old; }
 }
}

/// <summary>"Allow all genepacks" above the rows of the same tab: it writes the container and empties its load list.</summary>
[HarmonyPatch(typeof(ITab_ContentsGenepackHolder), "DoItemsLists")]
static class GenepackAllowAllEditPatch {
 static readonly MethodInfo? container = AccessTools.PropertyGetter(typeof(ITab_ContentsGenepackHolder), "ContainerThing");
 static void Prefix(ITab_ContentsGenepackHolder __instance, out EditWatch.Scope? __state) {
  __state = null;
  if (!EditWatch.Active || !(container?.Invoke(__instance, null) is CompGenepackContainer comp)) return;
  bool old = EditState.Collections;
  EditState.Collections = true;
  try { __state = EditWatch.Begin(comp); } finally { EditState.Collections = old; }
 }
 static void Finalizer(EditWatch.Scope? __state) {
  if (__state == null) return;
  bool old = EditState.Collections;
  EditState.Collections = true;
  try { EditWatch.End(__state); } finally { EditState.Collections = old; }
 }
}

[HarmonyPatch(typeof(Dialog_AutoSlaughter), nameof(Dialog_AutoSlaughter.DoWindowContents))]
static class AutoSlaughterEditPatch {
 static readonly AccessTools.FieldRef<Dialog_AutoSlaughter, Map> map = AccessTools.FieldRefAccess<Dialog_AutoSlaughter, Map>("map");
 static void Prefix(Dialog_AutoSlaughter __instance, out EditWatch.Scope? __state) => __state = EditWatch.Active ? EditWatch.Begin(map(__instance)?.autoSlaughterManager) : null;
 static void Finalizer(EditWatch.Scope? __state) => EditWatch.End(__state);
}

/// <summary>Mech recharge thresholds of a control group (Biotech): the window writes the range directly.</summary>
[HarmonyPatch(typeof(Dialog_RechargeSettings), nameof(Dialog_RechargeSettings.DoWindowContents))]
static class RechargeSettingsEditPatch {
 static readonly AccessTools.FieldRef<Dialog_RechargeSettings, MechanitorControlGroup> group = AccessTools.FieldRefAccess<Dialog_RechargeSettings, MechanitorControlGroup>("controlGroup");
 static void Prefix(Dialog_RechargeSettings __instance, out EditWatch.Scope? __state) => __state = EditWatch.Active ? EditWatch.Begin(group(__instance)) : null;
 static void Finalizer(EditWatch.Scope? __state) => EditWatch.End(__state);
}

/// <summary>Quest reward preferences per faction (royal favor / goodwill): checkboxes write the faction directly.</summary>
[HarmonyPatch(typeof(Dialog_RewardPrefsConfig), nameof(Dialog_RewardPrefsConfig.DoWindowContents))]
static class RewardPrefsEditPatch {
 static void Prefix(out EditWatch.Scope? __state) => __state = EditWatch.Active ? EditWatch.Begin(Find.FactionManager.AllFactionsListForReading.Where(f => !f.IsPlayer).Cast<object>().ToArray()) : null;
 static void Finalizer(EditWatch.Scope? __state) => EditWatch.End(__state);
}

/// <summary>
/// Fields the game's own windows write directly, watched as a whole object: a colonist's or animal's
/// player settings (master, follow drafted / field work, animal dig/forage, release), a prisoner's or
/// slave's guest state (interaction mode, extra interactions, ideoligion to convert to) and the
/// storyteller with its difficulty. After every step batch the objects are recorded; a difference in a
/// later frame can only come from this player's interface, so it is put back and sent as an Edit
/// command that every peer applies at the same tick. Fields handled by their own commands or changed
/// only by the simulation are left out.
/// </summary>
internal static class FieldWatcher {
 /// <summary>The slave tab writes "execute" first and asks "Are you sure?" afterwards (for a slave of a faction that is
 /// not hostile), so the order went out before the answer. The choice is put back at once, by the window's own Cancel,
 /// and written again only when the player confirms: the watcher sends it then.</summary>
 [HarmonyPatch(typeof(WindowStack), nameof(WindowStack.Add))]
 static class SlaveExecutionConfirmPatch {
  static void Prefix(Window window) {
   if (!EditWatch.Active || !(window is Dialog_MessageBox box) || box.buttonBAction == null) return;
   var method = box.buttonBAction.Method;
   if (method.DeclaringType?.DeclaringType != typeof(ITab_Pawn_Visitor) || !method.Name.Contains("DoSlaveTab")) return;
   var owner = box.buttonBAction.Target;
   var tab = owner == null ? null : AccessTools.Field(owner.GetType(), "<>4__this")?.GetValue(owner) as ITab_Pawn_Visitor;
   var guest = tab == null ? null : (AccessTools.PropertyGetter(typeof(ITab), "SelPawn").Invoke(tab, null) as Pawn)?.guest;
   if (guest == null) return;
   var chosen = guest.slaveInteractionMode;
   box.buttonBAction();
   var confirm = box.buttonAAction;
   box.buttonAAction = () => { guest.slaveInteractionMode = chosen; LocalEditWatcher.NoteInput(); confirm?.Invoke(); };
  }
 }

 sealed class Root { public object Obj = null!; public string Address = ""; public HashSet<string> Ignore = null!; public Dictionary<string, string> Before = null!; }
 static List<Root> roots = new List<Root>();
 static List<Root> spare = new List<Root>();
 // Record runs after every frame with a step: each object keeps its record and its address, so nothing is made anew.
 static readonly Dictionary<object, Root> known = new Dictionary<object, Root>(new SameObject());
 static readonly Dictionary<string, string> scratch = new Dictionary<string, string>(StringComparer.Ordinal);
 sealed class SameObject : IEqualityComparer<object> {
  public new bool Equals(object a, object b) => ReferenceEquals(a, b);
  public int GetHashCode(object o) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o);
 }

 static readonly HashSet<string> SettingsIgnore = new HashSet<string>(StringComparer.Ordinal) { "medCare", "hostilityResponse", "selfTend", "displayOrder", "joinTick", "pawn" };
 static readonly HashSet<string> GuestIgnore = new HashSet<string>(StringComparer.Ordinal) {
  "pawn", "resistance", "will", "lastRecruiterName", "lastRecruiterOpinion", "hasOpinionOfLastRecruiter", "ticksWhenAllowedToEscapeAgain", "lastPrisonBreakTicks",
  "spotToWaitInsteadOfEscaping", "everParticipatedInPrisonBreak", "getRescuedThoughtOnUndownedBecauseOfPlayer", "leftAfterRescue", "everEnslaved",
 };
 static readonly HashSet<string> IdeoManagerIgnore = new HashSet<string>(typeof(IdeoManager).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Select(f => f.Name).Where(n => n != "selectedStyleCategories"), StringComparer.Ordinal);
 static readonly HashSet<string> StorytellerIgnore = new HashSet<string>(StringComparer.Ordinal) {
  "lastIncidentTick", "lastQuestGiverTraderTick", "debugStringCached", "recentAnomalyIncidentFactor", "anomalyThreatsActiveFraction", "anomalyThreatsInactiveFraction",
 };

 static IEnumerable<(object obj, HashSet<string> ignore)> Watched() {
  if (Find.Storyteller != null) yield return (Find.Storyteller, StorytellerIgnore);
  // The architect's building style choice (Ideology): a list on the ideoligion manager.
  if (ModsConfig.IdeologyActive && Find.IdeoManager != null) yield return (Find.IdeoManager, IdeoManagerIgnore);
  foreach (var map in Find.Maps)
   foreach (var p in map.mapPawns.AllPawns) {
    if (p.Faction != Faction.OfPlayer && p.HostFaction != Faction.OfPlayer) continue;
    if (p.playerSettings != null) yield return (p.playerSettings, SettingsIgnore);
    if (p.guest != null && p.HostFaction == Faction.OfPlayer) yield return (p.guest, GuestIgnore);
   }
 }

 internal static void Clear() { roots.Clear(); spare.Clear(); known.Clear(); scratch.Clear(); }

 /// <summary>Records the shared state; called right after a batch is applied.</summary>
 internal static void Record() {
  (roots, spare) = (spare, roots);
  roots.Clear();
  if (Current.Game == null) { Clear(); return; }
  foreach (var (obj, ignore) in Watched()) {
   if (!known.TryGetValue(obj, out var root)) {
    var address = EditAddress.Of(obj);
    if (address == null) continue;
    known[obj] = root = new Root { Obj = obj, Address = address, Ignore = ignore, Before = new Dictionary<string, string>(StringComparer.Ordinal) };
   }
   // Fields that are never compared are not read at all.
   try { EditState.Take(obj, root.Before, ignore); roots.Add(root); }
   catch (Exception e) { Log.WarningOnce("[RimCoop] Could not record " + root.Address + ": " + e.Message, root.Address.GetHashCode()); }
  }
  // Pawns that left are forgotten.
  if (known.Count > roots.Count * 2 + 16) { known.Clear(); foreach (var root in roots) known[root.Obj] = root; }
 }

 /// <summary>Turns local edits made since the last batch into commands. Called once per frame outside the simulation.</summary>
 internal static void Check() {
  if (roots.Count == 0 || !EditWatch.Active) return;
  foreach (var root in roots) {
   var after = scratch;
   try { EditState.Take(root.Obj, after, root.Ignore); } catch { continue; }
   var changes = EditState.Diff(root.Before, after);
   if (changes.Count == 0) continue;
   EditState.Revert(root.Obj, changes, root.Before);
   EditWatch.Queue(root.Address, EditState.AsDeltas(changes, root.Before));
  }
 }
}
}
