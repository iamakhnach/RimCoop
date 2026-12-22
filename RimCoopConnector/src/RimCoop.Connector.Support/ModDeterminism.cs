using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Random = UnityEngine.Random;

namespace RimCoop {
/// <summary>
/// Randomness and wall-clock time in third-party mods, made deterministic inside the shared simulation.
///
/// Mods sometimes draw from UnityEngine.Random or System.Random, or read Time.time /
/// realtimeSinceStartup / DateTime.Now, in code that runs during a tick. Every computer then gets its
/// own answer and the game desynchronizes. At startup RimCoop scans the code of every active mod
/// (not the game, not the DLC, not RimCoop or Harmony) and rewrites each such call to go through
/// <see cref="DeterminismShim"/>:
/// - outside the simulation (interface, loading, other threads) the call does exactly what it did;
/// - inside the simulation, on the main thread, randomness comes from a stream of its own per call
///   site, derived from the tick and the number of draws at that site in the current batch, and the
///   clocks become the game's tick count;
/// - GenView.ShouldSpawnMotesAt (does this player see the spot?) answers "yes, if there is a map" for
///   everyone: a mod that rolls Verse.Rand after the check drew from the shared stream only on the
///   computer whose camera was on that map (Vanilla Expanded: gas vents, smoke, projectile glow).
/// Verse.Rand is never touched: a site that runs on one computer only (an effect drawn for the player
/// watching) changes nothing for the others.
/// </summary>
internal static class ModDeterminism {
 static readonly Harmony harmony = new Harmony("stickeers.rimcoop.determinism");
 internal static int PatchedMethods, RewrittenCalls;

