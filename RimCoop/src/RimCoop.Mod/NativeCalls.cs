using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using Verse;
using Verse.AI.Group;

namespace RimCoop {
/// <summary>
/// Game methods that the player's own windows call directly and that change the shared world:
/// assigning a bed/throne/coffin owner, animal training checkboxes, ideoligion role assignment, a
/// child's growth-moment choices, starting the gene assembler. Called from this player's input they do
/// not run; their object and arguments (addressed like Edit commands) become a Dialog "Call" command, and
/// every peer calls the same method with the same arguments at the same tick.
/// </summary>
internal static class CallSync {
 internal static int Replaying;

 // Methods declared here; overrides in subclasses are patched too and replayed through the base.
 static readonly (string type, string name, Type[]? args)[] Specs = {
  ("RimWorld.CompAssignableToPawn", "TryAssignPawn", new[] { typeof(Pawn) }),
  ("RimWorld.CompAssignableToPawn", "TryUnassignPawn", new[] { typeof(Pawn), typeof(bool), typeof(bool) }),
  ("RimWorld.Pawn_TrainingTracker", "SetWantedRecursive", null),
  ("RimWorld.Precept_Role", "Assign", new[] { typeof(Pawn), typeof(bool) }),
  ("RimWorld.Precept_Role", "Unassign", new[] { typeof(Pawn), typeof(bool) }),
  ("RimWorld.ChoiceLetter_GrowthMoment", "MakeChoices", null),
  ("RimWorld.Building_GeneAssembler", "Start", null),
  // IRBM's assembly dialog changes these fields directly. Both work givers read them.
  ("IRBM.CompMissileAssembler", "StartAssembly", null),
  ("IRBM.CompMissileAssembler", "Clear", new[] { typeof(bool) }),
  // Operations from the health tab (and implanting an embryo or a xenogerm).
  ("RimWorld.HealthCardUtility", "CreateSurgeryBill", null),
  ("RimWorld.Xenogerm", "SetTargetPawn", null),
  // Gear tab "drop" (an inventory item is dropped directly, not through a job).
  ("RimWorld.ITab_Pawn_Gear", "InterfaceDrop", null),
  // Light colour (colour picker of lamps), allowed area colour.
  ("Verse.CompGlower", "set_GlowColor", null),
  ("RimWorld.Area_Allowed", "SetColor", null),
  // Mechanitor control groups from the mechs tab (the buttons of mechs replay on their own).
  ("RimWorld.MechanitorControlGroup", "Assign", new[] { typeof(Pawn) }),
  ("RimWorld.MechanitorControlGroup", "SetWorkMode", new[] { typeof(MechWorkModeDef) }),
  ("RimWorld.MechanitorControlGroup", "SetWorkMode", new[] { typeof(MechWorkModeDef), typeof(RimWorld.Planet.GlobalTargetInfo) }),
  ("RimWorld.MechanitorControlGroup", "SetTag", null),
  // Styling station: the new look a pawn goes to get, and apparel dye colours.
  ("RimWorld.Pawn_StyleTracker", "SetupNextLookChangeData", null),
  ("RimWorld.Pawn_StoryTracker", "set_HairColor", null),
  ("RimWorld.Apparel", "set_DesiredColor", null),
  // Gravship landing: turning the ship before placing it.
  ("RimWorld.GravshipLandingMarker", "set_GravshipRotation", null),
  // Mech colour (mechs tab).
  ("RimWorld.Faction", "set_AllegianceColor", null),
  // Feeding tab (Biotech): who feeds a baby and which baby foods are allowed.
  ("Verse.AI.Pawn_MindState", "SetAutofeeder", null),
  ("RimWorld.Pawn_FoodRestrictionTracker", "SetBabyFoodAllowed", null),
  // A couple's approach to pregnancy (social tab).
  ("RimWorld.Pawn_RelationsTracker", "SetPregnancyApproach", null),
  // Contents tabs: dropping one thing (genepack holders, transporters, map portals).
  ("RimWorld.ITab_ContentsBase", "OnDropThing", null),
  // Renouncing a royal title on the character card.
  ("RimWorld.Pawn_RoyaltyTracker", "SetTitle", new[] { typeof(Faction), typeof(RoyalTitleDef), typeof(bool), typeof(bool), typeof(bool) }),
  // Royal permits card: taking a permit and returning permits for honor.
  ("RimWorld.Pawn_RoyaltyTracker", "AddPermit", new[] { typeof(RoyalTitlePermitDef), typeof(Faction) }),
  ("RimWorld.Pawn_RoyaltyTracker", "RefundPermits", new[] { typeof(int), typeof(Faction) }),
  ("RimWorld.Pawn_RoyaltyTracker", "ResetPermitsAndPoints", new[] { typeof(Faction), typeof(RoyalTitleDef) }),
  // Banishing from the character card and from a caravan: the two-argument Banish only calls this one.
  ("RimWorld.PawnBanishUtility", "Banish", new[] { typeof(Pawn), typeof(RimWorld.Planet.PlanetTile), typeof(bool) }),
  // Merging caravans: which ones is read from this player's world selection, and the shuttle question is asked here.
  ("RimWorld.Planet.CaravanMergeUtility", "MergeCaravans", null),
  // Orders with a body of their own (SharedCalls.cs).
  ("RimCoop.SharedCalls", nameof(SharedCalls.SetTargetFuel), null),
  ("RimCoop.SharedCalls", nameof(SharedCalls.ResetForcedApparel), null),
  ("RimCoop.SharedCalls", nameof(SharedCalls.SetArchivePin), null),
  ("RimCoop.SharedCalls", nameof(SharedCalls.SaveXenogerm), null),
  ("RimCoop.SharedCalls", nameof(SharedCalls.DeleteXenogerm), null),
  // Pen food tab: the animals shown besides those in the pen are saved on the marker.
  ("RimWorld.CompAnimalPenMarker", "AddForceDisplayedAnimal", null),
  ("RimWorld.CompAnimalPenMarker", "RemoveForceDisplayedAnimal", null),
  // Assign tab, "carry" column: how much medicine (and which) a pawn keeps in the inventory.
  ("RimWorld.Pawn_InventoryStockTracker", "SetCountForGroup", null),
  ("RimWorld.Pawn_InventoryStockTracker", "SetThingForGroup", null),
  // Prisoner tab, the check boxes: see PrisonerCheckPatch.
  ("RimCoop.SharedCalls", nameof(SharedCalls.SetPrisonerCheck), null),
  ("RimCoop.SharedCalls", nameof(SharedCalls.DropFromFormingCaravan), null),
  ("RimCoop.SharedCalls", nameof(SharedCalls.DropFromBookcase), null),
  ("RimCoop.SharedCalls", nameof(SharedCalls.EjectGenepack), null),
  ("RimCoop.SharedCalls", nameof(SharedCalls.SaveXenogermTemplate), null),
  ("RimCoop.SharedCalls", nameof(SharedCalls.DeleteXenogermTemplate), null),
  ("RimCoop.SharedCalls", nameof(SharedCalls.PasteTimetable), null),
  ("RimCoop.SharedCalls", nameof(SharedCalls.SettleCaravan), null),
  ("RimCoop.SharedCalls", nameof(SharedCalls.SettleMap), null),
  ("RimCoop.SharedCalls", nameof(SharedCalls.StartBestowing), null),
  ("RimCoop.SharedCalls", nameof(SharedCalls.PlaceMonumentBlueprints), null),
  ("RimCoop.SharedCalls", nameof(SharedCalls.LaunchCaravanShuttle), null),
  ("RimCoop.SharedCalls", nameof(SharedCalls.DropFromOutfitStand), null),
  ("RimCoop.SharedCalls", nameof(SharedCalls.ChooseStatueSubject), null),
  ("RimCoop.SharedCalls", nameof(SharedCalls.TakeOffLoadList), null),
  ("RimCoop.SharedCalls", nameof(SharedCalls.SendNociosphere), null),
  ("RimCoop.SharedCalls", nameof(SharedCalls.HoldEntity), null),
  ("RimCoop.SharedCalls", nameof(SharedCalls.Push), null),
  ("RimCoop.SharedCalls", nameof(SharedCalls.OrderMonolith), null),
  ("RimCoop.SharedCalls", nameof(SharedCalls.UseOnTarget), null),
  ("RimCoop.SharedCalls", nameof(SharedCalls.OrderAnalysis), null),
  ("RimCoop.SharedCalls", nameof(SharedCalls.ChangeHeater), null),
  ("RimCoop.SharedCalls", nameof(SharedCalls.DyeOutfit), null),
  ("RimCoop.SharedCalls", nameof(SharedCalls.SetLook), null),
  ("RimCoop.SharedCalls", nameof(SharedCalls.StartBiosculpting), null),
 };

