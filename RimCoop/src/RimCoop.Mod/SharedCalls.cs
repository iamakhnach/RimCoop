using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace RimCoop {
/// <summary>
/// Orders of this player's interface that are more than one call of a game method, or need a check when they run.
/// Every method here is synchronized (CallSync.Specs lists them): called from the interface it is sent, and its body
/// runs inside the shared simulation on every peer. In a single-player game it simply runs.
/// </summary>
internal static class SharedCalls {
 /// <summary>The order is no longer possible: the player who gave it is told why.</summary>
 internal sealed class Refused : Exception { internal Refused(string message) : base(message) { } }

 internal static bool Capturing => EditWatch.Active && !Session.InSimulation;

 /// <summary>Buttons whose whole dialog runs on this computer; what they decide on is sent from here.</summary>
 internal static bool OwnsButton(Command c) {
  if (c is Command_SetTargetFuelLevel || c is Command_Settle || AtmosphericHeaterButtonPatch.Is(c)) return true;
  var owner = (c as Command_Action)?.action?.Method.DeclaringType;
  while (owner?.DeclaringType != null) owner = owner.DeclaringType;
  return owner == typeof(CaravanMergeUtility);
 }

 [MethodImpl(MethodImplOptions.NoInlining)]
 internal static void SetTargetFuel(List<CompRefuelable> refuelables, int level) {
  foreach (var fuel in refuelables) fuel.TargetFuelLevel = level;
 }

 [MethodImpl(MethodImplOptions.NoInlining)]
 internal static void SettleCaravan(Caravan caravan, PlanetTile tile) {
  if (!caravan.IsPlayerControlled || caravan.Tile != tile) throw new Refused("The caravan moved or is no longer available");
  if (!TileFinder.IsValidTileForNewSettlement(tile)) throw new Refused("A settlement cannot be founded on this tile");
  SettleInEmptyTileUtility.Settle(caravan);
 }

 [MethodImpl(MethodImplOptions.NoInlining)]
 internal static void SettleMap(Map map) {
  if (map.Parent == null || !map.Parent.CanBeSettled.Accepted) throw new Refused("This choice is no longer available");
  SettleInExistingMapUtility.Settle(map);
 }

 [MethodImpl(MethodImplOptions.NoInlining)]
 internal static void StartBestowing(Pawn bestower, List<Pawn> pawns) {
  var toil = bestower.Spawned ? bestower.GetLord()?.CurLordToil as LordToil_BestowingCeremony_Wait : null;
  if (toil == null || pawns.Count == 0 || pawns.Any(p => p == null || !p.Spawned || p.Dead || p.Map != bestower.Map)) throw new Refused("This choice is no longer available");
  AccessTools.Method(typeof(LordToil_BestowingCeremony_Wait), "StartRitual").Invoke(toil, new object[] { pawns });
 }

 /// <param name="index">The entry of the monument's sketch whose kind to place; -1 places all of them.</param>
 [MethodImpl(MethodImplOptions.NoInlining)]
 internal static void PlaceMonumentBlueprints(MonumentMarker marker, int index, ThingDef? stuff) {
  if (!marker.Spawned || index >= marker.sketch.Buildables.Count) throw new Refused("This choice is no longer available");
  if (index < 0) AccessTools.Method(typeof(MonumentMarker), "PlaceAllBlueprints").Invoke(marker, new object?[] { stuff });
  else AccessTools.Method(typeof(MonumentMarker), "PlaceBlueprintsSimilarTo").Invoke(marker, new object?[] { marker.sketch.Buildables[index], stuff });
 }

 [MethodImpl(MethodImplOptions.NoInlining)]
 internal static void CancelHemogenOperation(Pawn pawn) {
  var bill = pawn.BillStack?.Bills.FirstOrDefault(b => b.recipe == RecipeDefOf.ExtractHemogenPack);
  if (bill != null) pawn.BillStack!.Delete(bill);
 }

 /// <param name="arrival">The arrival action as JobSync.EncodeFields writes it, in Base64 (its separators are ours too).</param>
 [MethodImpl(MethodImplOptions.NoInlining)]
 internal static void LaunchCaravanShuttle(Caravan caravan, PlanetTile tile, string arrival) {
  if (!caravan.IsPlayerControlled || caravan.Shuttle == null || !tile.Valid || !CaravanShuttleUtility.CanLaunchCaravanShuttle(caravan).Accepted) throw new Refused("The transport is no longer available");
  string text = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(arrival));
  CaravanShuttleUtility.LaunchShuttle(caravan, tile, text.Length == 0 ? null : JobSync.DecodeFields<TransportersArrivalAction>(text));
  if (!caravan.Destroyed) throw new Refused("The transport could not launch");
 }

 [MethodImpl(MethodImplOptions.NoInlining)]
 internal static void DropFromOutfitStand(Building_OutfitStand stand, Thing thing) {
  if (!stand.Spawned || !stand.HeldItems.Contains(thing)) throw new Refused("The target no longer exists");
  if (!stand.OccupiedRect().AdjacentCells.Where(c => c.InBounds(stand.Map) && c.Walkable(stand.Map)).TryRandomElement(out var cell)) cell = stand.Position;
  if (stand.TryDrop(thing, cell, ThingPlaceMode.Near, 1, out var dropped) && dropped.TryGetComp(out CompForbiddable forbiddable)) forbiddable.Forbidden = true;
 }

 [MethodImpl(MethodImplOptions.NoInlining)]
 internal static void ChooseStatueSubject(CompStatue statue) => StatueSubjectPatch.Choose(statue);

 [MethodImpl(MethodImplOptions.NoInlining)]
 internal static void TakeOffLoadList(Thing owner, int index, ThingDef def, int count) => LeftToLoadPatch.Apply(owner, index, def, count);

 [MethodImpl(MethodImplOptions.NoInlining)]
 internal static void SendNociosphere(CompNociosphere sphere, Pawn caster, int x, int z) {
  var cell = new IntVec3(x, 0, z);
  if (!caster.Spawned || !cell.InBounds(caster.Map) || cell.Fogged(caster.Map) || !sphere.ValidateTarget(caster, showMessages: false)) throw new Refused("This choice is no longer available");
  NociosphereSendPatch.Destination(sphere) = cell;
  caster.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.InteractThing, sphere.parent), JobTag.Misc);
 }

 [MethodImpl(MethodImplOptions.NoInlining)]
 internal static void HoldEntity(Pawn carrier, Thing entity, bool transfer, Thing? source, Thing platform) {
  if (!carrier.Spawned || !platform.Spawned || platform.TryGetComp<CompEntityHolder>()?.HeldPawn != null) throw new Refused("This choice is no longer available");
  bool taken = transfer && !carrier.CanReserve(platform);
  foreach (var other in platform.Map.listerThings.ThingsInGroup(ThingRequestGroup.EntityHolder).OfType<Building_HoldingPlatform>())
   if (other.HeldPawn != null && other.HeldPawn != entity && other.HeldPawn.TryGetComp<CompHoldingPlatformTarget>()?.targetHolder == platform) taken = true;
  if (taken) throw new Refused("MessageHolderReserved".Translate(platform.Label));
  var held = entity.TryGetComp<CompHoldingPlatformTarget>();
  if (held != null) held.targetHolder = platform;
  var job = transfer ? JobMaker.MakeJob(JobDefOf.TransferBetweenEntityHolders, source, platform, entity) : JobMaker.MakeJob(JobDefOf.CarryToEntityHolder, platform, entity);
  job.count = 1;
  carrier.jobs.TryTakeOrderedJob(job, JobTag.Misc);
  if (!platform.SafelyContains(entity)) Messages.Message("MessageTargetBelowMinimumContainmentStrength".Translate(platform.Label, entity.Label), MessageTypeDefOf.ThreatSmall);
 }

 [MethodImpl(MethodImplOptions.NoInlining)]
 internal static void Push(CompPushable what, Pawn pawn, int x, int z) {
  var cell = new IntVec3(x, 0, z);
  if (!what.canBePushed || !what.parent.Spawned || !pawn.Spawned || pawn.Map != what.parent.Map || !cell.InBounds(pawn.Map)) throw new Refused("This choice is no longer available");
  var job = JobMaker.MakeJob(JobDefOf.HaulToCell, what.parent, cell);
  job.count = 1;
  pawn.jobs.StartJob(job, JobCondition.InterruptForced);
 }

 [MethodImpl(MethodImplOptions.NoInlining)]
 internal static void OrderMonolith(Building_VoidMonolith monolith, Pawn pawn) => monolith.OrderForceTarget(pawn);

 [MethodImpl(MethodImplOptions.NoInlining)]
 internal static void ChangeHeater(Comp_AtmosphericHeater heater, float offset) => AtmosphericHeaterButtonPatch.Change(heater, offset);

 /// <param name="now">The developer's window dyes at once; the station leaves the wish for the pawn to carry out.</param>
 [MethodImpl(MethodImplOptions.NoInlining)]
 internal static void DyeOutfit(Pawn pawn, List<Apparel> apparel, List<UnityEngine.Color> colors, bool now) {
  for (int i = 0; i < apparel.Count; i++) {
   if (!now) { apparel[i].DesiredColor = colors[i]; continue; }
   apparel[i].DrawColor = colors[i];
   apparel[i].Notify_ColorChanged();
   apparel[i].DesiredColor = null;
  }
  pawn.mindState.Notify_OutfitChanged();
 }

 [MethodImpl(MethodImplOptions.NoInlining)]
 internal static void SetLook(Pawn pawn, HairDef? hair, BeardDef? beard, TattooDef? face, TattooDef? body, BodyTypeDef? bodyType, HeadTypeDef? head, bool ownSkin, UnityEngine.Color skin) {
  pawn.story.hairDef = hair; pawn.style.beardDef = beard; pawn.style.FaceTattoo = face; pawn.style.BodyTattoo = body;
  pawn.story.bodyType = bodyType; pawn.story.headType = head;
  pawn.story.skinColorOverride = ownSkin ? skin : (UnityEngine.Color?)null;
  pawn.style.Notify_StyleItemChanged();
 }

 [MethodImpl(MethodImplOptions.NoInlining)]
 internal static void StartBiosculpting(CompBiosculpterPod pod, Pawn hauler, Pawn biosculptee, string cycle, bool carry) {
  var chosen = pod.GetCycle(cycle);
  if (chosen == null || !pod.parent.Spawned || !hauler.Spawned || !biosculptee.Spawned || pod.CannotUseNowReason() != null) throw new Refused("This choice is no longer available");
  pod.PrepareCycleJob(hauler, biosculptee, chosen, carry ? pod.MakeCarryToBiosculpterJob(biosculptee) : pod.EnterBiosculpterJob());
 }
}

