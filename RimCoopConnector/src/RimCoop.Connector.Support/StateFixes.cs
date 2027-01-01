using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>
/// State that mods keep in static fields: it survives loading a game on the computer that has been playing, and a
/// guest that just joined does not have it. "Already checked this map", "do not try again before tick N", "computed
/// less than N ticks ago" then answer differently. Every listed field returns to the value it had before the first
/// game of this launch (collections are emptied) each time a game starts loading, on every computer alike.
/// </summary>
internal static class StaticStateReset {
 static readonly (string package, string type, string[] fields)[] list = {
  ("vanillaracesexpanded.fungoid", "VanillaRacesExpandedFungoid.StaticCollectionsClass", new[] { "pawns_and_xenotypes", "xenotypesAndMood" }),
  ("vanillaracesexpanded.fungoid", "VanillaRacesExpandedFungoid.MapComponent_CoalescenceTracker", new[] { "xenotypesAndMood_backup" }),
  ("Mlie.MoreFactionInteraction", "MoreFactionInteraction.World_Incidents.GenStep_HuntersLodge", new[] { "possibleRects" }),
  ("godsfathermixtape.worksitesexpanded", "MiningOutpost.WorksiteDigInPosts", new[] { "holdCacheMapId", "holdCacheTick", "holdCellCache" }),
  ("godsfathermixtape.worksitesexpanded", "MiningOutpost.JobGiver_DigInBreakPost", new[] { "standoffSince", "committedUntil" }),
  ("godsfathermixtape.worksitesexpanded", "MiningOutpost.WorkerRebellionUtility", new[] { "_mapIdCheckedForRebellion" }),
  ("godsfathermixtape.worksitesexpanded", "MiningOutpost.Defense.WorksiteDefenseBuildAI", new[] { "issueCooldownUntil", "lastIssueTick", "issueStreak", "lastStarvedMessageTick" }),
  ("godsfathermixtape.worksitesexpanded", "MiningOutpost.Defense.SackLootCache", new[] { "cachedMap", "cachedTick", "cachedByValue" }),
  ("godsfathermixtape.worksitesexpanded", "MiningOutpost.MercenaryCombatStance", new[] { "hunterCache", "cacheStamp" }),
  ("godsfathermixtape.worksitesexpanded", "MiningOutpost.OrbitalPlatformGating", new[] { "lastEngineCheckTick", "lastEngineCheckResult" }),
  ("godsfathermixtape.worksitesexpanded", "MiningOutpost.WorksiteGarrisonResolveUtility", new[] { "cachedTick", "cachedMapId", "cachedResult" }),
  ("godsfathermixtape.worksitesexpanded", "MiningOutpost.Orbital.OrbitalTurretScope", new[] { "playerShipCells", "shipCellsMapId", "shipCellsTick" }),
  ("godsfathermixtape.worksitesexpanded", "MiningOutpost.Orbital.OrbitalCombatScope", new[] { "shipCellsMap", "shipCellsTick", "shipCells" }),
  ("godsfathermixtape.worksitesexpanded", "MiningOutpost.Loot.GenStep_MasterLoot", new[] { "lastClaimedMapId" }),
  ("godsfathermixtape.worksitesexpanded", "MiningOutpost.Loot.KCSGLayoutTracker", new[] { "_chosenByMap" }),
  ("vanillaexpanded.gravship", "VanillaGravshipExpanded.Building_VacBarrier_Recolorable", new[] { "ColorClipboard" }),
  ("vanillaexpanded.gravship", "VanillaGravshipExpanded.GravEngineTracker", new[] { "LastFailedRecacheTick" }),
  ("OskarPotocki.VFE.Medieval2", "VFEMedieval.ResearchPatchesHelper", new[] { "lastCalculatedTick", "cachedFactor" }),
  ("hatti.qualitybuilder", "QualityBuilder._WorkGiver_ConstructFinishFrames", new[] { "lastKickTick" }),
  ("Ariandel.AriandelLibrary", "RimCoop.AriandelSupport", new[] { "asked" }),
  ("juanlopez2008.LightsOut", "LightsOut.Patches.ModCompatibility.Ideology.PatchTick", new[] { "_tick" }),
  // The pause between checks of the gene extraction queue doubles while nothing is found, and is not saved.
  ("radio14.PrisonerManagementPanel", "PrisonerManagementPanel.GeneExtraction.GeneExtractionScheduler_CheckInterval", new[] { "currentCheckInterval" }),
  // News ids carry a counter that only grows while the game runs.
  ("xwe1ss.thenews", "TheNews.NewsItem", new[] { "_eventIdCounter" }),
  ("Teiwaz.GTGTraderCore", "GTGTraderCore.GTGTC_WorldPawnGC_Accelerator", new[] { "PendingImmediateGC" }),
  // RimWorld: Waves: who is going under water, and the last "is there a route ashore" answer.
  ("patrickschwarzer.waves", "RimWorldWaves.Swimming", new[] { "Under", "routeMap", "routeTick", "routeExists" }),
  // "Make and wear": the request is not saved, so only a computer that was running when it was made has it.
  ("Andromeda.NiceInventoryTab", "NiceInventoryTab.BillFinished_Patch", new[] { "wearRequests" }),
  // A strike's countdown is not saved.
  // Computed once per tick or now and then, and otherwise kept: a game loaded at the same tick read the old value.
  ("vanillaexpanded.vee", "VEE.VEE_GenTemperature_OffsetFromSeasonCycle_Patch", new[] { "lastOffsetCachedTick", "cachedOffset" }),
  ("vanillaexpanded.vfecryptoforge", "VanillaQuestsExpandedCryptoforge.Cryptofreeze", new[] { "lastFireCountUpdateTick" }),
  ("oskarpotocki.vanillafactionsexpanded.core", "VEF.Maps.VanillaExpandedFramework_CompPowerPlantWater_CompTick_Patch", new[] { "cachedGameConditionMultiplier" }),
  // The launch that is being prepared (sent to everyone when it is chosen, not saved).
  ("vanillaexpanded.gravship", "VanillaGravshipExpanded.Dialog_BeginRitual_ShowRitualBeginWindow_Patch", new[] { "state", "IsNextLaunchGravlift", "IsGravliftLaunch" }),
  ("vanillaexpanded.gravship", "VanillaGravshipExpanded.SettlementProximityGoodwillUtility_CheckConfirmSettle_Patch", new[] { "targetTile" }),
  ("kazepsi.irbm", "IRBM.StrategicImpactCountdown", new[] { "timeLeft", "targetMaps" }),
  ("kentington.saveourship2", "SaveOurShip2.CompShipScanner", new[] { "researchSpeedCache" }),
  // Lists of the buildings of the game being played: the ones of an earlier game stayed in them.
  // Which targets the missiles' seekers have taken lately, and missiles waiting for a player's target.
  ("AOBA.Framework", "Fortified.GuidanceType", new[] { "claims" }),
  ("AOBA.Framework", "RimCoop.FortifiedSyncA", new[] { "Arrived", "Answered" }),
  ("AOBA.Framework", "Fortified.CompSignalTower", new[] { "cached" }),
  ("AOBA.Framework", "Fortified.CompShieldingDevice", new[] { "cache" }),
  ("AOBA.Framework", "Fortified.CompSubRelay", new[] { "allSubRelays" }),
  ("AOBA.Framework", "Fortified.CompCommandRelay", new[] { "allRelays" }),
  ("AOBA.Framework", "Fortified.CompBuildingMover", new[] { "ActiveSensorDoors" }),
  ("AOBA.Framework", "Fortified.QuestPart_FFF_SiteRaidController", new[] { "activeControllers" }),
  // Shields of psycasts, gathered once a tick: a game loaded at the same tick read the old ones.
  ("CETeam.CombatExtended", "CombatExtended.Compatibility.VanillaPsycastExpanded", new[] { "shieldZonesCacheTick", "shieldZones" }),
  // Fortified: when the last alarm letter came.
  ("AOBA.Framework", "Fortified.CompCamouflage", new[] { "lastNotified" }),
  ("AOBA.Framework", "Fortified.CompPerimeterScanner", new[] { "lastNotified" }),
  // Combat Extended purges forgotten pick-up orders once a day by this tick.
  ("CETeam.CombatExtended", "CombatExtended.Utility_HoldTracker", new[] { "_tickLastPurge" }),
  // InterRim: the radars found this tick are objects of the game that was open.
  ("kazepsi.irbm", "IRBM.RadarUtility", new[] { "lastCacheTick", "cachedRadars" }),
  // Vanilla Expanded: a game component remembered from the first game that was open on this computer.
  ("VanillaExpanded.VanillaSocialInteractionsExpanded", "VanillaSocialInteractionsExpanded.VSIE_Utils", new[] { "sManager" }),
  ("OskarPotocki.VanillaFactionsExpanded.Core", "VEF.Planet.Dialog_Hire", new[] { "hiredIdeo" }),
  ("VanillaExpanded.VPsycastsE", "VanillaPsycastsExpanded.NearbyFocusBoostCachingUtility", new[] { "cachedInfo" }),
  ("VanillaExpanded.SuperHeroGenes", "SuperHeroGenesBase.HarmonyPatches", new[] { "cache" }),
  // A RimWorld of Magic: the enemy a living wall goes for is one for the whole program and is not saved.
  ("Torann.ARimworldOfMagic", "TorannMagic.FlyingObject_LivingWall", new[] { "closestThreat" }),
  // Fertile ground, overdriven pawns, weapon copy counters and the outfit of the undead: all of the game played
  // before. The outfit kept that way was a new one on a computer that had just started the game.
  ("Torann.ARimworldOfMagic", "TorannMagic.ModOptions.Constants", new[] { "growthCells", "overdrivePawns", "lastGrowthMoteTick", "bypassPrediction", "pawnInFlight", "undeadApparelPolicy", "technoWeaponCount", "pistolSpecCount", "rifleSpecCount", "shotgunSpecCount", "reducedGizmoList" }),
  // What the quest loot already holds is counted on top of the loot of every quest before it.
  ("Torann.ARimworldOfMagic", "TorannMagic.ItemCollectionGenerator_Internal_Arcane", new[] { "collectiveMarketValue" }),
  // Filled as things appear and never emptied: the game that was open before stayed in them.
  ("sarg.geneticrim", "GeneticRim.StaticCollectionsClass", new[] { "mech_antennas", "failures_in_map", "humanoid_hybrids", "horse_hybrids" }),
  ("oskarpotocki.vanillafactionsexpanded.core", "VEF.AnimalBehaviours.StaticCollectionsClass", new[] { "numberOfAnimalControlHubsBuilt" }),
  // Zone colours are dealt in turn, counted since the game was started.
  ("VanillaExpanded.VPlantsEMorePlants", "VanillaPlantsExpandedMorePlants.Zone_GrowingFlowerGarden", new[] { "nextFlowerGardenZoneColorIndex" }),
  ("VanillaExpanded.VPlantsEMorePlants", "VanillaPlantsExpandedMorePlants.Zone_GrowingSandy", new[] { "nextSandyZoneColorIndex" }),
  ("VanillaExpanded.VPlantsEMorePlants", "VanillaPlantsExpandedMorePlants.Zone_GrowingAquatic", new[] { "nextAquaticZoneColorIndex" }),
  ("VanillaExpanded.VPlantsEMushrooms", "VanillaPlantsExpandedMushrooms.Zone_GrowingMushroom", new[] { "nextMushroomZoneColorIndex" }),
  ("VanillaExpanded.VPlantsEFlowers", "VanillaPlantsExpandedFlowers.Zone_BloomingFlowerZone", new[] { "nextFlowerGardenZoneColorIndex" }),
  // Copied from the animal database building only now and then.
  // Vanilla Achievements Expanded: colonists of every game opened on this computer, never emptied.
  ("vanillaexpanded.achievements", "AchievementsExpanded.StaticCollections", new[] { "colonyPawns" }),
  // Level Up: when each pawn last had its level-up shown.
  ("Krafs.LevelUp", "LevelUp.Settings", new[] { "timerCache" }),
  ("sarg.alphamemes", "AlphaMemes.StaticCollections", new[] { "analyzedAnimals", "databaseCompletion" }),
  // Zombies far from home wander by the loudness of the night, recounted only now and then.
  ("brrainz.zombieland", "ZombieLand.ZombieStateHandler", new[] { "creepyAmbientSoundVolumes" }),
  // Vanilla Factions Expanded - Tribals: the large fires of every game opened in this launch.
  ("OskarPotocki.VFE.Tribals", "VFETribals.LargeFire", new[] { "largeFires" }),
  // Whether the colony's precept speeds drones up, remembered for the tick it was asked in.
  ("vanillaquestsexpanded.dronefactory", "VanillaQuestsExpandedDroneFactory.StatPart_DroneWorkspeedStatOffset", new[] { "lastPreceptCheckTick" }),
  // VFE Mechanoids: the places an attack party's outpost may stand pile up from map to map, so the pick depended
  // on what this computer had generated before; the other two lists keep the buildings of an earlier game.
  ("OskarPotocki.VFE.Mechanoid", "VFEMech.GenStep_MechanoidAttackParty", new[] { "possibleRects" }),
  ("OskarPotocki.VFE.Mechanoid", "VFEMech.CompPropaganda", new[] { "compPropagandas" }),
  ("OskarPotocki.VFE.Mechanoid", "VFEMech.CompMechaniteReinforcer", new[] { "compMechaniteReinforcers" }),
 };

