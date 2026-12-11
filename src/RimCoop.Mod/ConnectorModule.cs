using System;
using System.Collections.Generic;
using System.Linq;
using Verse;

namespace RimCoop {
/// <summary>
/// Connects the support of third-party mods to <see cref="ModHooks"/>. Everything named here moves to
/// RimCoop Connector; RimCoop's own code does not name it.
/// </summary>
internal static class ConnectorModule {
 internal static void Connect() {
  ModHooks.Install = MpApi.MpBridge.Install;
  ModHooks.Register = Register;
  ModHooks.Rewrite = ModDeterminism.Install;
  ModHooks.Update = () => { MpApi.MpBridge.Update(); ModWindowWatch.Update(); };
  ModHooks.StartupCheck = MpApi.MpBridge.CheckEnabled;
  ModHooks.SimulationBatch = ModDeterminism.BeginBatch;
  ModHooks.SyncedByMod = MpApi.MpBridge.SyncedByMod;

  ModHooks.SharedSettings = SharedSettings;
  ModHooks.SettingName = key => HugsLibSync.IsKey(key) ? HugsLibSync.Name(key) : null;
  ModHooks.ApplySetting = HugsLibSync.Apply;

  ModHooks.Compat = meta => { var status = ModCompatBook.InfoOf(meta).Status; return (status, ModCompatBook.ColorOf(status)); };
  ModHooks.OpenCatalog = () => Find.WindowStack.Add(new ModCatalogWindow());

  ModHooks.EditorPresent = () => CharacterEditorSupport.Present;
  ModHooks.EditorOpen = () => CharacterEditorSupport.EditorOpen;
  ModHooks.CloseEditors = CharacterEditorSupport.CloseWindows;
  ModHooks.StartingPawnsReplaced = CharacterEditorSupport.FollowPawns;
 }

 static void Register() {
  if (ModSupport.Active(AllowToolSupport.PackageId)) { AllowToolSupport.Register(); Log.Message("[RimCoop] Co-op support for Allow Tool enabled."); }
  if (ModSupport.Active(AdaptiveStorageSupport.PackageId)) { AdaptiveStorageSupport.Register(); Log.Message("[RimCoop] Co-op support for Adaptive Storage Framework enabled."); }
  GearMarkSupport.Register();
  if (ModSupport.Active(NiceInventoryTabSupport.PackageId)) NiceInventoryTabSupport.Register();
  if (ModSupport.Active(QuickUnloadSupport.PackageId) && QuickUnloadSupport.Available) { QuickUnloadSupport.Register(); Log.Message("[RimCoop] Co-op support for Inventory Management enabled."); }
 }

 static IEnumerable<KeyValuePair<string, string>> SharedSettings() {
  var values = new List<KeyValuePair<string, string>>();
  if (ModSupport.Active(AllowToolSupport.PackageId)) values.AddRange(AllowToolSupport.SharedSettings());
  values.AddRange(HugsLibSync.Collect());
  return values;
 }
}
}