/// <summary>The bestowing of a title has a role window but no ritual behind it: its "Begin" goes straight to the lord's
/// StartRitual, past the patch on rituals, so the ceremony started only for the player who pressed it.</summary>
[HarmonyPatch(typeof(LordToil_BestowingCeremony_Wait), "StartRitual")]
static class BestowingStartPatch {
 static readonly AccessTools.FieldRef<LordToil_BestowingCeremony_Wait, Pawn> bestower = AccessTools.FieldRefAccess<LordToil_BestowingCeremony_Wait, Pawn>("bestower");
 static bool Prefix(LordToil_BestowingCeremony_Wait __instance, List<Pawn> pawns) {
  if (!SharedCalls.Capturing) return true;
  SharedCalls.StartBestowing(bestower(__instance), pawns);
  return false;
 }
}

/// <summary>AddPermit does not look at the points itself (the card's button does), and two players may press it for the
/// same pawn before either press has run.</summary>
[HarmonyPatch(typeof(Pawn_RoyaltyTracker), nameof(Pawn_RoyaltyTracker.AddPermit))]
static class AddPermitCheckPatch {
 static void Prefix(Pawn_RoyaltyTracker __instance, RoyalTitlePermitDef permit, Faction faction) {
  if (CallSync.Replaying > 0 && !permit.AvailableForPawn(__instance.pawn, faction)) throw new SharedCalls.Refused("This choice is no longer available");
 }
}

