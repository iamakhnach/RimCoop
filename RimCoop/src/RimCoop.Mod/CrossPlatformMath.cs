using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimCoop.Core;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// The same numbers on Windows and on a Mac.
///
/// RimWorld 1.6 computed Mathf.Sin, Mathf.Pow and the rest in double precision; 1.7 calls the single-precision
/// functions of the operating system, whose last bit differs between systems. The double-precision ones of the
/// system differ too, only more rarely. And the engine's matrix multiplication merges a multiplication and an
/// addition where the processor can. At startup every such call in the game, in the engine and in other mods is
/// redirected: functions go to <see cref="DeterministicMath"/> (plain arithmetic, the same everywhere), matrices
/// and rotations to <see cref="SharedEngineMath"/>.
/// </summary>
internal static class CrossPlatformMath {
 static readonly Harmony harmony = new Harmony("stickeers.rimcoop.math");
 internal static int PatchedMethods, RewrittenCalls, StructReturns;
 static readonly Dictionary<MethodBase, MethodInfo?> replacements = new Dictionary<MethodBase, MethodInfo?>();

 static MethodInfo? Replacement(MethodBase called) {
  if (replacements.TryGetValue(called, out var found)) return found;
  string? type = called.DeclaringType?.FullName;
  if (called is MethodInfo method && !method.ContainsGenericParameters) {
   var parameters = method.GetParameters().Select(p => p.ParameterType).ToArray();
   if (method.IsStatic && (type == "UnityEngine.Mathf" || type == "System.MathF") && method.ReturnType == typeof(float) && parameters.All(p => p == typeof(float)))
    found = Find(typeof(SharedMath), method.Name, parameters);
   else if (method.IsStatic && type == "System.Math" && method.Name != "Sqrt" && method.ReturnType == typeof(double) && parameters.All(p => p == typeof(double)))
    found = Find(typeof(DeterministicMath), method.Name, parameters);
   else if (type == "UnityEngine.Quaternion" || type == "UnityEngine.Matrix4x4" || type == "UnityEngine.Vector4") {
    // An instance method of a struct gets the struct's address first.
    if (!method.IsStatic) parameters = new[] { method.DeclaringType!.MakeByRefType() }.Concat(parameters).ToArray();
    var shared = Find(typeof(SharedEngineMath), method.Name, parameters);
    if (shared != null && shared.ReturnType == method.ReturnType) found = shared;
   }
  }
  return replacements[called] = found;
 }

 static MethodInfo? Find(Type type, string name, Type[] parameters) => type.GetMethod(name, BindingFlags.Public | BindingFlags.Static, null, parameters, null);