 static Dictionary<MethodBase, MethodInfo>? baseOf;
 static Dictionary<string, MethodInfo>? byKey;

 static string KeyOf(MethodInfo m) => m.DeclaringType!.FullName + "." + m.Name + "(" + string.Join(",", m.GetParameters().Select(p => p.ParameterType.Name)) + ")";

 static void Build() {
  if (baseOf != null) return;
  baseOf = new Dictionary<MethodBase, MethodInfo>();
  byKey = new Dictionary<string, MethodInfo>(StringComparer.Ordinal);
  foreach (var (typeName, name, args) in Specs) {
   var type = AccessTools.TypeByName(typeName);
   if (type == null) continue;
   var root = args == null ? AccessTools.DeclaredMethod(type, name) : AccessTools.DeclaredMethod(type, name, args);
   if (root == null) continue;
   byKey[KeyOf(root)] = root;
   var parameters = root.GetParameters().Select(p => p.ParameterType).ToArray();
   foreach (var t in new[] { type }.Concat(GenTypes.AllSubclasses(type))) {
    var m = AccessTools.DeclaredMethod(t, name, parameters);
    if (m != null && !m.IsAbstract && m.GetMethodBody() != null) baseOf[m] = root;
   }
  }
 }

 internal static IEnumerable<MethodBase> Targets() { Build(); return baseOf!.Keys; }

 /// <summary>Returns true when the call was sent instead of run.</summary>
 /// <summary>Mods that handle one of these calls themselves in the player's interface (Quick Unload's drop
 /// count slider): when one returns true the call runs locally and the mod synchronizes the outcome.</summary>
 internal static readonly List<Func<MethodBase, object, object[], bool>> LocalHandlers = new List<Func<MethodBase, object, object[], bool>>();

