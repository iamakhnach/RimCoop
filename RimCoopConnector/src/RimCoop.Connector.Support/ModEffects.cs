using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>
/// Sub-effecters declared by other mods draw from Verse.Rand like the game's own (EffectRandIsolation covers only
/// the classes of the game). An effecter exists only where a player's camera shows its map, and its
/// sub-effecters tick only there, so the draws of a mod's sub-effecter (for example VEF's
/// SubEffecter_SlideTowardsTarget) shifted the shared random stream on one computer only. Every method a mod
/// declares in a SubEffecter subclass now runs on a random state of its own, as the game's do.
/// </summary>
[HarmonyPatch]
static class ModSubEffecterIsolation {
 static int salt;

 // No mod declares a sub-effecter: nothing to patch (Harmony reports an undefined target otherwise).
 static bool Prepare() => TargetMethods().Any();

 static IEnumerable<MethodBase> TargetMethods() {
  var done = new HashSet<MethodBase>();
  foreach (var pack in LoadedModManager.RunningModsListForReading) {
   if (pack.IsOfficialMod || pack.PackageIdPlayerFacing.Equals("brrainz.harmony", StringComparison.OrdinalIgnoreCase)) continue;
   foreach (var assembly in pack.assemblies.loadedAssemblies) {
    if (assembly.IsDynamic || assembly.GetName().Name.StartsWith("RimCoop", StringComparison.Ordinal)) continue;
    Type[] types;
    try { types = assembly.GetTypes(); } catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray()!; } catch { continue; }
    foreach (var type in types) {
     if (type.ContainsGenericParameters || !typeof(SubEffecter).IsAssignableFrom(type)) continue;
     IEnumerable<MethodBase> methods;
     try { methods = type.GetMethods(AccessTools.allDeclared).Cast<MethodBase>().Concat(type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)).ToList(); } catch { continue; }
     foreach (var m in methods) {
      if (m.IsAbstract || m.ContainsGenericParameters || m.GetMethodBody() == null || m is MethodInfo mi && PatchSafety.ReturnsStruct(mi)) continue;
      if (m.Name.StartsWith("get_", StringComparison.Ordinal) || m.Name.StartsWith("set_", StringComparison.Ordinal) || m.Name.Contains("<")) continue;
      if (done.Add(m)) yield return m;
     }
    }
   }
  }
 }

 static void Prefix(out bool __state) {
  __state = Session.LockstepControllingClock;
  if (__state) Rand.PushState(unchecked(++salt * 486187739 + UnityEngine.Time.frameCount));
 }

 static Exception? Finalizer(bool __state, Exception? __exception, MethodBase __originalMethod) {
  if (__state) Rand.PopState();
  if (__exception != null) PatchSafety.Report(__exception, __originalMethod);
  return __exception;
 }
}
}
