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
 internal static bool MultiplayerPresent => AccessTools.TypeByName("Multiplayer.Client.Multiplayer") != null;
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
  return false;
 }
}
}
