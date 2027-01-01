using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>Rules for RimCoop's broad patches (every method of a type).</summary>
internal static class PatchSafety {
 /// <summary>A method returning a struct (FleckMaker.GetDataStatic returns FleckCreationData). On Linux
 /// (x64 System V calling convention) a patched copy of such a method can hand its caller a broken value:
 /// on Steam Deck every steam geyser puff and drop pod landing then failed with a NullReferenceException in
 /// FleckMaker. Broad patches leave these methods alone; their callers are patched anyway.</summary>
 internal static bool ReturnsStruct(MethodBase m) => m is MethodInfo mi && mi.ReturnType != typeof(void) && mi.ReturnType.IsValueType && !mi.ReturnType.IsPrimitive && !mi.ReturnType.IsEnum;

 static readonly HashSet<string> reported = new HashSet<string>();
 /// <summary>A finalizer that hands an exception on loses its stack trace: log it once, whole, first.</summary>
 internal static void Report(Exception e, MethodBase original) {
  string key = original?.DeclaringType?.FullName + "." + original?.Name + ":" + e.GetType().Name;
  lock (reported) if (!reported.Add(key)) return;
  Log.Warning("[RimCoop] Exception in " + original?.DeclaringType?.FullName + "." + original?.Name + " (patched by RimCoop): " + e);
 }
}

/// <summary>Harmony 3 can enumerate a method without an associated patch record during startup.</summary>
[PatchEarly]
[HarmonyPatch(typeof(Harmony), nameof(Harmony.HasAnyPatches))]
static class HarmonyPatchOwnerLookup {
 static bool Prepare() => typeof(Harmony).Assembly.GetName().Version?.Major == 3;

 static bool Prefix(string harmonyID, ref bool __result) {
  __result = false;
  foreach (var method in Harmony.GetAllPatchedMethods()) {
   var info = Harmony.GetPatchInfo(method);
   if (info == null || !info.Owners.Contains(harmonyID)) continue;
   __result = true;
   break;
  }
  return false;
 }
}
}
