using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI;

namespace RimCoop {
/// <summary>
/// Abilities and psycasts in co-op. The ability button and its targeting cursor stay local to the
/// player who pressed them (as in single player); every way of casting ends in Ability.QueueCastingJob
/// (the button for abilities without a target, the cursor, abilities with a destination, world-map
/// abilities). That call becomes an Ability command (ActionKind 31): every peer finds the same ability of
/// the same pawn and queues the same cast at the same tick.
///
/// Option: "&lt;abilityDef&gt;|&lt;target&gt;|&lt;destination&gt;", a target being "-" (none), "#&lt;thingId&gt;",
/// "&lt;x&gt;,&lt;z&gt;" (cell), "o&lt;worldObjectId&gt;" or "t&lt;tileId&gt;:&lt;layerId&gt;" (world). Value 1 = world cast.
/// </summary>
internal static class AbilityInput {
 internal static bool Replaying;

 static string Encode(LocalTargetInfo t) {
  if (!t.IsValid) return "-";
  if (t.HasThing) return t.Thing.thingIDNumber > 0 ? "#" + t.Thing.thingIDNumber.ToString(CultureInfo.InvariantCulture) : "-";
  return t.Cell.x.ToString(CultureInfo.InvariantCulture) + "," + t.Cell.z.ToString(CultureInfo.InvariantCulture);
 }

 static string Encode(GlobalTargetInfo t) {
  if (!t.IsValid) return "-";
  if (t.HasWorldObject) return "o" + t.WorldObject.ID.ToString(CultureInfo.InvariantCulture);
  if (t.HasThing) return t.Thing.thingIDNumber > 0 ? "#" + t.Thing.thingIDNumber.ToString(CultureInfo.InvariantCulture) : "-";
  return "t" + t.Tile.tileId.ToString(CultureInfo.InvariantCulture) + ":" + (t.Tile.Layer?.LayerID ?? 0).ToString(CultureInfo.InvariantCulture);
 }