 internal static bool Capture(MethodBase original, object instance, object[] args) {
  if (Replaying > 0 || Session.InSimulation || !EditWatch.Active) return false;
  // An order of RimCoop's own is always the player's, whatever event it is given in.
  bool painting = false;
  // The feeding tab writes every checkbox back whenever it draws, changed or not. A changed value can only be
  // the player's: the checkbox notices the released button by polling it, so a single click may arrive while
  // IMGUI draws a Layout or Repaint event, which is not an input event.
  bool feeding = false;
  if (instance is Pawn_FoodRestrictionTracker foods && original.Name == "SetBabyFoodAllowed") {
   if (foods.BabyFoodAllowed((ThingDef)args[0]) == (bool)args[1]) return true;
   feeding = true;
  }
  if (original.DeclaringType != typeof(SharedCalls) && !NativeInputEvent.IsPlayerInput() && !(painting = NativeInputEvent.IsPainting()) && !feeding) return false;
  Build();
  if (!baseOf!.TryGetValue(original, out var root)) return false;
  foreach (var local in LocalHandlers) if (local(root, instance, args)) return false;
  // Declared synchronized by a mod (Multiplayer Compatibility registers RPG Style Inventory's InterfaceDrop): sent once, by the API host.
  if (ModHooks.SyncedByMod?.Invoke(original) == true) return false;
  // An inspector tab acts on the selected object: it is rebuilt on every peer with the same selection.
  var address = original.IsStatic ? "static" : instance is ITab ? "itab:" + instance.GetType().FullName + "|" + GizmoInput.EncodeSelection() : EditAddress.Of(instance);
  var parts = new List<string> { address ?? "" };
  bool ok = address != null;
  var ps = root.GetParameters();
  for (int i = 0; ok && i < args.Length; i++) { var text = CallCodec.Encode(args[i], ps[i].ParameterType); if (text == null) ok = false; else parts.Add(text); }
  if (!ok) { Session.Notify("This action is not synchronized in co-op yet"); return true; }
  string option = string.Join("\u001e", parts);
  if (option.Length > 7800) { Session.Notify("This change is too large to synchronize at once; change fewer items at a time"); return true; }
  if (painting && NativeInputEvent.PaintedRecently("call:" + KeyOf(root) + option)) return true;
  string map = (Find.CurrentMap ?? Find.AnyPlayerHomeMap)?.uniqueID.ToString() ?? "";
  Session.SubmitLockstep(ActionKind.Dialog, 0, value: (int)DialogSync.Op.Call, def: KeyOf(root), mapId: map, option: option);
  return true;
 }

 internal static string? Apply(Intent c) {
  Build();
  if (!byKey!.TryGetValue(c.Def, out var method)) return "Unknown command";
  var parts = (c.Option ?? "").Split('\u001e');
  var ps = method.GetParameters();
  if (parts.Length != ps.Length + 1) return "Invalid value";
  string? selection = null;
  object? instance = null;
  if (parts[0].StartsWith("itab:", StringComparison.Ordinal)) {
   int bar = parts[0].IndexOf('|');
   var tabType = bar < 0 ? null : GenTypes.GetTypeInAnyAssembly(parts[0].Substring(5, bar - 5));
   if (tabType == null || !method.DeclaringType!.IsAssignableFrom(tabType)) return "Unknown command";
   instance = Activator.CreateInstance(tabType, true);
   selection = parts[0].Substring(bar + 1);
  } else if (!method.IsStatic) instance = EditAddress.Resolve(parts[0]);
  if (!method.IsStatic && (instance == null || !method.DeclaringType!.IsInstanceOfType(instance))) return "The target no longer exists";
  var args = new object?[ps.Length];
  try { for (int i = 0; i < ps.Length; i++) args[i] = CallCodec.Decode(parts[i + 1], ps[i].ParameterType); }
  catch (Exception e) { return "The target no longer exists" + (Prefs.DevMode ? ": " + e.Message : ""); }
  Replaying++;
  try {
   if (selection != null) GizmoInput.WithSelection(selection, () => method.Invoke(instance, args));
   else method.Invoke(instance, args);
   return null;
  }
  catch (TargetInvocationException e) when (e.InnerException is SharedCalls.Refused refused) { return refused.Message; }
  catch (TargetInvocationException e) { Log.Warning("[RimCoop] " + c.Def + " failed: " + e.InnerException); return "Command execution failed"; }
  finally { Replaying--; }
 }
}

/// <summary>Arguments of synchronized calls: plain values, defs, traits, lists and addressable objects.</summary>
internal static class CallCodec {
 const char Item = '\u001d';

 internal static string? Encode(object? v, Type type) {
  switch (v) {
   case null: return "~";
   case string s: return "s" + s.Replace(Item, ' ').Replace('\u001e', ' ');
   case bool b: return b ? "1" : "0";
   case int i: return i.ToString(CultureInfo.InvariantCulture);
   case float f: return f.ToString("R", CultureInfo.InvariantCulture);
   case Enum e: return Convert.ToInt64(e).ToString(CultureInfo.InvariantCulture);
   case Def d: return "d" + d.GetType().FullName + "|" + d.defName;
   // "No trait" of a growth moment is a trait without a def.
   case Trait t when t.def == null: return "T";
   case Trait t: return "T" + t.def.defName + "|" + t.Degree.ToString(CultureInfo.InvariantCulture);
   case UnityEngine.Color col: return "c" + string.Join(";", new[] { col.r, col.g, col.b, col.a }.Select(x => x.ToString("R", CultureInfo.InvariantCulture)));
   case ColorInt ci: return "C" + ci.r + ";" + ci.g + ";" + ci.b + ";" + ci.a;
   case RimWorld.Planet.PlanetTile tile: return tile.Valid ? "p" + tile.Layer.LayerID.ToString(CultureInfo.InvariantCulture) + ";" + tile.tileId.ToString(CultureInfo.InvariantCulture) : "p";
   case RimWorld.Planet.GlobalTargetInfo g: return "g" + WorldTargets.Encode(g);
   case Rot4 r: return "r" + r.AsInt.ToString(CultureInfo.InvariantCulture);
   case BodyPartRecord part: { int index = part.body?.AllParts.IndexOf(part) ?? -1; return index < 0 ? null : "b" + part.body!.defName + "|" + index.ToString(CultureInfo.InvariantCulture); }
  }
  if (v is IList list && type.IsGenericType) {
   var element = type.GetGenericArguments()[0];
   var items = new List<string>();
   foreach (var item in list) { var text = Encode(item, element); if (text == null) return null; items.Add(text); }
   return "[" + string.Join(Item.ToString(), items);
  }
  var address = EditAddress.Of(v);
  return address == null ? null : "@" + address;
 }

