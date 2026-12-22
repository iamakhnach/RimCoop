using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>
/// Performance Optimizer's caches and slowed-down updates ("cache with refresh rate" and "throttle") keep game values
/// for some ticks and refresh them from whoever asks first, the interface included, so two players get different values
/// on the same tick. In a co-op game those are taken off (the mod's own way: its patches are removed), the rest stays
/// on; the player's settings are not changed and everything comes back when the co-op game ends.
/// </summary>
internal static class PerformanceOptimizerSupport {
 internal const string PackageId = "Taranchuk.PerformanceOptimizer";

 static readonly Type? optimization = AccessTools.TypeByName("PerformanceOptimizer.Optimization");
 static readonly FieldInfo? all = AccessTools.TypeByName("PerformanceOptimizer.PerformanceOptimizerSettings") is { } settings ? AccessTools.Field(settings, "optimizations") : null;
 static readonly PropertyInfo? kind = optimization == null ? null : AccessTools.Property(optimization, "OptimizationType");
 static readonly FieldInfo? enabled = optimization == null ? null : AccessTools.Field(optimization, "enabled");
 static readonly FieldInfo? patched = optimization == null ? null : AccessTools.Field(optimization, "patchedMethods");
 static readonly MethodInfo? apply = optimization == null ? null : AccessTools.Method(optimization, "Apply");

 internal static bool Available => all != null && kind != null && enabled != null && patched != null && apply != null;

 static readonly List<object> removed = new List<object>();

 /// <summary>Every frame and before every batch of ticks; cheap when there is nothing to do.</summary>
 internal static void Sync() {
  if (!Session.LockstepControllingClock) {
   if (removed.Count == 0) return;
   foreach (var o in removed) apply!.Invoke(o, null);
   removed.Clear();
   return;
  }
  if (all!.GetValue(null) is not IList list) return;
  foreach (var o in list) {
   // Patched again by the mod's settings window: taken off again.
   if (o == null || patched!.GetValue(o) is not ICollection methods || methods.Count == 0) continue;
   var type = kind!.GetValue(o)?.ToString();
   if (type != "CacheWithRefreshRate" && type != "Throttle") continue;
   var own = enabled!.GetValue(o);
   enabled.SetValue(o, false);
   try { apply!.Invoke(o, null); }
   finally { enabled.SetValue(o, own); }
   if (!removed.Contains(o)) removed.Add(o);
  }
 }
}
}
