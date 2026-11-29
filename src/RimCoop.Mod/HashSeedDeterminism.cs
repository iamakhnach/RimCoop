using System;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>
/// System.HashCode (used by RimWorld since 1.6) mixes every hash with a seed made of random bytes when the
/// game process starts. Where the game turns such a hash into a Rand seed, each player's game drew different
/// numbers from the same shared state:
///  - Map.NextGenSeed seeds map generation steps that scatter groups (ancient mech remains, junk clusters,
///    structures): the same new map got different chunks and filth for the host and the guest, so every map
///    made during a session (a caravan arriving or camping, a shuttle landing, a quest site) went apart;
///  - LayoutWorker.FillAllRooms (rooms of ancient complexes and Odyssey structures);
///  - Toils_Ingest.CarryIngestibleToChewSpot (where a pawn sits down to eat) and Building_Trap.KnowsOfTrap
///    (whether a pawn walks around a trap): pawns took different jobs and paths;
///  - Gravship.ConstantRandSeed.
/// The seed is replaced by one fixed value as soon as RimCoop loads, the same in every game process, so
/// hashes (and everything seeded from them) are the same for every player. Single player only loses the
/// per-process randomization, which RimWorld does not rely on.
/// </summary>
internal static class HashSeedDeterminism {
 const uint FixedSeed = 0x52696D43; // "RimC"
 static readonly Type? hashCode = Type.GetType("System.HashCode");

 /// <summary>True once System.HashCode gives the same results as with the fixed seed.</summary>
 internal static bool Fixed { get; private set; }

 internal static void Apply() {
  if (hashCode == null) { Fixed = true; return; }   // a runtime without System.HashCode has nothing to fix
  try {
   var seed = AccessTools.Field(hashCode, "s_seed");
   if (seed == null) { Log.Warning("[RimCoop] System.HashCode has no seed field; hashes may differ between players."); return; }
   seed.SetValue(null, FixedSeed);
   Fixed = SelfCheck();
   if (Fixed) Log.Message("[RimCoop] System.HashCode seed fixed: hashes are the same for every player.");
   else Log.Warning("[RimCoop] System.HashCode still uses its random seed; maps generated during a session may differ between players.");
  } catch (Exception e) {
   Log.Warning("[RimCoop] Could not fix the System.HashCode seed: " + e.Message);
  }
 }

 /// <summary>Compares HashCode.Combine with xxHash32 computed here with the fixed seed (one, two and three values).</summary>
 static bool SelfCheck() {
  return Combine(new object[] { 17 }) == Expected(17) &&
         Combine(new object[] { 17, -4 }) == Expected(17, -4) &&
         Combine(new object[] { 17, -4, 90210 }) == Expected(17, -4, 90210);
 }

 static int Combine(object[] values) {
  MethodInfo? generic = null;
  foreach (var m in hashCode!.GetMethods(BindingFlags.Public | BindingFlags.Static))
   if (m.Name == "Combine" && m.GetGenericArguments().Length == values.Length) { generic = m; break; }
  var types = new Type[values.Length];
  for (int i = 0; i < types.Length; i++) types[i] = typeof(int);
  return (int)generic!.MakeGenericMethod(types).Invoke(null, values);
 }

 const uint Prime2 = 2246822519U, Prime3 = 3266489917U, Prime4 = 668265263U, Prime5 = 374761393U;

 internal static int Expected(params int[] values) {
  unchecked {
   uint hash = FixedSeed + Prime5 + (uint)(values.Length * 4);
   foreach (int v in values) hash = Rotl(hash + (uint)v * Prime3, 17) * Prime4;
   hash ^= hash >> 15; hash *= Prime2;
   hash ^= hash >> 13; hash *= Prime3;
   hash ^= hash >> 16;
   return (int)hash;
  }
 }

 static uint Rotl(uint value, int offset) => (value << offset) | (value >> (32 - offset));
}

/// <summary>
/// Map.NextGenSeed without System.HashCode, in case its seed could not be fixed: the same inputs (tile or map
/// ID, generation counter, world seed), combined with RimWorld's own deterministic hash.
/// </summary>
[HarmonyPatch(typeof(Map), nameof(Map.NextGenSeed), MethodType.Getter)]
static class MapGenSeedPatch {
 static readonly AccessTools.FieldRef<Map, int> generatedId = AccessTools.FieldRefAccess<Map, int>("generatedId");

 static bool Prefix(Map __instance, ref int __result) {
  if (HashSeedDeterminism.Fixed) return true;
  var tile = __instance.TileInfo?.tile ?? RimWorld.Planet.PlanetTile.Invalid;
  int place = tile.Valid ? tile.GetHashCode() : __instance.uniqueID;
  int id = generatedId(__instance)++;
  __result = Gen.HashCombineInt(Gen.HashCombineInt(place, id), Find.World.info.Seed);
  return false;
 }
}
}
