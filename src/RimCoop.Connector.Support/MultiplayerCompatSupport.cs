using System.Linq;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>
/// Multiplayer Compatibility on top of RimCoop's Multiplayer API (without the Multiplayer mod).
///
/// Its mod constructor loads every compatibility module, then calls MpCompatLoader.ClearCaches and only
/// after that Harmony.PatchAll. ClearCaches resets type caches of the Multiplayer mod itself
/// (Multiplayer.Client.Util.TypeCache, ApiSerialization.Init, MultiplayerData.CollectDefInfos) without
/// checking that they exist: without the Multiplayer mod it throws a NullReferenceException, the
/// constructor stops and none of its [HarmonyPatch] classes are applied. With RimCoop as the API host only
/// the game's own type cache needs clearing (for the compatibility assemblies it loads at runtime).
/// RimCoop's patches are applied in its own mod constructor, which runs first (RimCoop is higher in the list).
/// </summary>
internal static class MultiplayerCompatSupport {
 internal const string PackageId = "rwmt.MultiplayerCompatibility";
 internal static MethodBase? ClearCaches => AccessTools.Method(AccessTools.TypeByName("Multiplayer.Compat.MpCompatLoader"), "ClearCaches");
 /// <summary>The real Multiplayer mod is loaded: its caches exist, the original method is right.</summary>
 static string[]? missing;
 static readonly string[] NeedsIt = { "vanillaexpanded.", "oskarpotocki.", "smashphil.vehicleframework" };

 /// <summary>Mods with code from the Vanilla Expanded family and Vehicle Framework that Multiplayer Compatibility
 /// supports, while it is not among the running mods (most of their co-op support is in its modules).</summary>
 internal static string[] MissingFor() => missing ??= ModSupport.Active(PackageId) ? new string[0] : LoadedModManager.RunningModsListForReading
  .Where(m => !m.IsOfficialMod && m.assemblies.loadedAssemblies.Count > 0 && NeedsIt.Any(p => m.PackageIdPlayerFacing.StartsWith(p, System.StringComparison.OrdinalIgnoreCase)))
  .Select(m => m.Name).ToArray();

 internal static bool MultiplayerPresent => AccessTools.TypeByName("Multiplayer.Client.Multiplayer") != null;
}

/// <summary>
/// MpSyncWorkers.HasSyncWorker asks the Multiplayer mod's serializer (Multiplayer.Client.Multiplayer.serialization,
/// CanHandle) whether it already has a sync worker for a type; without the Multiplayer mod Harmony's
/// DeclaredField throws and the module that asked (Vanilla Events Expanded) fails to load. RimCoop answers
/// "no": the module then registers its own worker for the type, which RimCoop's API host runs.
/// </summary>
[ForMod(MultiplayerCompatSupport.PackageId)]
[PatchEarly]
[HarmonyPatch]
static class MultiplayerCompatSyncWorkerPatch {
 static MethodBase? Target => AccessTools.Method(AccessTools.TypeByName("Multiplayer.Compat.MpSyncWorkers"), "HasSyncWorker");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix(ref bool __result) {
  if (MultiplayerCompatSupport.MultiplayerPresent) return true;
  __result = false;
  return false;
 }
}

[ForMod(MultiplayerCompatSupport.PackageId)]
[PatchEarly]
[HarmonyPatch]
static class MultiplayerCompatClearCachesPatch {
 static bool Prepare() => MultiplayerCompatSupport.ClearCaches != null;
 static MethodBase TargetMethod() => MultiplayerCompatSupport.ClearCaches!;
 static bool Prefix() {
  if (MultiplayerCompatSupport.MultiplayerPresent) return true;
  GenTypes.ClearCache();
  // Every module has registered by now: the dump needs no finished game load (a big mod list may never get there).
  MpApi.MpBridge.DumpCatalog();
  return false;
 }
}
}
