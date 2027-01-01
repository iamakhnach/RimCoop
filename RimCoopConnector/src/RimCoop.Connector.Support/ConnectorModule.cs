using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Linq;
using Verse;

namespace RimCoop {
/// <summary>
/// Connects the support of third-party mods to RimCoop (<see cref="ModHooks"/>). RimCoop Connector calls
/// <see cref="Start"/> from its constructor, once it knows RimCoop has the same version.
/// </summary>
public static class ConnectorModule {
 /// <summary>Before the other mods' constructors: they look for the Multiplayer API there.</summary>
 public static void Start() {
  OwnCode.Add(typeof(ConnectorModule).Assembly);
  Connect();
  CoopMod.AddPatches(typeof(ConnectorModule).Assembly);
  MpApi.MpBridge.Install();
 }

 static void Connect() {
  ModHooks.Register = Register;
  ModHooks.Rewrite = ModDeterminism.Install;
  ModHooks.Update = () => {
   MpApi.MpBridge.Update(); ModWindowWatch.Update(); CharacterEditorDraft.Update(); if (CharacterEditorSupport.Present) CharacterEditorBodySizePatch.Update();
#if RIMCOOP_QA
   QaCharacterEditor.Update();
#endif
  };
  ModHooks.StartupCheck = () => {
   // RimCoop's own list of what mods synchronize.
   MpApi.MpBridge.LoadCatalog();
   MpApi.MpBridge.CheckEnabled();
  };
  ModHooks.SimulationBatch = ModDeterminism.BeginBatch;
  ModHooks.ColonyReloading = MpApi.MpBridge.DropPending;
  ModHooks.SyncedByMod = MpApi.MpBridge.SyncedByMod;
  ModHooks.HoldsClock = MpApi.MpBridge.HoldsClock;

  ModHooks.EditedGizmos = ModGizmoSettings.Find;

  ModHooks.SharedSettings = SharedSettings;
  ModHooks.SettingName = key => HugsLibSync.IsKey(key) ? HugsLibSync.Name(key) : null;
  ModHooks.ApplySetting = HugsLibSync.Apply;

  ModHooks.RowBadge = (row, meta) => {
   try { ModCompatBook.DrawBadge(row, meta); }
   catch (Exception e) { Log.ErrorOnce("[RimCoop] Mod compatibility tag failed: " + e, 0x52434D01); }
  };
  ModHooks.Compat = meta => { var status = ModCompatBook.InfoOf(meta).Status; return (status, ModCompatBook.ColorOf(status)); };
  ModHooks.OpenCatalog = () => Find.WindowStack.Add(new ModCatalogWindow());

  ModHooks.EditorPresent = () => CharacterEditorSupport.Present;
  ModHooks.PlanDraft = CharacterEditorDraft.Plan;
  ModHooks.DraftAnswered = CharacterEditorDraft.Answered;
  ModHooks.StartingPawnsReplaced = CharacterEditorSupport.FollowPawns;
 }