 static readonly HashSet<string> SkipPackages = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "brrainz.harmony", "stickeers.rimcoop", RimCoop.Core.ModListDiff.ConnectorId };
 static readonly HashSet<string> SkipAssemblies = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "0Harmony", "HarmonyLib", "0MultiplayerAPI", "Multiplayer", "RimCoop", "RimCoop.Core" };

 /// <summary>The replacement for each call: original method → shim method (with an extra int site argument).</summary>
 static Dictionary<MethodBase, MethodInfo>? map;

 static Dictionary<MethodBase, MethodInfo> Map() {
  if (map != null) return map;
  map = new Dictionary<MethodBase, MethodInfo>();
  var shim = typeof(DeterminismShim);
  void Add(MethodBase? original, string name) { var s = AccessTools.Method(shim, name); if (original != null && s != null) map[original] = s; }
  Add(AccessTools.PropertyGetter(typeof(Random), nameof(Random.value)), nameof(DeterminismShim.UnityValue));
  Add(AccessTools.Method(typeof(Random), nameof(Random.Range), new[] { typeof(float), typeof(float) }), nameof(DeterminismShim.UnityRangeFloat));
  Add(AccessTools.Method(typeof(Random), nameof(Random.Range), new[] { typeof(int), typeof(int) }), nameof(DeterminismShim.UnityRangeInt));
  Add(AccessTools.PropertyGetter(typeof(Random), nameof(Random.insideUnitCircle)), nameof(DeterminismShim.UnityInsideUnitCircle));
  Add(AccessTools.PropertyGetter(typeof(Random), nameof(Random.insideUnitSphere)), nameof(DeterminismShim.UnityInsideUnitSphere));
  Add(AccessTools.PropertyGetter(typeof(Random), nameof(Random.onUnitSphere)), nameof(DeterminismShim.UnityOnUnitSphere));
  Add(AccessTools.Method(typeof(System.Random), nameof(System.Random.Next), Type.EmptyTypes), nameof(DeterminismShim.SystemNext));
  Add(AccessTools.Method(typeof(System.Random), nameof(System.Random.Next), new[] { typeof(int) }), nameof(DeterminismShim.SystemNextMax));
  Add(AccessTools.Method(typeof(System.Random), nameof(System.Random.Next), new[] { typeof(int), typeof(int) }), nameof(DeterminismShim.SystemNextRange));
  Add(AccessTools.Method(typeof(System.Random), nameof(System.Random.NextDouble)), nameof(DeterminismShim.SystemNextDouble));
  Add(AccessTools.Method(typeof(System.Random), nameof(System.Random.NextSingle)), nameof(DeterminismShim.SystemNextSingle));
  Add(AccessTools.Method(typeof(System.Random), nameof(System.Random.NextBytes), new[] { typeof(byte[]) }), nameof(DeterminismShim.SystemNextBytes));
  Add(AccessTools.PropertyGetter(typeof(Time), nameof(Time.time)), nameof(DeterminismShim.TimeTime));
  Add(AccessTools.PropertyGetter(typeof(Time), nameof(Time.unscaledTime)), nameof(DeterminismShim.TimeUnscaled));
  Add(AccessTools.PropertyGetter(typeof(Time), nameof(Time.realtimeSinceStartup)), nameof(DeterminismShim.TimeRealtime));
  Add(AccessTools.PropertyGetter(typeof(Time), nameof(Time.deltaTime)), nameof(DeterminismShim.TimeDelta));
  Add(AccessTools.PropertyGetter(typeof(Time), nameof(Time.unscaledDeltaTime)), nameof(DeterminismShim.TimeUnscaledDelta));
  Add(AccessTools.PropertyGetter(typeof(Time), nameof(Time.frameCount)), nameof(DeterminismShim.TimeFrameCount));
  Add(AccessTools.PropertyGetter(typeof(DateTime), nameof(DateTime.Now)), nameof(DeterminismShim.DateNow));
  Add(AccessTools.PropertyGetter(typeof(DateTime), nameof(DateTime.UtcNow)), nameof(DeterminismShim.DateUtcNow));
  Add(AccessTools.PropertyGetter(typeof(Environment), nameof(Environment.TickCount)), nameof(DeterminismShim.TickCount));
  // "Is this player looking here?" gates effects that draw from Verse.Rand in the mods' own code (gas vents, smoke, sparks).
  Add(AccessTools.PropertyGetter(typeof(WindowStack), nameof(WindowStack.AnyWindowAbsorbingAllInput)), nameof(DeterminismShim.AnyWindowAbsorbingAllInput));
  // Where this player's camera is: another place on every computer (Alpha Memes picks where a prefab lands by it).
  Add(AccessTools.PropertyGetter(typeof(CameraDriver), nameof(CameraDriver.MapPosition)), nameof(DeterminismShim.CameraMapPosition));
  Add(AccessTools.Method(typeof(GenView), nameof(GenView.ShouldSpawnMotesAt), new[] { typeof(Vector3), typeof(Map), typeof(bool) }), nameof(DeterminismShim.ShouldSpawnMotesAtPos));
  Add(AccessTools.Method(typeof(GenView), nameof(GenView.ShouldSpawnMotesAt), new[] { typeof(IntVec3), typeof(Map), typeof(bool) }), nameof(DeterminismShim.ShouldSpawnMotesAtCell));
  return map;
 }

 internal static void Install() {
  if (GenCommandLine.CommandLineArgPassed("rimcoopnodeterminism")) { Log.Message("[RimCoop] Mod determinism is off (-rimcoopnodeterminism)."); return; }
  var clock = Stopwatch.StartNew();
  var replacements = Map();
  var targets = new List<MethodBase>();
  foreach (var pack in LoadedModManager.RunningModsListForReading) {
   if (pack.IsOfficialMod || SkipPackages.Contains(pack.PackageIdPlayerFacing)) continue;
   foreach (var assembly in pack.assemblies.loadedAssemblies) {
    if (assembly.IsDynamic || SkipAssemblies.Contains(assembly.GetName().Name)) continue;
    Type[] types;
    try { types = assembly.GetTypes(); } catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray()!; } catch { continue; }
    foreach (var type in types) {
     if (type.ContainsGenericParameters) continue;
     IEnumerable<MethodBase> methods;
     try { methods = type.GetMethods(AccessTools.allDeclared).Cast<MethodBase>().Concat(type.GetConstructors(AccessTools.allDeclared)).ToList(); } catch { continue; }
     foreach (var method in methods) {
      if (method.IsAbstract || method.ContainsGenericParameters) continue;
      bool hit = false;
      try { foreach (var called in IlCalls.Of(method)) if (replacements.ContainsKey(called)) { hit = true; break; } } catch { }
      if (hit) targets.Add(method);
     }
    }
   }
  }
  var transpiler = new HarmonyMethod(typeof(ModDeterminism), nameof(Transpiler));
  foreach (var method in targets) {
   try { harmony.Patch(method, transpiler: transpiler); PatchedMethods++; }
   catch (Exception e) { Log.Warning("[RimCoop] Could not make " + method.DeclaringType?.FullName + "." + method.Name + " deterministic: " + e.GetBaseException().Message); }
  }
  Log.Message("[RimCoop] Mod determinism: " + RewrittenCalls + " calls in " + PatchedMethods + " methods of other mods now use the shared clock inside the simulation (" + clock.ElapsedMilliseconds + " ms).");
 }

 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod) {
  var replacements = Map();
  int baseSite = DeterminismShim.StableHash((__originalMethod.DeclaringType?.FullName ?? "") + "::" + __originalMethod.Name + "(" + string.Join(",", __originalMethod.GetParameters().Select(p => p.ParameterType.FullName)) + ")");
  int occurrence = 0;
  foreach (var i in instructions) {
   if ((i.opcode == OpCodes.Call || i.opcode == OpCodes.Callvirt) && i.operand is MethodBase called && replacements.TryGetValue(called, out var shim)) {
    // The site number goes last: push it, then call the shim (static) in place of the original.
    var site = new CodeInstruction(OpCodes.Ldc_I4, baseSite ^ (occurrence++ * 0x01000193));
    site.labels.AddRange(i.labels); site.blocks.AddRange(i.blocks);
    yield return site;
    RewrittenCalls++;
    yield return new CodeInstruction(OpCodes.Call, shim);
    continue;
   }
   yield return i;
  }
 }

 /// <summary>At the start of every batch of the shared simulation (same point on every peer): the per-site counters start over.</summary>
 internal static void BeginBatch() => DeterminismShim.Reset();
}