 internal static object? Decode(string text, Type type) {
  if (text == "~") return null;
  if (Nullable.GetUnderlyingType(type) is Type underlying) return Decode(text, underlying);
  if (type == typeof(string)) return text.Substring(1);
  if (type == typeof(UnityEngine.Color) && text.StartsWith("c", StringComparison.Ordinal)) { var p = text.Substring(1).Split(';').Select(x => float.Parse(x, CultureInfo.InvariantCulture)).ToArray(); return new UnityEngine.Color(p[0], p[1], p[2], p[3]); }
  if (type == typeof(Rot4) && text.StartsWith("r", StringComparison.Ordinal)) return new Rot4(int.Parse(text.Substring(1), CultureInfo.InvariantCulture));
  if (type == typeof(ColorInt) && text.StartsWith("C", StringComparison.Ordinal)) { var p = text.Substring(1).Split(';').Select(x => int.Parse(x, CultureInfo.InvariantCulture)).ToArray(); return new ColorInt(p[0], p[1], p[2], p[3]); }
  if (type == typeof(RimWorld.Planet.GlobalTargetInfo) && text.StartsWith("g", StringComparison.Ordinal)) return WorldTargets.TryDecode(text.Substring(1), out var g) ? g : throw new InvalidOperationException("The target no longer exists");
  if (type == typeof(RimWorld.Planet.PlanetTile) && text.StartsWith("p", StringComparison.Ordinal)) {
   if (text.Length == 1) return RimWorld.Planet.PlanetTile.Invalid;
   var p = text.Substring(1).Split(';').Select(x => int.Parse(x, CultureInfo.InvariantCulture)).ToArray();
   return new RimWorld.Planet.PlanetTile(p[1], p[0]);
  }
  if (type == typeof(bool)) return text == "1";
  if (type == typeof(int)) return int.Parse(text, CultureInfo.InvariantCulture);
  if (type == typeof(float)) return float.Parse(text, CultureInfo.InvariantCulture);
  if (type.IsEnum) return Enum.ToObject(type, long.Parse(text, CultureInfo.InvariantCulture));
  if (text.StartsWith("d", StringComparison.Ordinal)) {
   int bar = text.IndexOf('|');
   var defType = GenTypes.GetTypeInAnyAssembly(text.Substring(1, bar - 1)) ?? throw new InvalidOperationException("Unknown def type");
   return GenDefDatabase.GetDefSilentFail(defType, text.Substring(bar + 1), false) ?? throw new InvalidOperationException("Unknown def");
  }
  if (text == "T") return ChoiceLetter_GrowthMoment.NoTrait;
  if (text.StartsWith("T", StringComparison.Ordinal)) {
   int bar = text.IndexOf('|');
   var def = DefDatabase<TraitDef>.GetNamed(text.Substring(1, bar - 1));
   return new Trait(def, int.Parse(text.Substring(bar + 1), CultureInfo.InvariantCulture));
  }
  if (type == typeof(BodyPartRecord) && text.StartsWith("b", StringComparison.Ordinal)) {
   int bar = text.IndexOf('|');
   var body = DefDatabase<BodyDef>.GetNamed(text.Substring(1, bar - 1));
   return body.AllParts[int.Parse(text.Substring(bar + 1), CultureInfo.InvariantCulture)];
  }
  if (text.StartsWith("[", StringComparison.Ordinal)) {
   var element = type.GetGenericArguments()[0];
   var list = (IList)Activator.CreateInstance(type);
   if (text.Length > 1) foreach (var item in text.Substring(1).Split(Item)) list.Add(Decode(item, element));
   return list;
  }
  if (text.StartsWith("@", StringComparison.Ordinal)) {
   var o = EditAddress.Resolve(text.Substring(1)) ?? throw new InvalidOperationException("Object no longer exists");
   if (!type.IsInstanceOfType(o)) throw new InvalidOperationException("Object changed type");
   return o;
  }
  throw new InvalidOperationException("Unsupported value");
 }
}

[HarmonyPatch]
static class CallSyncPatch {
 static IEnumerable<MethodBase> TargetMethods() => CallSync.Targets();
 [HarmonyPriority(Priority.First)]
 static bool Prefix(MethodBase __originalMethod, object __instance, object[] __args) => !CallSync.Capture(__originalMethod, __instance, __args);
}

/// <summary>
/// Starting an Ideology ritual from its window: RitualBehaviorWorker.TryExecuteOn with the target, the
/// organizer, the obligation and the role assignments the player made. The assignments are sent as
/// pawn IDs per role and rebuilt on every peer. A gravship launch (Odyssey) is a ritual too, but what
/// follows it (choosing the landing site) is not synchronized yet, so it is refused.
/// </summary>
internal static class RitualSync {
 internal static bool Replaying;
 static readonly FieldInfo assignedRoles = AccessTools.Field(typeof(RitualRoleAssignments), "assignedRoles");
 static readonly FieldInfo forcedRoles = AccessTools.Field(typeof(RitualRoleAssignments), "forcedRoles");
 static readonly FieldInfo spectators = AccessTools.Field(typeof(RitualRoleAssignments), "spectators");
 static readonly FieldInfo allPawns = AccessTools.Field(typeof(RitualRoleAssignments), "allPawns");
 static readonly FieldInfo requiredPawns = AccessTools.Field(typeof(RitualRoleAssignments), "requiredPawns");
 static readonly FieldInfo nonAssignable = AccessTools.Field(typeof(RitualRoleAssignments), "nonAssignablePawns");
 static readonly FieldInfo allRoles = AccessTools.Field(typeof(RitualRoleAssignments), "allRoles");
 static readonly FieldInfo roleChange = AccessTools.Field(typeof(RitualRoleAssignments), "roleChangeSelection");

 static string Ids(IEnumerable<Pawn>? pawns) => pawns == null ? "" : string.Join(",", pawns.Where(p => p != null).Select(p => p.thingIDNumber.ToString(CultureInfo.InvariantCulture)));
 static List<Pawn> Pawns(string text) {
  var list = new List<Pawn>();
  foreach (var id in text.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)) {
   if (!(EditAddress.FindThing(int.Parse(id, CultureInfo.InvariantCulture)) is Pawn p)) throw new InvalidOperationException("A participant is gone");
   list.Add(p);
  }
  return list;
 }