 static bool TryLocal(string text, Map map, out LocalTargetInfo target) {
  target = LocalTargetInfo.Invalid;
  if (text == "-") return true;
  if (text.StartsWith("#", StringComparison.Ordinal)) {
   if (!int.TryParse(text.Substring(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int id)) return false;
   var thing = EditAddress.FindThing(id);
   if (thing == null) return false;
   target = thing;
   return true;
  }
  var xz = text.Split(',');
  if (xz.Length != 2 || !int.TryParse(xz[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) || !int.TryParse(xz[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int z)) return false;
  var cell = new IntVec3(x, 0, z);
  if (!cell.InBounds(map)) return false;
  target = cell;
  return true;
 }

 static bool TryGlobal(string text, out GlobalTargetInfo target) {
  target = GlobalTargetInfo.Invalid;
  if (text == "-") return true;
  if (text.StartsWith("o", StringComparison.Ordinal) && int.TryParse(text.Substring(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int oid)) {
   var obj = Find.WorldObjects.AllWorldObjects.FirstOrDefault(o => o.ID == oid);
   if (obj == null) return false;
   target = obj;
   return true;
  }
  if (text.StartsWith("#", StringComparison.Ordinal) && int.TryParse(text.Substring(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int tid)) {
   var thing = EditAddress.FindThing(tid);
   if (thing == null) return false;
   target = thing;
   return true;
  }
  if (text.StartsWith("t", StringComparison.Ordinal)) {
   var parts = text.Substring(1).Split(':');
   if (parts.Length != 2 || !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int tile) || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int layer)) return false;
   target = new GlobalTargetInfo(new PlanetTile(tile, layer));
   return true;
  }
  return false;
 }

 static string MapOf(Pawn pawn) => (pawn.MapHeld ?? Find.CurrentMap ?? Find.AnyPlayerHomeMap)?.uniqueID.ToString() ?? "";

 /// <summary>Ability.QueueCastingJob from this player's input: sent instead of cast.</summary>
 internal static bool Capture(Ability ability, string target, string destination, bool world) {
  if (Replaying || !EditWatch.Active) return false;
  var pawn = ability.pawn;
  if (pawn == null || pawn.thingIDNumber <= 0) return false;
  if (pawn.Faction != Faction.OfPlayer) { Session.Notify("This pawn cannot receive synchronized player orders"); return true; }
  Session.SubmitLockstep(ActionKind.Ability, pawn.thingIDNumber, value: world ? 1 : 0, def: ability.def.defName, mapId: MapOf(pawn), option: ability.def.defName + "|" + target + "|" + destination);
  return true;
 }
 /// <summary>Value of a cast already confirmed: every peer orders the job itself and asks nothing.</summary>
 const int Confirmed = 2;
 internal static bool CaptureConfirmed(Ability ability, LocalTargetInfo target, LocalTargetInfo destination) {
  Session.SubmitLockstep(ActionKind.Ability, ability.pawn.thingIDNumber, value: Confirmed, def: ability.def.defName, mapId: MapOf(ability.pawn), option: ability.def.defName + "|" + Encode(target) + "|" + Encode(destination));
  return true;
 }

 internal static bool Capture(Ability ability, LocalTargetInfo target, LocalTargetInfo destination) => Capture(ability, Encode(target), Encode(destination), false);
 internal static bool Capture(Ability ability, GlobalTargetInfo target) => Capture(ability, Encode(target), "-", true);

 internal static string? Apply(Intent c) {
  if (!(EditAddress.FindThing(c.Pawn) is Pawn pawn) || pawn.Dead) return "This pawn no longer exists";
  if (pawn.Faction != Faction.OfPlayer) return "This pawn cannot receive synchronized player orders";
  var parts = (c.Option ?? "").Split('|');
  if (parts.Length != 3) return "Invalid target list";
  var def = DefDatabase<AbilityDef>.GetNamedSilentFail(parts[0]);
  var ability = def == null ? null : pawn.abilities?.AllAbilitiesForReading.FirstOrDefault(a => a.def == def);
  if (ability == null) return "This ability is no longer available";
  if (RitualSync.CalledOff(pawn, ability)) return null;
  var can = ability.CanCast;
  if (!can.Accepted) return can.Reason.NullOrEmpty() ? "This ability cannot be used now" : can.Reason;
  Replaying = true;
  try {
   if (c.Value == 1) {
    if (!TryGlobal(parts[1], out var global)) return "The target no longer exists";
    ability.QueueCastingJob(global);
    return null;
   }
   var map = pawn.MapHeld;
   if (map == null) return "Map no longer exists";
   if (!TryLocal(parts[1], map, out var target) || !TryLocal(parts[2], map, out var destination)) return "The target no longer exists";
   if (c.Value == Confirmed) { pawn.jobs.TryTakeOrderedJob(ability.GetJob(target, destination), JobTag.Misc); return null; }
   if (target.IsValid && (!ability.CanApplyOn(target) || !ability.verb.ValidateTarget(target, false))) return "This ability cannot be used on this target";
   ability.QueueCastingJob(target, destination);
   return null;
  } finally { Replaying = false; }
 }
}

[HarmonyPatch(typeof(Ability), nameof(Ability.QueueCastingJob), new[] { typeof(LocalTargetInfo), typeof(LocalTargetInfo) })]
static class AbilityCastLocalPatch {
 static bool Prefix(Ability __instance, LocalTargetInfo target, LocalTargetInfo destination) => !AbilityInput.Capture(__instance, target, destination);
}

[HarmonyPatch(typeof(Ability), nameof(Ability.QueueCastingJob), new[] { typeof(GlobalTargetInfo) })]
static class AbilityCastWorldPatch {
 static bool Prefix(Ability __instance, GlobalTargetInfo target) => !AbilityInput.Capture(__instance, target);
}
}
