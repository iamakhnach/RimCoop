using System;
using System.Linq;
using System.Reflection;
using Verse;

namespace RimCoop.Connector;

/// <summary>
/// RimCoop Connector: co-op support of third-party mods (the code is in RimCoop.Connector.Support).
/// It works only with RimCoop of exactly its own version, standing right before it in the mod list: other mods
/// look for the Multiplayer API in their constructors, which run in that order. This file uses the game only,
/// so it loads and can say what is wrong whatever RimCoop is installed.
/// </summary>
public class ConnectorMod : Mod {
 const string RimCoopId = "stickeers.rimcoop";

 public ConnectorMod(ModContentPack content) : base(content) {
  var mods = LoadedModManager.RunningModsListForReading;
  int self = mods.IndexOf(content), core = mods.FindIndex(m => string.Equals(m.PackageId, RimCoopId, StringComparison.OrdinalIgnoreCase));
  string own = content.ModMetaData?.ModVersion ?? "", other = core < 0 ? "" : mods[core].ModMetaData?.ModVersion ?? "";
  if (core < 0) Complain("RimCoop.Connector.NoRimCoop");
  else if (own != other) Complain("RimCoop.Connector.Version", own, other);
  else if (self < core) Complain("RimCoop.Connector.Order");
  else if (Start(content)) {
   Log.Message("[RimCoop Connector] " + own + " is ready.");
   if (self != core + 1) Complain("RimCoop.Connector.Order");
  }
 }

 static bool Start(ModContentPack content) {
  try {
   var module = content.assemblies.loadedAssemblies.Select(a => a.GetType("RimCoop.ConnectorModule")).FirstOrDefault(t => t != null);
   if (module == null) throw new InvalidOperationException("RimCoop.Connector.Support.dll is not loaded");
   module.GetMethod("Start", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null);
   return true;
  } catch (Exception e) {
   Log.Error("[RimCoop Connector] Could not start: " + e);
   Complain("RimCoop.Connector.Broken");
   return false;
  }
 }

 // Translations and windows are ready only after loading.
 static void Complain(string key, params NamedArgument[] args) => LongEventHandler.ExecuteWhenFinished(() => {
  string text = key.Translate(args);
  Log.Warning("[RimCoop Connector] " + text);
  Find.WindowStack.Add(new Dialog_MessageBox(text));
 });
}