 internal static void Install() {
  if (GenCommandLine.CommandLineArgPassed("rimcoopnosharedmath")) { Log.Message("[RimCoop] Shared math is off (-rimcoopnosharedmath)."); return; }
  var clock = Stopwatch.StartNew();
  string system = Functions(Mathf.Sin, Mathf.Cos, Mathf.Exp, Mathf.Log, Mathf.Pow, Mathf.Atan2);   // before the rewrite
  var assemblies = new HashSet<Assembly> { typeof(Map).Assembly, typeof(Mathf).Assembly, typeof(Vector3).Assembly, typeof(Quaternion).Assembly };
  foreach (var pack in LoadedModManager.RunningModsListForReading) {
   if (pack.IsOfficialMod || RimCoop.Core.ModListDiff.Ignored(pack.PackageIdPlayerFacing) || pack.PackageIdPlayerFacing.EqualsIgnoreCase("brrainz.harmony") || pack.PackageIdPlayerFacing.EqualsIgnoreCase("stickeers.rimcoop") || pack.PackageIdPlayerFacing.EqualsIgnoreCase(RimCoop.Core.ModListDiff.ConnectorId)) continue;
   foreach (var assembly in pack.assemblies.loadedAssemblies) if (!assembly.IsDynamic && assembly.GetName().Name != "0Harmony") assemblies.Add(assembly);
  }
  var transpiler = new HarmonyMethod(typeof(CrossPlatformMath), nameof(Transpiler)) { priority = Priority.Last };
  int failed = 0;
  foreach (var assembly in assemblies) {
   Type[] types;
   try { types = assembly.GetTypes(); } catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray()!; } catch { continue; }
   foreach (var type in types) {
    if (type.ContainsGenericParameters) continue;
    List<MethodBase> methods;
    try { methods = type.GetMethods(AccessTools.allDeclared).Cast<MethodBase>().Concat(type.GetConstructors(AccessTools.allDeclared)).ToList(); } catch { continue; }
    foreach (var method in methods) {
     if (method.IsAbstract || method.ContainsGenericParameters) continue;
     bool hit = false;
     try { foreach (var called in IlCalls.Of(method)) if (Replacement(called) != null) { hit = true; break; } } catch { }
     if (!hit) continue;
     try { harmony.Patch(method, transpiler: transpiler); PatchedMethods++; if (PatchSafety.ReturnsStruct(method)) StructReturns++; }
     catch (Exception e) { failed++; Log.Warning("[RimCoop] Could not give " + type.FullName + "." + method.Name + " the shared math: " + e.GetBaseException().Message); }
    }
   }
  }
  // Compare this line in the players' logs: only "system" may differ between computers.
  Log.Message("[RimCoop] Shared math: " + RewrittenCalls + " calls in " + PatchedMethods + " methods, " + failed + " failed (" + clock.ElapsedMilliseconds + " ms). Fingerprint: system " + system +
   ", shared " + Functions(SharedMath.Sin, SharedMath.Cos, SharedMath.Exp, SharedMath.Log, SharedMath.Pow, SharedMath.Atan2) + ", vectors " + Vectors() + ".");
 }

 static uint Mix(uint hash, float v) { unchecked { return (hash ^ (uint)BitConverter.ToInt32(BitConverter.GetBytes(v), 0)) * 16777619; } }
 static uint Mix(uint hash, Vector3 v) => Mix(Mix(Mix(hash, v.x), v.y), v.z);

 static string Functions(Func<float, float> sin, Func<float, float> cos, Func<float, float> exp, Func<float, float> log, Func<float, float, float> pow, Func<float, float, float> atan2) {
  uint hash = 2166136261;
  for (int i = 1; i <= 20000; i++) {
   float x = i * 0.0137f;
   foreach (float v in new[] { sin(x), cos(x), exp(x % 20f), log(x), pow(x, 1.37f), atan2(x, 41.5f) }) hash = Mix(hash, v);
  }
  return hash.ToString("X8");
 }

 /// <summary>The vector math as rewritten code runs it; one value per operation.</summary>
 static string Vectors() {
  var names = new[] { "euler", "turn", "normalize", "lerp", "matrix", "length", "dot", "angle" };
  var hashes = Enumerable.Repeat(2166136261u, names.Length).ToArray();
  for (int i = 1; i <= 5000; i++) {
   var a = new Vector3(i * 0.731f, i % 97 * 0.113f, -i * 0.0371f);
   var b = new Vector3(17.3f, -i * 0.219f, i % 53 * 1.07f);
   var turn = Quaternion.Euler(i * 0.37f, i * 1.13f, i * 0.071f);
   hashes[0] = Mix(Mix(Mix(Mix(hashes[0], turn.x), turn.y), turn.z), turn.w);
   hashes[1] = Mix(hashes[1], SharedEngineMath.op_Multiply(turn, a));
   hashes[2] = Mix(hashes[2], a.normalized);
   hashes[3] = Mix(hashes[3], Vector3.Lerp(a, b, i % 101 / 100f));
   var matrix = Matrix4x4.TRS(b, turn, Vector3.one);
   hashes[4] = Mix(hashes[4], SharedEngineMath.MultiplyPoint3x4(ref matrix, a));
   hashes[5] = Mix(hashes[5], a.magnitude);
   hashes[6] = Mix(hashes[6], Vector3.Dot(a, b));
   hashes[7] = Mix(hashes[7], Vector3.Angle(a, b));
  }
  return string.Join(" ", names.Select((name, i) => name + "=" + hashes[i].ToString("X8")));
 }

 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
  foreach (var i in instructions) {
   // callvirt on a static replacement is not valid; these calls are all plain calls.
   if (i.opcode == OpCodes.Call && i.operand is MethodBase called && Replacement(called) is MethodInfo shared) { i.operand = shared; RewrittenCalls++; }
   yield return i;
  }
 }
}

/// <summary>Mathf and MathF: computed in double precision and rounded, as RimWorld 1.6 did (public: rewritten code in other assemblies calls it).</summary>
public static class SharedMath {
 public static float Sin(float f) => (float)DeterministicMath.Sin(f);
 public static float Cos(float f) => (float)DeterministicMath.Cos(f);
 public static float Tan(float f) => (float)DeterministicMath.Tan(f);
 public static float Asin(float f) => (float)DeterministicMath.Asin(f);
 public static float Acos(float f) => (float)DeterministicMath.Acos(f);
 public static float Atan(float f) => (float)DeterministicMath.Atan(f);
 public static float Atan2(float y, float x) => (float)DeterministicMath.Atan2(y, x);
 public static float Pow(float f, float p) => (float)DeterministicMath.Pow(f, p);
 public static float Exp(float power) => (float)DeterministicMath.Exp(power);
 public static float Log(float f) => (float)DeterministicMath.Log(f);
 public static float Log(float f, float p) => (float)DeterministicMath.Log(f, p);
 public static float Log10(float f) => (float)DeterministicMath.Log10(f);
 public static float Log2(float f) => (float)DeterministicMath.Log2(f);
 public static float Cbrt(float f) => (float)DeterministicMath.Cbrt(f);
 public static float Sinh(float f) => (float)DeterministicMath.Sinh(f);
 public static float Cosh(float f) => (float)DeterministicMath.Cosh(f);
 public static float Tanh(float f) => (float)DeterministicMath.Tanh(f);
}

