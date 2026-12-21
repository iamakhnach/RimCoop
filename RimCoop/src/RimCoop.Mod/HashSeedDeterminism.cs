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
   if (Fixed) { Log.Message("[RimCoop] System.HashCode seed fixed: hashes are the same for every player."); return; }
   // Mono's JIT folds an initialized static readonly field into the machine code of methods it has already
   // compiled, so HashCode.Combine<int, ...> compiled before this point keeps the old random seed even
   // though the field now holds the fixed one. Replace those instantiations themselves.
   if (PatchCombine() && SelfCheck()) {
    Fixed = true;
    Log.Message("[RimCoop] System.HashCode seed fixed by replacing HashCode.Combine for int values: hashes are the same for every player.");
   } else Log.Warning("[RimCoop] System.HashCode still uses its random seed; maps generated during a session may differ between players.");
  } catch (Exception e) {
   Log.Warning("[RimCoop] Could not fix the System.HashCode seed: " + e.Message);
  }
 }

 /// <summary>Replaces HashCode.Combine for 1 to 8 int values with the xxHash32 computed here (the fixed seed).</summary>
 static bool PatchCombine() {
  try {
   var harmony = new Harmony("stickeers.rimcoop.hashseed");
   int done = 0;
   for (int n = 1; n <= 8; n++) {
    MethodInfo? generic = null;
    foreach (var m in hashCode!.GetMethods(BindingFlags.Public | BindingFlags.Static))
     if (m.Name == "Combine" && m.GetGenericArguments().Length == n) { generic = m; break; }
    var prefix = typeof(HashSeedDeterminism).GetMethod("Combine" + n, BindingFlags.Static | BindingFlags.NonPublic);
    if (generic == null || prefix == null) continue;
    var types = new Type[n];
    for (int i = 0; i < n; i++) types[i] = typeof(int);
    harmony.Patch(generic.MakeGenericMethod(types), prefix: new HarmonyMethod(prefix));
    done++;
   }
   return done == 8;
  } catch (Exception e) {
   Log.Warning("[RimCoop] Could not replace HashCode.Combine: " + e.Message);
   return false;
  }
 }

 static bool Combine1(int __0, ref int __result) { __result = Expected(__0); return false; }
 static bool Combine2(int __0, int __1, ref int __result) { __result = Expected(__0, __1); return false; }
 static bool Combine3(int __0, int __1, int __2, ref int __result) { __result = Expected(__0, __1, __2); return false; }
 static bool Combine4(int __0, int __1, int __2, int __3, ref int __result) { __result = Expected(__0, __1, __2, __3); return false; }
 static bool Combine5(int __0, int __1, int __2, int __3, int __4, ref int __result) { __result = Expected(__0, __1, __2, __3, __4); return false; }
 static bool Combine6(int __0, int __1, int __2, int __3, int __4, int __5, ref int __result) { __result = Expected(__0, __1, __2, __3, __4, __5); return false; }
 static bool Combine7(int __0, int __1, int __2, int __3, int __4, int __5, int __6, ref int __result) { __result = Expected(__0, __1, __2, __3, __4, __5, __6); return false; }
 static bool Combine8(int __0, int __1, int __2, int __3, int __4, int __5, int __6, int __7, ref int __result) { __result = Expected(__0, __1, __2, __3, __4, __5, __6, __7); return false; }

 /// <summary>Compares HashCode.Combine with xxHash32 computed here with the fixed seed (one, two and three values).</summary>
 static bool SelfCheck() {
  var values = new[] { 17, -4, 90210, 7, 123456, -99, 31, 8 };
  for (int n = 1; n <= values.Length; n++) {
   var args = new object[n];
   var ints = new int[n];
   for (int i = 0; i < n; i++) { args[i] = values[i]; ints[i] = values[i]; }
   if (Combine(args) != Expected(ints)) return false;
  }
  return true;
 }

 static int Combine(object[] values) {
  MethodInfo? generic = null;
  foreach (var m in hashCode!.GetMethods(BindingFlags.Public | BindingFlags.Static))
   if (m.Name == "Combine" && m.GetGenericArguments().Length == values.Length) { generic = m; break; }
  var types = new Type[values.Length];
  for (int i = 0; i < types.Length; i++) types[i] = typeof(int);
  return (int)generic!.MakeGenericMethod(types).Invoke(null, values);
 }

 const uint Prime1 = 2654435761U, Prime2 = 2246822519U, Prime3 = 3266489917U, Prime4 = 668265263U, Prime5 = 374761393U;

 internal static int Expected(params int[] values) {
  unchecked {
   int n = values.Length, next = 0;
   uint hash;
   if (n >= 4) {   // 4 or more values: the xxHash32 state of four accumulators
    uint v1 = FixedSeed + Prime1 + Prime2, v2 = FixedSeed + Prime2, v3 = FixedSeed, v4 = FixedSeed - Prime1;
    v1 = Round(v1, (uint)values[0]); v2 = Round(v2, (uint)values[1]);
    v3 = Round(v3, (uint)values[2]); v4 = Round(v4, (uint)values[3]);
    next = 4;
    if (n >= 8) {   // the second block of four goes into the accumulators too
     v1 = Round(v1, (uint)values[4]); v2 = Round(v2, (uint)values[5]);
     v3 = Round(v3, (uint)values[6]); v4 = Round(v4, (uint)values[7]);
     next = 8;
    }
    hash = Rotl(v1, 1) + Rotl(v2, 7) + Rotl(v3, 12) + Rotl(v4, 18);
   } else hash = FixedSeed + Prime5;
   hash += (uint)(n * 4);
   for (; next < n; next++) hash = Rotl(hash + (uint)values[next] * Prime3, 17) * Prime4;
   hash ^= hash >> 15; hash *= Prime2;
   hash ^= hash >> 13; hash *= Prime3;
   hash ^= hash >> 16;
   return (int)hash;
  }
 }

 static uint Round(uint hash, uint input) => Rotl(hash + input * Prime2, 13) * Prime1;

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