 internal static bool Capture(TargetInfo target, Pawn organizer, Precept_Ritual ritual, RitualObligation obligation, RitualRoleAssignments assignments, bool playerForced) {
  if (Replaying || Session.InSimulation || !EditWatch.Active) return false;
  var ritualAddress = EditAddress.Of(ritual);
  var map = target.Map;
  if (ritualAddress == null || map == null) { Session.Notify("This action is not synchronized in co-op yet"); return true; }
  string targetText = target.HasThing ? "#" + target.Thing.thingIDNumber : target.Cell.x + "," + target.Cell.z;
  var roles = (Dictionary<string, List<Pawn>>)assignedRoles.GetValue(assignments) ?? new Dictionary<string, List<Pawn>>();
  var forced = (Dictionary<string, Pawn>)forcedRoles.GetValue(assignments) ?? new Dictionary<string, Pawn>();
  string option = string.Join("\u001e", new[] {
   ritualAddress, targetText, (organizer?.thingIDNumber ?? 0).ToString(CultureInfo.InvariantCulture),
   (obligation == null ? -1 : ritual.activeObligations?.IndexOf(obligation) ?? -1).ToString(CultureInfo.InvariantCulture), playerForced ? "1" : "0",
   Ids((List<Pawn>)allPawns.GetValue(assignments)),
   string.Join(";", roles.Select(r => r.Key + "=" + Ids(r.Value))),
   Ids((List<Pawn>)spectators.GetValue(assignments)),
   string.Join(";", forced.Where(f => f.Value != null).Select(f => f.Key + "=" + f.Value.thingIDNumber)),
   Ids((List<Pawn>)requiredPawns.GetValue(assignments)),
   Ids((List<Pawn>)nonAssignable.GetValue(assignments)),
   roleChange.GetValue(assignments) is Precept_Role rc ? EditAddress.Of(rc) ?? "-" : "-",
   // The gravship launch window's boarding options live on the ritual's behavior worker.
   ritual.behavior is RitualBehaviorWorker_GravshipLaunch g ? "g" + (g.forceVisitorsToLeave ? "1" : "0") + (g.boardColonyAnimals ? "1" : "0") + (g.boardColonyMechs ? "1" : "0") : "-",
  });
  if (option.Length > 7800) { Session.Notify("This change is too large to synchronize at once; change fewer items at a time"); return true; }
  Session.SubmitLockstep(ActionKind.Dialog, 0, value: (int)DialogSync.Op.Ritual, mapId: map.uniqueID.ToString(), option: option);
  return true;
 }

 // Rituals begun with an ability (a speech, a trial, a conversion) send the use of the ability right after the ritual. When the
 // ritual could not start, the ability is not used either, or its cooldown would begin for nothing.
 internal static readonly Dictionary<int, int> calledOff = new Dictionary<int, int>();
 internal static bool CalledOff(Pawn pawn, Ability ability) {
  if (!calledOff.TryGetValue(pawn.thingIDNumber, out int tick) || !(ability.comps?.Any(x => x is CompAbilityEffect_StartRitual) ?? false)) return false;
  calledOff.Remove(pawn.thingIDNumber);
  int passed = Find.TickManager.TicksGame - tick;
  return passed >= 0 && passed < 120;
 }

 internal static string? Apply(Intent c) {
  var p = (c.Option ?? "").Split('\u001e');
  if (p.Length != 13) return "Invalid value";
  if (!(EditAddress.Resolve(p[0]) is Precept_Ritual ritual)) return "The target no longer exists";
  var map = Find.Maps.FirstOrDefault(m => m.uniqueID.ToString() == c.Map);
  if (map == null) return "Map no longer exists";
  TargetInfo target;
  if (p[1].StartsWith("#", StringComparison.Ordinal)) { var thing = EditAddress.FindThing(int.Parse(p[1].Substring(1), CultureInfo.InvariantCulture)); if (thing == null) return "The target no longer exists"; target = thing; }
  else { var xz = p[1].Split(','); target = new TargetInfo(new IntVec3(int.Parse(xz[0], CultureInfo.InvariantCulture), 0, int.Parse(xz[1], CultureInfo.InvariantCulture)), map); }
  var organizer = EditAddress.FindThing(int.Parse(p[2], CultureInfo.InvariantCulture)) as Pawn;
  int obligationIndex = int.Parse(p[3], CultureInfo.InvariantCulture);
  var obligation = obligationIndex >= 0 && ritual.activeObligations != null && obligationIndex < ritual.activeObligations.Count ? ritual.activeObligations[obligationIndex] : null;
  RitualRoleAssignments assignments;
  try {
   assignments = new RitualRoleAssignments(ritual, target);
   if ((allRoles.GetValue(assignments) as IList)?.Count is null or 0 && ritual.behavior?.def?.roles != null) allRoles.SetValue(assignments, new List<RitualRole>(ritual.behavior.def.roles));
   allPawns.SetValue(assignments, Pawns(p[5]));
   var roles = new Dictionary<string, List<Pawn>>();
   foreach (var entry in p[6].Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)) { int eq = entry.IndexOf('='); roles[entry.Substring(0, eq)] = Pawns(entry.Substring(eq + 1)); }
   assignedRoles.SetValue(assignments, roles);
   spectators.SetValue(assignments, Pawns(p[7]));
   var forced = new Dictionary<string, Pawn>();
   foreach (var entry in p[8].Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)) { int eq = entry.IndexOf('='); forced[entry.Substring(0, eq)] = Pawns(entry.Substring(eq + 1)).First(); }
   forcedRoles.SetValue(assignments, forced);
   requiredPawns.SetValue(assignments, Pawns(p[9]));
   nonAssignable.SetValue(assignments, Pawns(p[10]));
   if (p[11] != "-") roleChange.SetValue(assignments, EditAddress.Resolve(p[11]) as Precept_Role);
  } catch (Exception e) { return e.Message == "A participant is gone" ? "This pawn no longer exists" : "Invalid value"; }
  if (p[12].Length == 4 && p[12][0] == 'g' && ritual.behavior is RitualBehaviorWorker_GravshipLaunch launch) {
   launch.forceVisitorsToLeave = p[12][1] == '1'; launch.boardColonyAnimals = p[12][2] == '1'; launch.boardColonyMechs = p[12][3] == '1';
  }
  Replaying = true;
  try {
   int before = map.lordManager.lords.Count;
   ritual.behavior!.TryExecuteOn(target, organizer, ritual, obligation, assignments, p[4] == "1");
   // The game refuses quietly when the ritual cannot start here (wrong target, nobody can take part).
   if (map.lordManager.lords.Count > before) return null;
   if (organizer != null) calledOff[organizer.thingIDNumber] = Find.TickManager.TicksGame;
   return "This ritual could not start";
  }
  finally { Replaying = false; }
 }
}

