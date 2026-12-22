using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI;

namespace RimCoop {
/// <summary>
/// Any other order the player gives a pawn (Pawn_JobTracker.TryTakeOrderedJob from this player's input:
/// gear-tab drops, mod buttons, special orders). The job is sent field by field as a Dialog "Job"
/// command (op 18): every peer builds the same job and orders it at the same tick. A job that holds
/// something that cannot be named on every peer (a verb, a lord) is refused with a message.
/// </summary>
internal static class JobSync {
 /// <summary>Every field of a game object (an arrival action) as "name=value" items, or null when one cannot be named on every peer.</summary>
 internal static string? EncodeFields(object o) {
  var parts = new List<string> { o.GetType().FullName };
  for (var t = o.GetType(); t != null && t != typeof(object); t = t.BaseType)
   foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)) {
    if (f.IsInitOnly || f.Name.Contains("<") || typeof(Delegate).IsAssignableFrom(f.FieldType)) continue;
    if (!TryEncode(f.GetValue(o), f.FieldType, out string text)) return null;
    parts.Add(f.DeclaringType!.Name + "." + f.Name + Eq + text);
   }
  return string.Join(Sep.ToString(), parts);
 }

 /// <summary>The type comes from another player's command: only a concrete <typeparamref name="T"/> is created.</summary>
 internal static T DecodeFields<T>(string text) where T : class {
  var parts = text.Split(Sep);
  var type = GenTypes.GetTypeInAnyAssembly(parts[0]) ?? throw new InvalidOperationException("Unsupported value");
  if (!typeof(T).IsAssignableFrom(type) || type.IsAbstract) throw new InvalidOperationException("Unsupported value");
  var o = Activator.CreateInstance(type, true);
  var fields = new Dictionary<string, FieldInfo>(StringComparer.Ordinal);
  for (var t = type; t != null && t != typeof(object); t = t.BaseType)
   foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)) fields[t.Name + "." + f.Name] = f;
  for (int i = 1; i < parts.Length; i++) {
   int eq = parts[i].IndexOf(Eq);
   if (eq > 0 && fields.TryGetValue(parts[i].Substring(0, eq), out var f)) f.SetValue(o, Decode(parts[i].Substring(eq + 1), f.FieldType));
  }
  return (T)o;
 }

 internal static int Replaying;
 const char Sep = '\u001d', Eq = '\u001c';
 static readonly AccessTools.FieldRef<UniqueIDsManager, int> nextJobId = AccessTools.FieldRefAccess<UniqueIDsManager, int>("nextJobID");
 static readonly HashSet<string> Ignore = new HashSet<string>(StringComparer.Ordinal) {
  "loadID", "def", "cachedDriver", "lastJobDriverMade", "jobGiver", "jobGiverThinkTree", "jobGiverKey", "mote", "source", "startTick", "playerForced", "playerInterruptedForced",
 };
 static FieldInfo[]? fields;
 static FieldInfo[] Fields => fields ??= typeof(Job).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Where(f => !f.IsInitOnly && !Ignore.Contains(f.Name) && !f.Name.Contains("<")).OrderBy(f => f.Name, StringComparer.Ordinal).ToArray();

 static string? Target(LocalTargetInfo t) => !t.IsValid ? "-" : t.HasThing ? (t.Thing.thingIDNumber > 0 ? "#" + t.Thing.thingIDNumber.ToString(CultureInfo.InvariantCulture) : null) : t.Cell.x.ToString(CultureInfo.InvariantCulture) + "," + t.Cell.z.ToString(CultureInfo.InvariantCulture);
 static LocalTargetInfo Target(string text) {
  if (text == "-") return LocalTargetInfo.Invalid;
  if (text[0] == '#') return new LocalTargetInfo(EditAddress.FindThing(int.Parse(text.Substring(1), CultureInfo.InvariantCulture)) ?? throw new InvalidOperationException("Object no longer exists"));
  var xz = text.Split(',');
  return new LocalTargetInfo(new IntVec3(int.Parse(xz[0], CultureInfo.InvariantCulture), 0, int.Parse(xz[1], CultureInfo.InvariantCulture)));
 }

 // A verb (attack ground, a weapon's or apparel's ability) is named by where the pawn holds it.
 static Pawn? current;
 static IEnumerable<Verb> Verbs(Pawn p) =>
  (p.equipment?.AllEquipmentVerbs ?? Enumerable.Empty<Verb>())
  .Concat(p.apparel?.AllApparelVerbs ?? Enumerable.Empty<Verb>())
  .Concat(p.verbTracker?.AllVerbs ?? Enumerable.Empty<Verb>());

 internal static bool TryEncode(object? v, Type type, out string text) {
  text = "~";
  if (v == null) return true;
  if (v is Verb verb) {
   int index = current == null ? -1 : Verbs(current).ToList().IndexOf(verb);
   if (index < 0) return false;
   text = "v" + index.ToString(CultureInfo.InvariantCulture); return true;
  }
  if (v is LocalTargetInfo t) { var s = Target(t); if (s == null) return false; text = "t" + s; return true; }
  if (v is GlobalTargetInfo g) { text = "g" + WorldTargets.Encode(g); return true; }
  if (v is IntVec3 c) { text = "c" + c.x.ToString(CultureInfo.InvariantCulture) + "," + c.y.ToString(CultureInfo.InvariantCulture) + "," + c.z.ToString(CultureInfo.InvariantCulture); return true; }
  if (v is PlanetTile tile) { text = "p" + tile.tileId.ToString(CultureInfo.InvariantCulture) + ":" + (tile.Layer?.LayerID ?? 0).ToString(CultureInfo.InvariantCulture); return true; }
  if (v is Rot4 r) { text = "r" + r.AsInt.ToString(CultureInfo.InvariantCulture); return true; }
  if (v is List<LocalTargetInfo> targets) {
   var items = new List<string>();
   foreach (var item in targets) { var s = Target(item); if (s == null) return false; items.Add(s); }
   text = "q" + string.Join(",", items.Select(i => i.Replace(",", ";"))); return true;
  }
  if (v is List<int> ints) { text = "n" + string.Join(",", ints.Select(i => i.ToString(CultureInfo.InvariantCulture))); return true; }
  if (type.IsValueType && !(type.IsPrimitive || type.IsEnum)) return false;
  var encoded = CallCodec.Encode(v, type);
  if (encoded == null) return false;
  text = encoded; return true;
 }

 internal static object? Decode(string text, Type type) {
  if (text == "~") return null;
  if (Nullable.GetUnderlyingType(type) is Type underlying) return Decode(text, underlying);
  switch (text[0]) {
   case 't' when type == typeof(LocalTargetInfo): return Target(text.Substring(1));
   case 'g' when type == typeof(GlobalTargetInfo): return WorldTargets.TryDecode(text.Substring(1), out var g) ? g : throw new InvalidOperationException("Object no longer exists");
   case 'c' when type == typeof(IntVec3): { var p = text.Substring(1).Split(','); return new IntVec3(int.Parse(p[0], CultureInfo.InvariantCulture), int.Parse(p[1], CultureInfo.InvariantCulture), int.Parse(p[2], CultureInfo.InvariantCulture)); }
   case 'p' when type == typeof(PlanetTile): { var q = text.Substring(1).Split(':'); return new PlanetTile(int.Parse(q[0], CultureInfo.InvariantCulture), int.Parse(q[1], CultureInfo.InvariantCulture)); }
   case 'r' when type == typeof(Rot4): return new Rot4(int.Parse(text.Substring(1), CultureInfo.InvariantCulture));
   case 'q' when type == typeof(List<LocalTargetInfo>): return text.Length == 1 ? new List<LocalTargetInfo>() : text.Substring(1).Split(',').Select(i => Target(i.Replace(";", ","))).ToList();
   case 'v' when typeof(Verb).IsAssignableFrom(type): return Verbs(current!).ElementAtOrDefault(int.Parse(text.Substring(1), CultureInfo.InvariantCulture)) ?? throw new InvalidOperationException("Object no longer exists");
   case 'n' when type == typeof(List<int>): return text.Length == 1 ? new List<int>() : text.Substring(1).Split(',').Select(i => int.Parse(i, CultureInfo.InvariantCulture)).ToList();
  }
  return CallCodec.Decode(text, type);
 }

 /// <summary>Returns true when the order was sent (or refused) instead of run.</summary>
 internal static bool Capture(Pawn pawn, Job job, JobTag? tag, bool requestQueueing) {
  // The job took an ID from the shared counter: give it back, every peer makes its own copy.
  ref int next = ref nextJobId(Find.UniqueIDsManager);
  if (job.loadID == next - 1) next--;
  // The job of an ability confirmed in the player's own window (a speech or a conversion begun from the ritual
  // window): it names the ability and its verb, so it travels as the ability.
  if (job.ability != null && job.ability.pawn == pawn) return AbilityInput.CaptureConfirmed(job.ability, job.targetA, job.targetB);
  current = pawn;
  var parts = new List<string> { pawn.thingIDNumber.ToString(CultureInfo.InvariantCulture), job.def.defName, tag.HasValue ? ((int)tag.Value).ToString(CultureInfo.InvariantCulture) : "~", requestQueueing ? "1" : "0" };
  foreach (var f in Fields) {
   var value = f.GetValue(job);
   if (!TryEncode(value, f.FieldType, out string text)) { Session.Notify("This native pawn order is not synchronized yet; it was not executed locally"); return true; }
   var initial = f.GetValue(blank);
   if (Equals(initial, value) || value is IList l && l.Count == 0 && (initial == null || initial is IList l0 && l0.Count == 0)) continue;
   parts.Add(f.Name + Eq + text);
  }
  string option = string.Join(Sep.ToString(), parts);
  if (option.Length > 7800) { Session.Notify("This change is too large to synchronize at once; change fewer items at a time"); return true; }
  Session.SubmitLockstep(ActionKind.Dialog, 0, value: (int)DialogSync.Op.Job, def: job.def.defName, mapId: NativeInputEvent.MapOf(pawn), option: option);
  return true;
 }

 static readonly Job blank = new Job();

 internal static string? Apply(Intent c) {
  var p = (c.Option ?? "").Split(Sep);
  if (p.Length < 4) return "Invalid value";
  if (!(EditAddress.FindThing(int.Parse(p[0], CultureInfo.InvariantCulture)) is Pawn pawn) || pawn.Dead || pawn.jobs == null) return "This pawn no longer exists";
  if (!HostOrders.Controllable(pawn)) return "This pawn cannot receive synchronized player orders";
  var def = DefDatabase<JobDef>.GetNamedSilentFail(p[1]);
  if (def == null) return "Unknown command";
  var job = JobMaker.MakeJob(def);
  current = pawn;
  var byName = Fields.ToDictionary(f => f.Name, StringComparer.Ordinal);
  try {
   for (int i = 4; i < p.Length; i++) {
    int eq = p[i].IndexOf(Eq);
    if (eq < 0 || !byName.TryGetValue(p[i].Substring(0, eq), out var f)) continue;
    f.SetValue(job, Decode(p[i].Substring(eq + 1), f.FieldType));
   }
  } catch (Exception e) { return "The target no longer exists" + (Prefs.DevMode ? ": " + e.Message : ""); }
  JobTag? tag = p[2] == "~" ? (JobTag?)null : (JobTag)int.Parse(p[2], CultureInfo.InvariantCulture);
  Replaying++;
  try { pawn.jobs.TryTakeOrderedJob(job, tag, p[3] == "1"); return null; }
  finally { Replaying--; }
 }
}
}