/// <summary>
/// The engine's rotations and matrices with plain float arithmetic in a fixed order. The formulas and the edge
/// cases follow RimWorld 1.7's engine. The method names are those of the calls they replace.
/// </summary>
public static class SharedEngineMath {
 static Quaternion Normalized(float x, float y, float z, float w) {
  float length = (float)Math.Sqrt(x * x + y * y + z * z + w * w);
  return length < 1e-6f ? Quaternion.identity : new Quaternion(x / length, y / length, z / length, w / length);
 }

 public static Quaternion AngleAxis(float angle, Vector3 axis) {
  float square = axis.x * axis.x + axis.y * axis.y + axis.z * axis.z;
  if (!(square > 1e-5f)) return Quaternion.identity;
  float length = (float)Math.Sqrt(square), half = angle * 0.017453292f * 0.5f;
  float s = SharedMath.Sin(half);
  return new Quaternion(axis.x / length * s, axis.y / length * s, axis.z / length * s, SharedMath.Cos(half));
 }

 public static Quaternion op_Multiply(Quaternion a, Quaternion b) => Normalized(
  a.w * b.x + a.x * b.w + a.y * b.z - a.z * b.y,
  a.w * b.y + a.y * b.w + a.z * b.x - a.x * b.z,
  a.w * b.z + a.z * b.w + a.x * b.y - a.y * b.x,
  a.w * b.w - a.x * b.x - a.y * b.y - a.z * b.z);

 public static Vector3 op_Multiply(Quaternion q, Vector3 v) {
  float x = q.x * 2f, y = q.y * 2f, z = q.z * 2f;
  float xx = q.x * x, yy = q.y * y, zz = q.z * z, xy = q.x * y, xz = q.x * z, yz = q.y * z, wx = q.w * x, wy = q.w * y, wz = q.w * z;
  return new Vector3(
   (1f - (yy + zz)) * v.x + (xy - wz) * v.y + (xz + wy) * v.z,
   (xy + wz) * v.x + (1f - (xx + zz)) * v.y + (yz - wx) * v.z,
   (xz - wy) * v.x + (yz + wx) * v.y + (1f - (xx + yy)) * v.z);
 }

 static float Clamp01(float t) => t < 0f ? 0f : t > 1f ? 1f : t;
 static float Dot(Quaternion a, Quaternion b) => a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w;

 public static Quaternion Lerp(Quaternion a, Quaternion b, float t) {
  t = Clamp01(t);
  float other = Dot(a, b) >= 0f ? t : -t, mine = 1f - t;
  return Normalized(mine * a.x + other * b.x, mine * a.y + other * b.y, mine * a.z + other * b.z, mine * a.w + other * b.w);
 }

 public static Quaternion Slerp(Quaternion a, Quaternion b, float t) => SlerpUnclamped(a, b, Clamp01(t));

 public static Quaternion SlerpUnclamped(Quaternion a, Quaternion b, float t) {
  float cos = Dot(a, b), sign = 1f;
  if (cos < 0f) { cos = -cos; sign = -1f; }
  float mine, other;
  if (cos > 0.999999f) { mine = 1f - t; other = t * sign; }
  else {
   float angle = SharedMath.Acos(cos), inverse = 1f / SharedMath.Sin(angle);
   mine = SharedMath.Sin((1f - t) * angle) * inverse;
   other = SharedMath.Sin(t * angle) * inverse * sign;
  }
  return new Quaternion(mine * a.x + other * b.x, mine * a.y + other * b.y, mine * a.z + other * b.z, mine * a.w + other * b.w);
 }

 public static Vector4 Lerp(Vector4 a, Vector4 b, float t) => LerpUnclamped(a, b, Clamp01(t));
 public static Vector4 LerpUnclamped(Vector4 a, Vector4 b, float t) => new Vector4(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t, a.w + (b.w - a.w) * t);