[HarmonyPatch]
static class RitualStartPatch {
 static IEnumerable<MethodBase> TargetMethods() {
  foreach (var t in new[] { typeof(RitualBehaviorWorker) }.Concat(GenTypes.AllSubclasses(typeof(RitualBehaviorWorker)))) {
   var m = AccessTools.DeclaredMethod(t, nameof(RitualBehaviorWorker.TryExecuteOn));
   if (m != null && !m.IsAbstract && m.GetMethodBody() != null) yield return m;
  }
 }
 [HarmonyPriority(Priority.First)]
 static bool Prefix(TargetInfo target, Pawn organizer, Precept_Ritual ritual, RitualObligation obligation, RitualRoleAssignments assignments, bool playerForced) =>
  !RitualSync.Capture(target, organizer, ritual, obligation, assignments, playerForced);
}

/// <summary>Starting an Anomaly psychic ritual: the role assignments are sent as pawn IDs per role and the lord is made on every peer.</summary>
internal static class PsychicRitualSync {
 static readonly AccessTools.FieldRef<Dialog_BeginPsychicRitual, PsychicRitualDef> defOf = AccessTools.FieldRefAccess<Dialog_BeginPsychicRitual, PsychicRitualDef>("psychicRitualDef");
 static readonly AccessTools.FieldRef<Dialog_BeginPsychicRitual, PsychicRitualRoleAssignments> assignmentsOf = AccessTools.FieldRefAccess<Dialog_BeginPsychicRitual, PsychicRitualRoleAssignments>("assignments");
 static readonly FieldInfo roleAssignments = AccessTools.Field(typeof(PsychicRitualRoleAssignments), "roleAssignments");
 static readonly FieldInfo pawnAssignments = AccessTools.Field(typeof(PsychicRitualRoleAssignments), "pawnAssignments");
 static readonly FieldInfo forcedAssignments = AccessTools.Field(typeof(PsychicRitualRoleAssignments), "forcedAssignments");
 static readonly FieldInfo spectators = AccessTools.Field(typeof(PsychicRitualRoleAssignments), "spectators");
 static readonly FieldInfo target = AccessTools.Field(typeof(PsychicRitualRoleAssignments), "target");

 static string Ids(IEnumerable<Pawn>? pawns) => pawns == null ? "" : string.Join(",", pawns.Where(x => x != null).Select(x => x.thingIDNumber.ToString(CultureInfo.InvariantCulture)));

 internal static bool Capture(Dialog_BeginPsychicRitual dialog) {
  if (Session.InSimulation || !EditWatch.Active) return false;
  var def = defOf(dialog); var a = assignmentsOf(dialog);
  var t = (TargetInfo)target.GetValue(a);
  if (def == null || a == null || t.Map == null) return false;
  var roles = (Dictionary<PsychicRitualRoleDef, List<Pawn>>)roleAssignments.GetValue(a);
  var forced = (Dictionary<Pawn, PsychicRitualRoleDef>)forcedAssignments.GetValue(a);
  string option = string.Join("\u001e", new[] {
   def.defName, t.HasThing ? "#" + t.Thing.thingIDNumber : t.Cell.x + "," + t.Cell.z,
   string.Join(";", roles.Select(r => r.Key.defName + "=" + Ids(r.Value))),
   string.Join(";", (forced ?? new Dictionary<Pawn, PsychicRitualRoleDef>()).Select(f => f.Key.thingIDNumber + "=" + f.Value.defName)),
   Ids((List<Pawn>)spectators.GetValue(a)),
  });
  Session.SubmitLockstep(ActionKind.Dialog, 0, value: (int)DialogSync.Op.PsychicRitual, mapId: t.Map.uniqueID.ToString(), option: option);
  return true;
 }

