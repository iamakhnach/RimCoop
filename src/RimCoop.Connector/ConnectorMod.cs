using System;
using System.Linq;
using Verse;

namespace RimCoop.Connector;

/// <summary>
/// RimCoop Connector: co-op support of third-party mods, moving here from RimCoop (docs/CONNECTOR-PLAN.md).
/// It works only with RimCoop of exactly its own version, standing right before it in the mod list: other mods
/// look for the Multiplayer API in their constructors, which run in that order. This file uses the game only,
/// so it loads and can say what is wrong whatever RimCoop is installed.
/// </summary>
public class ConnectorMod : Mod {
 const string RimCoopId = "stickeers.rimcoop";

 /// <summary>False: RimCoop is missing or has another version, and nothing may be connected.</summary>
 public static bool Ready { get; private set; }

 public ConnectorMod(ModContentPack content) : base(content) {
  var mods = LoadedModManager.RunningModsListForReading;
  int self = mods.IndexOf(content), core = mods.FindIndex(m => string.Equals(m.PackageId, RimCoopId, StringComparison.OrdinalIgnoreCase));
  string own = content.ModMetaData?.ModVersion ?? "", other = core < 0 ? "" : mods[core].ModMetaData?.ModVersion ?? "";
  if (core < 0) Complain("RimCoop.Connector.NoRimCoop");
  else if (own != other) Complain("RimCoop.Connector.Version", own, other);
  else {
   Ready = true;
   Log.Message("[RimCoop Connector] " + own + " is ready.");
   if (self != core + 1) Complain("RimCoop.Connector.Order");
  }
 }

 // Translations and windows are ready only after loading.
 static void Complain(string key, params NamedArgument[] args) => LongEventHandler.ExecuteWhenFinished(() => {
  string text = key.Translate(args);
  Log.Warning("[RimCoop Connector] " + text);
  Find.WindowStack.Add(new Dialog_MessageBox(text));
 });
}