 public static Matrix4x4 op_Multiply(Matrix4x4 a, Matrix4x4 b) {
  var r = new Matrix4x4();
  for (int row = 0; row < 4; row++)
   for (int column = 0; column < 4; column++)
    r[row, column] = a[row, 0] * b[0, column] + a[row, 1] * b[1, column] + a[row, 2] * b[2, column] + a[row, 3] * b[3, column];
  return r;
 }

 public static Matrix4x4 Multiply(ref Matrix4x4 a, ref Matrix4x4 b) => op_Multiply(a, b);

 public static Vector4 op_Multiply(Matrix4x4 m, Vector4 v) => new Vector4(
  m.m00 * v.x + m.m01 * v.y + m.m02 * v.z + m.m03 * v.w,
  m.m10 * v.x + m.m11 * v.y + m.m12 * v.z + m.m13 * v.w,
  m.m20 * v.x + m.m21 * v.y + m.m22 * v.z + m.m23 * v.w,
  m.m30 * v.x + m.m31 * v.y + m.m32 * v.z + m.m33 * v.w);

 public static Vector3 MultiplyPoint(ref Matrix4x4 m, Vector3 p) {
  var v = op_Multiply(m, new Vector4(p.x, p.y, p.z, 1f));
  return Math.Abs(v.w) > 1e-6f ? new Vector3(v.x / v.w, v.y / v.w, v.z / v.w) : new Vector3(v.x, v.y, v.z);
 }

 public static Vector3 MultiplyPoint3x4(ref Matrix4x4 m, Vector3 p) => new Vector3(
  m.m00 * p.x + m.m01 * p.y + m.m02 * p.z + m.m03,
  m.m10 * p.x + m.m11 * p.y + m.m12 * p.z + m.m13,
  m.m20 * p.x + m.m21 * p.y + m.m22 * p.z + m.m23);

 public static Vector3 MultiplyVector(ref Matrix4x4 m, Vector3 v) => new Vector3(
  m.m00 * v.x + m.m01 * v.y + m.m02 * v.z,
  m.m10 * v.x + m.m11 * v.y + m.m12 * v.z,
  m.m20 * v.x + m.m21 * v.y + m.m22 * v.z);

 public static Matrix4x4 get_inverse(ref Matrix4x4 m) => Inverse(m);

 /// <summary>By cofactors; a matrix without an inverse gives NaN everywhere, as the engine's does.</summary>
 public static Matrix4x4 Inverse(Matrix4x4 m) {
  var cofactors = new Matrix4x4();
  for (int row = 0; row < 4; row++)
   for (int column = 0; column < 4; column++) {
    int r0 = row == 0 ? 1 : 0, r1 = row <= 1 ? 2 : 1, r2 = row <= 2 ? 3 : 2;
    int c0 = column == 0 ? 1 : 0, c1 = column <= 1 ? 2 : 1, c2 = column <= 2 ? 3 : 2;
    float minor = m[r0, c0] * (m[r1, c1] * m[r2, c2] - m[r1, c2] * m[r2, c1])
                - m[r0, c1] * (m[r1, c0] * m[r2, c2] - m[r1, c2] * m[r2, c0])
                + m[r0, c2] * (m[r1, c0] * m[r2, c1] - m[r1, c1] * m[r2, c0]);
    cofactors[row, column] = ((row + column) & 1) == 0 ? minor : -minor;
   }
  float determinant = m[0, 0] * cofactors[0, 0] + m[0, 1] * cofactors[0, 1] + m[0, 2] * cofactors[0, 2] + m[0, 3] * cofactors[0, 3];
  var inverse = new Matrix4x4();
  for (int row = 0; row < 4; row++)
   for (int column = 0; column < 4; column++) inverse[row, column] = determinant == 0f ? float.NaN : cofactors[column, row] / determinant;
  return inverse;
 }
}

/// <summary>
/// The world tile search runs in parallel and gives each found tile the next free place in the result, so the
/// order (and, at the limit, which tiles get in) depends on which thread was first. The game then picks one at
/// random, for example for a quest site. One batch makes the job go through the tiles in order on every computer.
/// </summary>
[HarmonyPatch]
static class WorldTileSearchOrderPatch {
 static IEnumerable<MethodBase> TargetMethods() => AccessTools.GetDeclaredMethods(typeof(RimWorld.Planet.FastTileFinder)).Where(m => m.Name == "Query" || m.Name == "Closest");

 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
  var batches = AccessTools.Method(typeof(UnityData), "GetIdealBatchCount");
  foreach (var i in instructions) {
   if (i.Calls(batches)) i.operand = AccessTools.Method(typeof(WorldTileSearchOrderPatch), nameof(OneBatch));
   yield return i;
  }
 }

 static int OneBatch(int length) => Math.Max(1, length);
}
}