 internal static string? Apply(Intent c) {
  var p = (c.Option ?? "").Split('\u001e');
  if (p.Length != 5) return "Invalid value";
  var def = DefDatabase<PsychicRitualDef>.GetNamedSilentFail(p[0]);
  var map = Find.Maps.FirstOrDefault(m => m.uniqueID.ToString() == c.Map);
  if (def == null || map == null) return "The target no longer exists";
  TargetInfo where;
  if (p[1].StartsWith("#", StringComparison.Ordinal)) { var thing = EditAddress.FindThing(int.Parse(p[1].Substring(1), CultureInfo.InvariantCulture)); if (thing == null) return "The target no longer exists"; where = thing; }
  else { var xz = p[1].Split(','); where = new TargetInfo(new IntVec3(int.Parse(xz[0], CultureInfo.InvariantCulture), 0, int.Parse(xz[1], CultureInfo.InvariantCulture)), map); }
  Pawn Find1(string id) => EditAddress.FindThing(int.Parse(id, CultureInfo.InvariantCulture)) as Pawn ?? throw new InvalidOperationException("gone");
  try {
   var roles = new Dictionary<PsychicRitualRoleDef, List<Pawn>>();
   var byPawn = new Dictionary<Pawn, PsychicRitualRoleDef>();
   foreach (var entry in p[2].Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)) {
    int eq = entry.IndexOf('=');
    var role = DefDatabase<PsychicRitualRoleDef>.GetNamed(entry.Substring(0, eq));
    var pawns = entry.Substring(eq + 1).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(Find1).ToList();
    roles[role] = pawns;
    foreach (var pawn in pawns) byPawn[pawn] = role;
   }
   var forced = new Dictionary<Pawn, PsychicRitualRoleDef>();
   foreach (var entry in p[3].Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)) { int eq = entry.IndexOf('='); forced[Find1(entry.Substring(0, eq))] = DefDatabase<PsychicRitualRoleDef>.GetNamed(entry.Substring(eq + 1)); }
   var assignments = new PsychicRitualRoleAssignments(roles.Keys.ToList(), where, forced);
   roleAssignments.SetValue(assignments, roles);
   pawnAssignments.SetValue(assignments, byPawn);
   spectators.SetValue(assignments, p[4].Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(Find1).ToList());
   // The window prepares the definition before it asks what is in the way (whether animals or shamblers may take part
   // are fields of the definition): a peer whose player never opened it had them unset.
   def.InitializeCast(map);
   // The window may have been open since before another player started a ritual: the game checks the cooldown
   // only when the window is opened.
   var can = Find.PsychicRitualManager.CanInvoke(def, map);
   if (!can.Accepted) return string.IsNullOrEmpty(can.Reason) ? "This ritual could not start" : can.Reason;
   if (def.BlockingIssues(assignments, map).FirstOrDefault() is string issue) return issue;
   var lord = def.MakeNewLord(assignments);
   if (lord == null) return "This ritual could not start";
   Find.PsychicRitualManager.RegisterCooldown(def);
   return null;
  } catch (InvalidOperationException) { return "This pawn no longer exists"; }
 }
}

[HarmonyPatch(typeof(Dialog_BeginPsychicRitual), "Start")]
static class PsychicRitualStartPatch {
 static bool Prefix(Dialog_BeginPsychicRitual __instance) {
  if (!PsychicRitualSync.Capture(__instance)) return true;
  __instance.Close();
  return false;
 }
}

/// <summary>Changing a Gauranlen tree's dryad caste: the window writes the tree's mode directly; recorded like other native windows.</summary>
[HarmonyPatch(typeof(Dialog_ChangeDryadCaste), nameof(Dialog_ChangeDryadCaste.DoWindowContents))]
static class DryadCasteEditPatch {
 static readonly AccessTools.FieldRef<Dialog_ChangeDryadCaste, CompTreeConnection> tree = AccessTools.FieldRefAccess<Dialog_ChangeDryadCaste, CompTreeConnection>("treeConnection");
 static void Prefix(Dialog_ChangeDryadCaste __instance, out EditWatch.Scope? __state) => __state = EditWatch.Active ? EditWatch.Begin(tree(__instance)) : null;
 static void Finalizer(EditWatch.Scope? __state) => EditWatch.End(__state);
}


/// <summary>
/// The game's developer mode acts on one copy of the world only: in a co-op session it is off for everyone
/// (the game reads it as off; the player's own setting is kept for single player). God mode and a chosen set
/// of debug actions work through RimCoop's developer tools instead (DevTools: shared commands).
/// </summary>
[HarmonyPatch(typeof(Prefs), nameof(Prefs.DevMode), MethodType.Getter)]
static class CoopDevModeOffPatch {
 static bool told;
 static readonly AccessTools.FieldRef<PrefsData> prefsData = AccessTools.StaticFieldRefAccess<PrefsData>(AccessTools.Field(typeof(Prefs), "data"));
 static bool Prefix(ref bool __result) {
  if (!Session.LockstepControllingClock) { told = false; return true; }
  __result = false;
  if (!told && prefsData()?.devMode == true && Current.ProgramState == ProgramState.Playing) { told = true; Session.Inform("RimCoop.DevModeOff".Translate()); }
  return false;
 }
}
}

namespace RimCoop {
/// <summary>
/// Royalty permits that pick a spot on the map (call aid, laborers, shuttle, resource drop, orbital
/// strike). The permit's menu and cursor stay local; the permit worker remembers the caller, map, faction
/// and the "free" flag in its own fields and then runs OrderForceTarget(target). That call becomes a
/// Dialog "Permit" command carrying those fields and the target; every peer sets the same fields on the
/// same worker and runs it at the same tick.
/// </summary>
internal static class PermitSync {
 // The values of this player's cursor, as they stood when it opened.
 static readonly Dictionary<RoyalTitlePermitWorker_Targeted, List<(FieldInfo field, object value)>> aimed = new Dictionary<RoyalTitlePermitWorker_Targeted, List<(FieldInfo, object)>>();

 /// <summary>The worker is one object per permit, and another player choosing the same permit writes their pawn into
 /// it on every computer: the cursor open here keeps the values it was opened with.</summary>
 internal static void CursorOpened(RoyalTitlePermitWorker_Targeted worker) {
  if (!SharedAim.ForAnotherPlayer) aimed[worker] = State(worker.GetType()).Select(f => (f, f.GetValue(worker))).ToList();
  else if (ReferenceEquals(Find.Targeter.targetingSource, worker) && aimed.TryGetValue(worker, out var mine))
   foreach (var (field, value) in mine) field.SetValue(worker, value);
 }
 internal static int Replaying;

 static IEnumerable<FieldInfo> State(Type type) {
  for (var t = type; t != null && t != typeof(object); t = t.BaseType)
   foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
    if (f.Name != "def" && !f.IsInitOnly && Simple(f.FieldType)) yield return f;
 }
 static bool Simple(Type t) => t.IsPrimitive || t.IsEnum || t == typeof(string) || typeof(Def).IsAssignableFrom(t) || typeof(Thing).IsAssignableFrom(t) || t == typeof(Map) || t == typeof(Faction);

