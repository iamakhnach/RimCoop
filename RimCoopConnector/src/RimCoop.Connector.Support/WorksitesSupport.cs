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
/// </summary>
internal static class WorksitesSupport {
 internal const string PackageId = "godsfathermixtape.worksitesexpanded";
 const string BuildKind = "we.build";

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
}