 static void Register() {
  if (ModSupport.Active(AllowToolSupport.PackageId)) { AllowToolSupport.Register(); Log.Message("[RimCoop] Co-op support for Allow Tool enabled."); }
  if (ModSupport.Active(AdaptiveStorageSupport.PackageId)) { AdaptiveStorageSupport.Register(); Log.Message("[RimCoop] Co-op support for Adaptive Storage Framework enabled."); }
  GearMarkSupport.Register();
  if (ModSupport.Active(CustomizeWeaponSupport.PackageId)) CustomizeWeaponSupport.Register();
  if (ModSupport.Active(HostageTakerSupport.PackageId)) HostageTakerSupport.Register();
  NewModsSupport.Register();
  if (ModSupport.Active(WorksitesSupport.PackageId)) { WorksitesSupport.Register(); Log.Message("[RimCoop] Co-op support for Worksites Expanded enabled."); }
  if (ModSupport.Active(ReplaceStuffSupport.PackageId)) { ReplaceStuffSupport.Register(); Log.Message("[RimCoop] Co-op support for Replace Stuff enabled."); }
  DesignatorPickSupport.Register();
  if (ModSupport.Active(MoreDoorVariantsSupport.PackageId)) MoreDoorVariantsSupport.Register();
  if (ModSupport.Active(WeatheringSupport.PackageId)) WeatheringSupport.Register();
  if (ModSupport.Active(MedievalOverhaulSupport.PackageId)) { MedievalOverhaulSupport.Register(); Log.Message("[RimCoop] Co-op support for Medieval Overhaul enabled."); }
  if (ModSupport.Active(ProcessorFrameworkSupport.PackageId)) { ProcessorFrameworkSupport.Register(); Log.Message("[RimCoop] Co-op support for Processor Framework enabled."); }
  // Closing the gene list starts the checks of its queue over: the click is one player's, the pause is the game's.
  if (ModSupport.Active("radio14.PrisonerManagementPanel") && AccessTools.Method("PrisonerManagementPanel.GeneExtraction.GeneExtractionScheduler_CheckInterval:Reset") is { } geneQueueReset) MpApi.MpBridge.SyncMethod(geneQueueReset);
  if (ModSupport.Active(RpgInventoryCeSupport.PackageId)) RpgInventoryCeSupport.Register();
  if (ModSupport.Active(AriandelSupport.PackageId)) { AriandelSupport.Register(); Log.Message("[RimCoop] Co-op support for Ariandel Library enabled."); }
  if (ModSupport.Active(AncotSupport.PackageId)) { AncotSupport.Register(); Log.Message("[RimCoop] Co-op support for Ancot Library enabled."); }
  if (ModSupport.Active(SimpleSidearmsSupport.PackageId) && SimpleSidearmsSupport.Available) { SimpleSidearmsSupport.Register(); Log.Message("[RimCoop] Co-op support for Simple Sidearms enabled."); }
  if (ModSupport.Active(NiceInventoryTabSupport.PackageId)) NiceInventoryTabSupport.Register();
  if (ModSupport.Active(AlphaPrefabsSupport.PackageId)) { AlphaPrefabsSupport.Register(); Log.Message("[RimCoop] Co-op support for Alpha Prefabs enabled."); }
  if (ModSupport.Active(UniversalTradeHubSupport.PackageId)) { UniversalTradeHubSupport.Register(); Log.Message("[RimCoop] Co-op support for Universal Trade Hub enabled."); }
  if (ModSupport.Active(TheNewsSupport.PackageId)) { TheNewsSupport.Register(); Log.Message("[RimCoop] Co-op support for The News enabled."); }
  if (ModSupport.Active(PerformanceOptimizerSupport.PackageId) && PerformanceOptimizerSupport.Available) { PerformanceOptimizerSupport.Register(); Log.Message("[RimCoop] Co-op support for Performance Optimizer enabled."); }
  if (ModSupport.Active(GtgTraderSupport.PackageId)) { GtgTraderSupport.Register(); Log.Message("[RimCoop] Co-op support for GTG Trader Core enabled."); }
  if (ModSupport.Active(FacialAnimationFix.PackageId)) FacialAnimationFix.Register();
  if (ModSupport.Active(BraveNewFrontierSupport.PackageId)) BraveNewFrontierSupport.Register();
  if (ModSupport.Active(MintMinimapSupport.PackageId)) { MintMinimapSupport.Register(); Log.Message("[RimCoop] Co-op support for Dubs Mint Minimap enabled."); }
  if (ModSupport.Active(ModFixes.ChooseWhereToLand)) ChooseWhereToLandSupport.Register();
  AndromedaSupport.Register();
  if (ModSupport.Active(IrbmSupport.PackageId)) IrbmSupport.Register();
  if (ModSupport.Active(SaveOurShipSupport.PackageId)) { SaveOurShipSupport.Register(); SaveOurShipMove.Register(); SaveOurShipOrders.Register(); }
  if (ModSupport.Active(CombatExtendedSupport.PackageId)) { CombatExtendedSupport.Register(); CombatExtendedArtillery.Register(); CombatExtendedWindows.Register(); }
  if (ModSupport.Active(DefensivePositionsSupport.PackageId)) DefensivePositionsSupport.Register();
  if (ModSupport.Active(RimatomicsSupport.PackageId)) RimatomicsSupport.Register();
  if (ModSupport.Active(RatkinSupport.PackageId)) RatkinSupport.Register();
  if (ModSupport.Active(AbilityUserSupport.PackageId)) AbilityUserSupport.Register();
  if (ModSupport.Active(TorannMagicSupport.PackageId)) TorannMagicSupport.Register();
  if (ModSupport.Active(TorannMagicSupport.PackageId)) TorannMagicGolems.Register();
  if (ModSupport.Active(ModFixes.VehicleFramework)) { VehicleTargeting.Register(); VehicleWindows.Register(); VehicleControls.Register(); }
  if (ModSupport.Active(MeleeAnimationSupport.PackageId)) MeleeAnimationOptions.Register();
  if (ModSupport.Active(FortifiedSupport.PackageId)) { FortifiedSupport.Register(); FortifiedSyncA.Register(); FortifiedSorties.Register(); FortifiedAirSupport.Register(); FortifiedSyncB.Register(); FortifiedSyncC.Register(); }
  if (ModSupport.Active(AncotSupport.PackageId)) AncotLandingSupport.Register();
  if (ModSupport.Active(BorgSupport.PackageId)) BorgSupport.Register();
  if (ModSupport.Active(DubsBadHygieneSupport.PackageId)) DubsBadHygieneSupport.Register();
  ModWindows.Register();
  ModTradingWindows.Register();
  if (ModSupport.Active(TradingMarkupFix.PackageId)) TradingMarkupFix.Register();
  ModWaveWindows.Register();
  ModMoreActions.Register();
  VanillaExpandedSupport.Register();
  if (ModSupport.Active(QuickUnloadSupport.PackageId) && QuickUnloadSupport.Available) { QuickUnloadSupport.Register(); Log.Message("[RimCoop] Co-op support for Inventory Management enabled."); }
  if (ModSupport.Active(DubsMintMenusSupport.PackageId)) DubsMintMenusSupport.Register();
  if (ModSupport.Active(RomanceOnTheRimSupport.PackageId)) RomanceOnTheRimSupport.Register();
  if (ModSupport.Active(TriumphantResearchSupport.PackageId)) TriumphantResearchSupport.Register();
  if (ModSupport.Active(SmartMedicineSupport.PackageId)) SmartMedicineSupport.Register();
  if (ModSupport.Active(BlueprintsSupport.PackageId)) BlueprintsSupport.Register();
 }

 static IEnumerable<KeyValuePair<string, string>> SharedSettings() {
  var values = new List<KeyValuePair<string, string>>();
  if (ModSupport.Active(AllowToolSupport.PackageId)) values.AddRange(AllowToolSupport.SharedSettings());
  values.AddRange(HugsLibSync.Collect());
  return values;
 }
}
}