 static string Target(LocalTargetInfo t) => !t.IsValid ? "-" : t.HasThing ? (t.Thing.thingIDNumber > 0 ? "#" + t.Thing.thingIDNumber.ToString(CultureInfo.InvariantCulture) : "-") : t.Cell.x.ToString(CultureInfo.InvariantCulture) + "," + t.Cell.z.ToString(CultureInfo.InvariantCulture);

 internal static bool Capture(RoyalTitlePermitWorker_Targeted worker, LocalTargetInfo target) {
  if (Replaying > 0 || Session.InSimulation || !EditWatch.Active) return false;
  var def = worker.def;
  if (def == null || !ReferenceEquals(def.Worker, worker)) { Session.Notify("This action is not synchronized in co-op yet"); return true; }
  var parts = new List<string> { def.defName, Target(target) };
  foreach (var f in State(worker.GetType())) {
   var v = f.GetValue(worker);
   var text = CallCodec.Encode(v, f.FieldType);
   if (text == null) { if (v is Thing || v is Map || v is Faction) { Session.Notify("This action is not synchronized in co-op yet"); return true; } text = "~"; }
   parts.Add(f.Name + "=" + text);
  }
  var map = (worker.GetType().GetField("map", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.FlattenHierarchy)?.GetValue(worker) as Map) ?? Find.CurrentMap;
  Session.SubmitLockstep(ActionKind.Dialog, 0, value: (int)DialogSync.Op.Permit, def: def.defName, mapId: map?.uniqueID.ToString() ?? "", option: string.Join("\u001e", parts));
  return true;
 }

 /// <summary>Whether this use is free is decided from the colony, never taken from the player's command.</summary>
 static string? CheckCost(RoyalTitlePermitWorker_Targeted worker, RoyalTitlePermitDef def, Dictionary<string, FieldInfo> fields) {
  if (!fields.TryGetValue("free", out var free) || !fields.TryGetValue("caller", out var callerField)) return null;
  var faction = (fields.TryGetValue("faction", out var f) || fields.TryGetValue("calledFaction", out f) ? f.GetValue(worker) : null) as Faction;
  var caller = callerField.GetValue(worker) as Pawn;
  // A mod's worker without these keeps its own values.
  if (faction == null || caller == null) return null;
  var permit = caller.royalty?.GetPermit(def, faction);
  if (permit == null) return "Order is no longer available: " + def.LabelCap;
  bool isFree = !permit.OnCooldown;
  if (!isFree && def.royalAid != null && caller.royalty!.GetFavor(faction) < def.royalAid.favorCost) return "Order is no longer available: " + def.LabelCap;
  free.SetValue(worker, isFree);
  return null;
 }

 internal static string? Apply(Intent c) {
  var parts = (c.Option ?? "").Split('\u001e');
  if (parts.Length < 2) return "Invalid value";
  var def = DefDatabase<RoyalTitlePermitDef>.GetNamedSilentFail(parts[0]);
  if (!(def?.Worker is RoyalTitlePermitWorker_Targeted worker)) return "Unknown command";
  var fields = State(worker.GetType()).ToDictionary(f => f.Name, StringComparer.Ordinal);
  // The worker is one object per permit: a player may be aiming the same permit right now, so their values come back.
  var mine = fields.Values.Select(f => (field: f, value: f.GetValue(worker))).ToList();
  try { return Run(c, parts, def, worker, fields); }
  finally { foreach (var (field, value) in mine) field.SetValue(worker, value); }
 }

 static string? Run(Intent c, string[] parts, RoyalTitlePermitDef def, RoyalTitlePermitWorker_Targeted worker, Dictionary<string, FieldInfo> fields) {
  try {
   for (int i = 2; i < parts.Length; i++) {
    int eq = parts[i].IndexOf('=');
    if (eq < 0 || !fields.TryGetValue(parts[i].Substring(0, eq), out var f)) continue;
    f.SetValue(worker, CallCodec.Decode(parts[i].Substring(eq + 1), f.FieldType));
   }
  } catch (Exception e) { return "The target no longer exists" + (Prefs.DevMode ? ": " + e.Message : ""); }
  var map = worker.GetType().GetField("map", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.FlattenHierarchy)?.GetValue(worker) as Map;
  if (map == null) return "Map no longer exists";
  if (CheckCost(worker, def, fields) is string refused) return refused;
  LocalTargetInfo target = LocalTargetInfo.Invalid;
  var t = parts[1];
  if (t.StartsWith("#", StringComparison.Ordinal)) { var thing = EditAddress.FindThing(int.Parse(t.Substring(1), CultureInfo.InvariantCulture)); if (thing == null) return "The target no longer exists"; target = thing; }
  else if (t != "-") { var xz = t.Split(','); var cell = new IntVec3(int.Parse(xz[0], CultureInfo.InvariantCulture), 0, int.Parse(xz[1], CultureInfo.InvariantCulture)); if (!cell.InBounds(map)) return "The target no longer exists"; target = cell; }
  Replaying++;
  try { worker.OrderForceTarget(target); return null; }
  catch (Exception e) { Log.Warning("[RimCoop] permit " + def.defName + " failed: " + e); return "Command execution failed"; }
  finally { Replaying--; }
 }
}

[HarmonyPatch]
static class PermitTargetPatch {
 static IEnumerable<MethodBase> TargetMethods() {
  foreach (var t in new[] { typeof(RoyalTitlePermitWorker_Targeted) }.Concat(GenTypes.AllSubclasses(typeof(RoyalTitlePermitWorker_Targeted)))) {
   var m = AccessTools.DeclaredMethod(t, nameof(RoyalTitlePermitWorker_Targeted.OrderForceTarget), new[] { typeof(LocalTargetInfo) });
   if (m != null && !m.IsAbstract && m.GetMethodBody() != null) yield return m;
  }
 }
 [HarmonyPriority(Priority.First)]
 static bool Prefix(RoyalTitlePermitWorker_Targeted __instance, LocalTargetInfo target) => !PermitSync.Capture(__instance, target);
}
}