/// <summary>"Place blueprints" of a monument marker places them at once when there is at most one stuff to pick, from a
/// button that is otherwise a menu (and so is pressed on this computer): they appeared only for the player who pressed.</summary>
[HarmonyPatch(typeof(MonumentMarker), "PlaceAllBlueprints")]
static class MonumentPlaceAllPatch {
 static bool Prefix(MonumentMarker __instance, ThingDef? preferredStuffIfNone) {
  if (!SharedCalls.Capturing) return true;
  SharedCalls.PlaceMonumentBlueprints(__instance, -1, preferredStuffIfNone);
  return false;
 }
}

[HarmonyPatch(typeof(MonumentMarker), "PlaceBlueprintsSimilarTo")]
static class MonumentPlaceKindPatch {
 static bool Prefix(MonumentMarker __instance, SketchBuildable buildable, ThingDef? preferredStuffIfNone) {
  if (!SharedCalls.Capturing) return true;
  SharedCalls.PlaceMonumentBlueprints(__instance, __instance.sketch.Buildables.IndexOf(buildable), preferredStuffIfNone);
  return false;
 }
}

/// <summary>A monument's sketch is turned by drawing it: the ghost under a player's cursor turns the sketch of that
/// computer only, while the rules read the sketch as it happens to stand. In co-op it is turned to the rotation the
/// rule is about before the rule reads it.</summary>
[HarmonyPatch]
static class MonumentSketchRotationPatch {
 static IEnumerable<System.Reflection.MethodBase> TargetMethods() {
  yield return AccessTools.PropertyGetter(typeof(MonumentMarker), nameof(MonumentMarker.AllDone));
  yield return AccessTools.Method(typeof(MonumentMarker), nameof(MonumentMarker.IsPart));
  yield return AccessTools.Method(typeof(MonumentMarker), nameof(MonumentMarker.AllowsPlacingBlueprint));
  yield return AccessTools.Method(typeof(MonumentMarker), "PlaceAllBlueprints");
  yield return AccessTools.Method(typeof(MonumentMarker), "PlaceBlueprintsSimilarTo");
 }
 static void Prefix(MonumentMarker __instance) {
  if (Session.InSimulation && __instance.Spawned) __instance.sketch.Rotate(__instance.Rotation);
 }
}