/// <summary>
/// What a rewritten call in another mod's code calls (public: other assemblies call it). Each method
/// takes the original arguments plus a call-site number.
/// </summary>
public static class DeterminismShim {
 static readonly Dictionary<int, int> draws = new Dictionary<int, int>();

 static bool Shared => Session.InSimulation && UnityData.IsInMainThread && Current.Game != null && Session.LockstepControllingClock;

 internal static void Reset() => draws.Clear();

 /// <summary>The camera's cell for the player watching; inside the simulation, the middle of the current map for everyone.</summary>
 public static IntVec3 CameraMapPosition(CameraDriver camera, int site) => Shared && Find.CurrentMap != null ? Find.CurrentMap.Center : camera.MapPosition;

 internal static int StableHash(string s) { unchecked { uint h = 2166136261; foreach (char c in s) { h ^= c; h *= 16777619; } return (int)h; } }

 /// <summary>A 64-bit value from (tick, site, draw number): the same on every peer.</summary>
 static ulong Next(int site) {
  draws.TryGetValue(site, out int n);
  draws[site] = n + 1;
  unchecked {
   ulong z = (ulong)(uint)Find.TickManager.TicksGame * 0x9E3779B97F4A7C15UL ^ (ulong)(uint)site << 21 ^ (ulong)(uint)n * 0xBF58476D1CE4E5B9UL;
   z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
   z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
   return z ^ (z >> 31);
  }
 }
 static double Unit(int site) => (Next(site) >> 11) * (1.0 / (1UL << 53));   // [0, 1)

