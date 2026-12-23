using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RimCoop {
/// <summary>
/// Worksites Expanded (MiningOutpost).
///  - Parley, orbital services and the gunfight open from a caravan's arrival on every computer, and every click in
///    them rolls dice and changes the game: they are the host's alone (HostOnlyWindows.AddSolo).
///  - Trade with an outpost: the trader is made on every computer when the caravan arrives and is no object of the
///    game, so the accepted deal could not name it. It is remembered by the outpost's site ("mod:we.outpost:…").
///  - "Build defenses" at a friendly worksite places blueprints with its own tool, a subclass of the build tool that
///    RimCoop's building command does not reach (and would replay as the colony's own blueprint): each cell is sent
///    as we.build and placed by the mod's tool on every computer.
///  - Relaunching transport pods from orbit: the destination is picked on the world map after the host's window has
///    closed, so the launch itself is sent as we.pods and made on every computer.
/// </summary>
internal static class WorksitesSupport {
 internal const string PackageId = "godsfathermixtape.worksitesexpanded";
 const string BuildKind = "we.build", PodsKind = "we.pods";

 static readonly Type? tool = AccessTools.TypeByName("MiningOutpost.Defense.Designator_BuildWorksiteDefense");
 static readonly Type? option = AccessTools.TypeByName("MiningOutpost.Defense.DefenseBuildOption");
 static readonly Type? optionKind = AccessTools.TypeByName("MiningOutpost.Defense.DefenseBuildKind");
 static readonly FieldInfo? toolOption = tool == null ? null : AccessTools.Field(tool, "option");
 static readonly FieldInfo? toolFaction = tool == null ? null : AccessTools.Field(tool, "worksiteFaction");
 static readonly FieldInfo? rotation = AccessTools.Field(typeof(Designator_Place), "placingRot");

 internal static bool Available => toolOption != null && toolFaction != null && rotation != null && option != null && optionKind != null && Place != null;
 internal static MethodInfo? Place => tool == null ? null : AccessTools.DeclaredMethod(tool, "DesignateSingleCell", new[] { typeof(IntVec3) });

 static readonly Type? outpostTrader = AccessTools.TypeByName("MiningOutpost.Parley.OutpostVirtualTrader");
 static readonly FieldInfo? traderSite = outpostTrader == null ? null : AccessTools.Field(outpostTrader, "site");
 const string TraderPrefix = "mod:we.outpost:";
 static readonly Dictionary<int, ITrader> traders = new Dictionary<int, ITrader>();
 static Game? tradersGame;
 internal static ConstructorInfo? TraderConstructor => traderSite == null ? null : outpostTrader!.GetConstructors().FirstOrDefault();

 static int SiteOf(ITrader trader) => trader.GetType() == outpostTrader && traderSite!.GetValue(trader) is WorldObject site ? site.ID : -1;

 internal static void Remember(object trader) {
  if (trader is not ITrader made || SiteOf(made) < 0) return;
  if (!ReferenceEquals(tradersGame, Current.Game)) { traders.Clear(); tradersGame = Current.Game; }
  traders[SiteOf(made)] = made;
 }

 static string? Address(ITrader trader) => SiteOf(trader) is var id && id >= 0 ? TraderPrefix + id.ToString(CultureInfo.InvariantCulture) : null;

 static ITrader? Resolve(string address) => ReferenceEquals(tradersGame, Current.Game) && address.StartsWith(TraderPrefix, StringComparison.Ordinal)
  && int.TryParse(address.Substring(TraderPrefix.Length), out var id) && traders.TryGetValue(id, out var trader) ? trader : null;

 internal static void Register() {
  if (traderSite != null) { ModHooks.TraderAddress = Address; ModHooks.ResolveTrader = Resolve; }
  else Log.Warning("[RimCoop] Worksites Expanded has changed: the outpost trader is not there.");
  foreach (var window in new[] { "MiningOutpost.Parley.Dialog_Parley", "MiningOutpost.Orbital.Dialog_OrbitalServices", "MiningOutpost.Orbital.Services.Dialog_Firefight" })
   if (AccessTools.TypeByName(window) != null) HostOnlyWindows.AddSolo(window);
   else Log.Warning("[RimCoop] Worksites Expanded has changed: " + window + " is not there.");
  if (Available) ModSupport.Register(BuildKind, ApplyBuild);
  if (PodsAvailable) ModSupport.Register(PodsKind, ApplyPods);
  else Log.Warning("[RimCoop] Worksites Expanded has changed: relaunching pods from orbit is not synchronized.");
 }

 // ---- pod relaunch ----

 static readonly Type? descent = AccessTools.TypeByName("MiningOutpost.Orbital.Services.PodDescent") ?? AccessTools.TypeByName("MiningOutpost.Orbital.PodDescent");
 static readonly Type? siteTracker = AccessTools.TypeByName("MiningOutpost.Orbital.OrbitalSiteTracker");
 static readonly MethodInfo? quoteFor = descent == null ? null : AccessTools.DeclaredMethod(descent, "QuoteFor", new[] { typeof(Caravan), typeof(PlanetTile), typeof(int) });
 internal static readonly MethodInfo? LaunchTo = descent == null ? null : AccessTools.DeclaredMethod(descent, "LaunchPodsTo");
 internal static readonly MethodInfo? LaunchToCell = descent == null ? null : AccessTools.DeclaredMethod(descent, "LaunchPodsToCell");
 internal static bool PodsAvailable => quoteFor != null && LaunchTo != null && LaunchToCell != null;

 /// <summary>The picked destination: sent instead of launched. True lets the mod's own method run, which is also
 /// how a refusal (no route, not enough silver) reaches the player: it changes nothing then.</summary>
 internal static bool SendPods(Caravan? caravan, PlanetTile dest, Map? map, IntVec3 cell, int crew) {
  if (!MpApi.MpBridge.Capturing || caravan == null) return true;
  var quote = quoteFor!.Invoke(null, new object[] { caravan, dest, crew });
  if (AccessTools.Field(quote.GetType(), "valid")?.GetValue(quote) is not true || AccessTools.Field(quote.GetType(), "affordable")?.GetValue(quote) is not true) return true;
  ModSupport.Submit(PodsKind, map, string.Join(",", new[] { caravan.ID, dest.tileId, dest.Layer.LayerID, map == null ? -1 : cell.x, map == null ? -1 : cell.z, crew }
   .Select(v => v.ToString(CultureInfo.InvariantCulture))));
  return false;
 }

 static string? ApplyPods(Intent c) {
  var p = c.Option.Split(',');
  var n = new int[6];
  if (p.Length != 6) return "Invalid command";
  for (int i = 0; i < 6; i++) if (!int.TryParse(p[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out n[i])) return "Invalid command";
  var caravan = Find.WorldObjects.Caravans.FirstOrDefault(x => x.ID == n[0]);
  if (caravan == null || !Find.WorldGrid.PlanetLayers.ContainsKey(n[2])) return "That caravan is no longer there";
  var map = n[3] < 0 ? null : Find.Maps.FirstOrDefault(m => m.uniqueID.ToString() == c.Map);
  if (n[3] >= 0 && map == null) return "That caravan is no longer there";
  // The launch destroys the caravan: the site it stands at is looked up first.
  var data = SiteData(caravan.Tile);
  var args = map == null ? new object?[] { caravan, new PlanetTile(n[1], n[2]), n[5], null } : new object?[] { caravan, map, new IntVec3(n[3], 0, n[4]), n[5], null };
  try {
   if ((map == null ? LaunchTo! : LaunchToCell!).Invoke(null, args) is not true) return "The pods could not be launched";
  } catch (TargetInvocationException e) { return "The pod launch failed: " + (e.InnerException?.Message ?? e.Message); }
  if (data != null) AccessTools.Field(data.GetType(), "podArrivalPawnCount")?.SetValue(data, 0);
  return null;
 }

 static object? SiteData(PlanetTile tile) {
  var tracker = siteTracker == null ? null : Current.Game.components.FirstOrDefault(c => c.GetType() == siteTracker);
  if (tracker == null || AccessTools.Field(siteTracker, "siteDataList")?.GetValue(tracker) is not System.Collections.IEnumerable list) return null;
  foreach (var data in list)
   if (data != null && AccessTools.Field(data.GetType(), "worldTile")?.GetValue(data) is int world && world == tile.tileId) return data;
  return null;
 }

 static object? Get(object source, string field) => AccessTools.Field(option!, field)?.GetValue(source);

 /// <summary>The player's click with the defense tool: sent instead of run.</summary>
 internal static bool Send(Designator_Place designator, IntVec3 cell) {
  if (!MpApi.MpBridge.Capturing) return true;
  var chosen = toolOption!.GetValue(designator);
  var faction = toolFaction!.GetValue(designator) as Faction;
  var map = designator.Map;
  if (chosen == null || faction == null || map == null) return true;
  var text = string.Join(",", new[] {
   Get(chosen, "defName") as string ?? "", Convert.ToInt32(Get(chosen, "kind")).ToString(CultureInfo.InvariantCulture), Get(chosen, "stuffDefName") as string ?? "",
   Get(chosen, "mannable") is true ? "1" : "0", Convert.ToInt32(Get(chosen, "tier")).ToString(CultureInfo.InvariantCulture),
   faction.loadID.ToString(CultureInfo.InvariantCulture), cell.x.ToString(CultureInfo.InvariantCulture), cell.z.ToString(CultureInfo.InvariantCulture),
   ((Rot4)rotation!.GetValue(designator)).AsInt.ToString(CultureInfo.InvariantCulture) });
  ModSupport.Submit(BuildKind, map, text);
  return false;
 }

 static string? ApplyBuild(Intent c) {
  var p = c.Option.Split(',');
  if (p.Length != 9) return "Invalid command";
  var n = new int[9];
  foreach (int i in new[] { 1, 4, 5, 6, 7, 8 }) if (!int.TryParse(p[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out n[i])) return "Invalid command";
  var map = Find.Maps.FirstOrDefault(m => m.uniqueID.ToString() == c.Map);
  var faction = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => f.loadID == n[5]);
  var cell = new IntVec3(n[6], 0, n[7]);
  if (map == null || faction == null || !cell.InBounds(map) || DefDatabase<ThingDef>.GetNamedSilentFail(p[0]) == null) return "The worksite is no longer there";
  try {
   var chosen = Activator.CreateInstance(option!, p[0], Enum.ToObject(optionKind!, n[1]), p[2].Length == 0 ? null : p[2], p[3] == "1", n[4]);
   return MapContext.Run<string?>(map, () => {
    var designator = (Designator_Place)Activator.CreateInstance(tool!, chosen, faction);
    rotation!.SetValue(designator, new Rot4(n[8]));
    // Out of materials the mod's tool also drops the selected tool, which would take it from every player.
    var afford = AccessTools.Method(AccessTools.TypeByName("MiningOutpost.Defense.WorksiteDefenseMaterials"), "CanAfford");
    if (afford != null && !(bool)afford.Invoke(null, new object[] { map, faction, chosen })) return "Not enough materials at the worksite";
    Place!.Invoke(designator, new object[] { cell });
    return null;
   });
  } catch (TargetInvocationException e) { return "Building failed: " + (e.InnerException?.Message ?? e.Message); }
 }
}

[ForMod(WorksitesSupport.PackageId)]
[HarmonyPatch]
static class WorksiteDefenseToolPatch {
 static bool Prepare() => WorksitesSupport.Available;
 static MethodBase TargetMethod() => WorksitesSupport.Place!;
 static bool Prefix(Designator_Place __instance, IntVec3 __0) => WorksitesSupport.Send(__instance, __0);
}

[ForMod(WorksitesSupport.PackageId)]
[HarmonyPatch]
static class WorksiteOutpostTraderPatch {
 static bool Prepare() => WorksitesSupport.TraderConstructor != null;
 static MethodBase TargetMethod() => WorksitesSupport.TraderConstructor!;
 static void Postfix(object __instance) => WorksitesSupport.Remember(__instance);
}

[ForMod(WorksitesSupport.PackageId)]
[HarmonyPatch]
static class WorksitePodLaunchPatch {
 static bool Prepare() => WorksitesSupport.PodsAvailable;
 static MethodBase TargetMethod() => WorksitesSupport.LaunchTo!;
 static bool Prefix(Caravan __0, PlanetTile __1, int __2, ref string? __3, ref bool __result) {
  if (WorksitesSupport.SendPods(__0, __1, null, IntVec3.Invalid, __2)) return true;
  __3 = null;
  __result = true;
  return false;
 }
}

[ForMod(WorksitesSupport.PackageId)]
[HarmonyPatch]
static class WorksitePodCellLaunchPatch {
 static bool Prepare() => WorksitesSupport.PodsAvailable;
 static MethodBase TargetMethod() => WorksitesSupport.LaunchToCell!;
 static bool Prefix(Caravan __0, Map __1, IntVec3 __2, int __3, ref string? __4, ref bool __result) {
  if (__1 == null || WorksitesSupport.SendPods(__0, __1.Tile, __1, __2, __3)) return true;
  __4 = null;
  __result = true;
  return false;
 }
}

/// <summary>The caravan's buttons register an outpost's record the first time they are drawn, on one computer only.
/// In co-op the simulation registers it (arrival, or the button replayed on every computer).</summary>
[ForMod(WorksitesSupport.PackageId)]
[HarmonyPatch]
static class WorksiteRecordPatch {
 static MethodInfo? Target => AccessTools.TypeByName("MiningOutpost.Parley.OutpostSiteTracker") is { } type ? AccessTools.DeclaredMethod(type, "RegisterSite") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix() => !MpApi.MpBridge.Capturing;
}

/// <summary>The "impress now" button asks whom a mercenary escorts, and that question also drops an escort whose
/// target is gone: from the interface it only looks.</summary>
[ForMod(WorksitesSupport.PackageId)]
[HarmonyPatch]
static class WorksiteEscortPeekPatch {
 static readonly Type? tracker = AccessTools.TypeByName("MiningOutpost.WorksiteEscortTracker");
 static readonly MethodInfo? peek = tracker == null ? null : AccessTools.DeclaredMethod(tracker, "PeekEscortTarget");
 static MethodInfo? Target => tracker == null ? null : AccessTools.DeclaredMethod(tracker, "GetEscortTarget");
 static bool Prepare() => Target != null && peek != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix(Pawn __0, ref Pawn? __result) {
  if (!MpApi.MpBridge.Capturing) return true;
  __result = (Pawn?)peek!.Invoke(null, new object[] { __0 });
  return false;
 }
}
}