 static List<(FieldInfo field, object? initial)>? fields;

 static List<(FieldInfo, object?)> Collect() {
  var result = new List<(FieldInfo, object?)>();
  foreach (var (_, typeName, names) in list) {
   var type = AccessTools.TypeByName(typeName);
   if (type == null) continue;
   foreach (var name in names) {
    var field = AccessTools.Field(type, name);
    if (field != null) result.Add((field, field.GetValue(null)));
    else Log.Warning("[RimCoop] Static state not found, the mod has changed: " + typeName + "." + name);
   }
  }
  return result;
 }

 internal static void Reset() {
  try {
   // The first call is before the first game of the launch: the values are the mods' own initial ones.
   fields ??= Collect();
   foreach (var (field, initial) in fields) {
    var value = field.GetValue(null);
    // Only collections are emptied: a remembered game object (a map) goes back to its initial null.
    var clear = value is System.Collections.IEnumerable && !(value is string) && !(value is Thing) ? value.GetType().GetMethod("Clear", Type.EmptyTypes) : null;
    if (clear != null) clear.Invoke(value, null);
    else if (!field.IsInitOnly) field.SetValue(null, initial);
   }
  } catch (Exception e) { Log.Warning("[RimCoop] Could not reset the static state of mods: " + e.Message); }
 }
}