namespace RimCoop {
/// <summary>Apparel, food, drug and reading policy of a pawn outside a map (in a caravan): Dialog
/// "PawnPolicy" command (op 19) with the pawn and the policy; pawns on a map use the PawnPolicy kind.</summary>
internal static class OffMapPolicySync {
 internal static void Submit(Pawn pawn, Policy policy) {
  var address = EditAddress.Of(policy);
  if (address == null) { Session.Notify("Policies of pawns outside a map are not synchronized yet"); return; }
  Session.SubmitLockstep(ActionKind.Dialog, 0, value: (int)DialogSync.Op.PawnPolicy, def: address, mapId: Session.LockstepMapId(), option: pawn.thingIDNumber.ToString(System.Globalization.CultureInfo.InvariantCulture));
 }

 internal static string? Apply(Intent c) {
  if (!(EditAddress.FindThing(int.Parse(c.Option, System.Globalization.CultureInfo.InvariantCulture)) is Pawn pawn) || pawn.Dead) return "This pawn no longer exists";
  if (pawn.Faction != Faction.OfPlayer) return "This pawn cannot receive synchronized player orders";
  switch (EditAddress.Resolve(c.Def)) {
   case ApparelPolicy a when pawn.outfits != null: pawn.outfits.CurrentApparelPolicy = a; return null;
   case FoodPolicy f when pawn.foodRestriction != null: pawn.foodRestriction.CurrentFoodPolicy = f; return null;
   case DrugPolicy d when pawn.drugs != null: pawn.drugs.CurrentPolicy = d; return null;
   case ReadingPolicy r when pawn.reading != null: pawn.reading.CurrentPolicy = r; return null;
   default: return "The policy no longer exists";
  }
 }
}
}