 // ---- UnityEngine.Random ----
 public static float UnityValue(int site) => Shared ? (float)Unit(site) : Random.value;
 public static float UnityRangeFloat(float min, float max, int site) => Shared ? min + (float)Unit(site) * (max - min) : Random.Range(min, max);
 public static int UnityRangeInt(int min, int max, int site) => Shared ? (max <= min ? min : min + (int)(Unit(site) * (max - min))) : Random.Range(min, max);
 public static Vector2 UnityInsideUnitCircle(int site) {
  if (!Shared) return Random.insideUnitCircle;
  double a = Unit(site) * Math.PI * 2, r = Math.Sqrt(Unit(site));
  return new Vector2((float)(Math.Cos(a) * r), (float)(Math.Sin(a) * r));
 }
 public static Vector3 UnityOnUnitSphere(int site) {
  if (!Shared) return Random.onUnitSphere;
  double z = Unit(site) * 2 - 1, a = Unit(site) * Math.PI * 2, r = Math.Sqrt(1 - z * z);
  return new Vector3((float)(Math.Cos(a) * r), (float)(Math.Sin(a) * r), (float)z);
 }
 public static Vector3 UnityInsideUnitSphere(int site) => Shared ? UnityOnUnitSphere(site) * (float)Math.Pow(Unit(site), 1.0 / 3.0) : Random.insideUnitSphere;

 // ---- System.Random (instance calls: the instance comes first) ----
 public static int SystemNext(System.Random r, int site) => Shared ? (int)(Unit(site) * int.MaxValue) : r.Next();
 public static int SystemNextMax(System.Random r, int max, int site) => Shared ? (max <= 0 ? 0 : (int)(Unit(site) * max)) : r.Next(max);
 public static int SystemNextRange(System.Random r, int min, int max, int site) => Shared ? (max <= min ? min : min + (int)(Unit(site) * ((long)max - min))) : r.Next(min, max);
 public static double SystemNextDouble(System.Random r, int site) => Shared ? Unit(site) : r.NextDouble();
 // The top 24 bits: rounding Unit() to float could give 1.
 public static float SystemNextSingle(System.Random r, int site) => Shared ? (Next(site) >> 40) * (1f / (1 << 24)) : r.NextSingle();
 public static void SystemNextBytes(System.Random r, byte[] buffer, int site) {
  if (!Shared) { r.NextBytes(buffer); return; }
  for (int i = 0; i < buffer.Length; i++) buffer[i] = (byte)(Next(site) & 0xFF);
 }

 // ---- who is looking: nobody is asked inside the simulation, everyone is treated as watching ----
 /// <summary>Whether a window is open is this player's own screen (Vanilla Storytellers Expanded - Winston Waves held its waves back while one was): in the shared game nobody's windows count.</summary>
 public static bool AnyWindowAbsorbingAllInput(WindowStack stack, int site) => !Shared && stack.AnyWindowAbsorbingAllInput;
 // The game's check also refuses cells outside the map: a mod that spawns a mote itself after it relies on that.
 public static bool ShouldSpawnMotesAtPos(Vector3 loc, Map map, bool drawOffscreen, int site) => Shared ? map != null && loc.ToIntVec3().InBounds(map) : loc.ShouldSpawnMotesAt(map, drawOffscreen);
 public static bool ShouldSpawnMotesAtCell(IntVec3 loc, Map map, bool drawOffscreen, int site) => Shared ? map != null && loc.InBounds(map) : loc.ShouldSpawnMotesAt(map, drawOffscreen);

 // ---- clocks: the game's ticks inside the simulation ----
 static float TickSeconds => Find.TickManager.TicksGame / 60f;
 public static float TimeTime(int site) => Shared ? TickSeconds : Time.time;
 public static float TimeUnscaled(int site) => Shared ? TickSeconds : Time.unscaledTime;
 public static float TimeRealtime(int site) => Shared ? TickSeconds : Time.realtimeSinceStartup;
 public static float TimeDelta(int site) => Shared ? 1f / 60f : Time.deltaTime;
 public static float TimeUnscaledDelta(int site) => Shared ? 1f / 60f : Time.unscaledDeltaTime;
 public static int TimeFrameCount(int site) => Shared ? Find.TickManager.TicksGame : Time.frameCount;
 static readonly DateTime Epoch = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
 public static DateTime DateNow(int site) => Shared ? new DateTime(Epoch.AddSeconds(TickSeconds).Ticks, DateTimeKind.Local) : DateTime.Now;   // no time zone: it differs between computers
 public static DateTime DateUtcNow(int site) => Shared ? Epoch.AddSeconds(TickSeconds) : DateTime.UtcNow;
 public static int TickCount(int site) => Shared ? (int)(Find.TickManager.TicksGame * 1000L / 60) : Environment.TickCount;
}
}