/// <summary>The quest's replacement of a destroyed monument copies the sketch as it stands, without its rotation.</summary>
[HarmonyPatch(typeof(QuestPart_DropMonumentMarkerCopy), nameof(QuestPart_DropMonumentMarkerCopy.Notify_QuestSignalReceived))]
static class MonumentCopyRotationPatch {
 static void Prefix(Signal signal) {
  if (Session.InSimulation && signal.args.TryGetArg("SUBJECT", out MonumentMarker marker)) marker.sketch.Rotate(marker.Rotation);
 }
}

/// <summary>Installing a monument: the check of the place assumes the sketch already stands as the ghost does.</summary>
[HarmonyPatch(typeof(PlaceWorker_MonumentMarker), nameof(PlaceWorker_MonumentMarker.AllowsPlacing))]
static class MonumentPlacingRotationPatch {
 static void Prefix(Rot4 rot, Thing thing) {
  if (Session.InSimulation && thing is MonumentMarker marker) marker.sketch.Rotate(rot);
 }
}

[HarmonyPatch(typeof(SettleInEmptyTileUtility), nameof(SettleInEmptyTileUtility.Settle))]
static class SettleCaravanPatch {
 static bool Prefix(Caravan caravan) {
  if (!SharedCalls.Capturing) return true;
  SharedCalls.SettleCaravan(caravan, caravan.Tile);
  return false;
 }
}

[HarmonyPatch(typeof(SettleInExistingMapUtility), nameof(SettleInExistingMapUtility.Settle))]
static class SettleMapPatch {
 static bool Prefix(Map map) {
  if (!SharedCalls.Capturing) return true;
  SharedCalls.SettleMap(map);
  return false;
 }
}

/// <summary>The game changes the owner type of beds once a screen frame, against a double press. Two players' commands may
/// run in one frame on one computer and in two on another: inside the shared simulation every one of them counts.</summary>
[HarmonyPatch(typeof(Building_Bed), nameof(Building_Bed.SetBedOwnerTypeByInterface))]
static class BedOwnerFramePatch {
 static readonly AccessTools.FieldRef<int> lastFrame = AccessTools.StaticFieldRefAccess<int>(AccessTools.Field(typeof(Building_Bed), "lastBedOwnerSetChangeFrame"));
 static void Prefix() { if (Session.InSimulation) lastFrame() = -1; }
}

/// <summary>The "target fuel level" button works on every selected building of its kind, which it collects while it is pressed.</summary>
[HarmonyPatch(typeof(Command_SetTargetFuelLevel), nameof(Command_SetTargetFuelLevel.ProcessInput))]
static class TargetFuelButtonPatch {
 static readonly AccessTools.FieldRef<Command_SetTargetFuelLevel, List<CompRefuelable>> group = AccessTools.FieldRefAccess<Command_SetTargetFuelLevel, List<CompRefuelable>>("refuelables");
 static readonly AccessTools.FieldRef<Dialog_Slider, Action<int>> confirm = AccessTools.FieldRefAccess<Dialog_Slider, Action<int>>("confirmAction");
 static void Postfix(Command_SetTargetFuelLevel __instance) {
  if (!SharedCalls.Capturing || !(Find.WindowStack.Windows.LastOrDefault(w => w is Dialog_Slider) is Dialog_Slider slider)) return;
  var refuelables = group(__instance)?.Distinct().ToList();
  if (refuelables != null) confirm(slider) = level => SharedCalls.SetTargetFuel(refuelables, level);
 }
}
}