[HarmonyPatch]
static class StaticStateResetPatch {
 static IEnumerable<MethodBase> TargetMethods() => new[] { AccessTools.Method(typeof(Game), nameof(Game.LoadGame)), AccessTools.Method(typeof(Game), nameof(Game.InitNewGame)) };
 static void Prefix() => StaticStateReset.Reset();
}

/// <summary>Vanilla Expanded Framework spreads the work of its terrain over ticks by the object's address hash,
/// which differs between computers: heat, power and temperature control ran on different ticks.</summary>
[ForMod(ClockFixes.VanillaExpanded)]
[HarmonyPatch]
static class VanillaExpandedTerrainHashPatch {
 static MethodInfo? Target => ClockFixes.Method("VEF.Maps.ActiveTerrainUtility", "HashCodeToMod");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 // Looked up once per type: this runs for every special terrain on every tick.
 static readonly Dictionary<Type, FieldInfo?> parents = new Dictionary<Type, FieldInfo?>();
 static FieldInfo? position;

 static bool Prefix(object __0, int __1, ref int __result) {
  if (__1 <= 0 || __0 is IntVec3) return true;
  if (!parents.TryGetValue(__0.GetType(), out var parent)) parents[__0.GetType()] = parent = AccessTools.Field(__0.GetType(), "parent");
  var instance = parent?.GetValue(__0);
  if (instance == null) return true;
  position ??= AccessTools.Field(instance.GetType(), "positionInt");
  if (!(position?.GetValue(instance) is IntVec3 cell)) return true;
  __result = ((cell.x * 397 ^ cell.z) & int.MaxValue) % __1;
  return false;
 }
}
}
