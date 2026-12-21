#if RIMCOOP_QA
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// -rimcoopuiwrites: finds every place where something outside the shared simulation (player UI,
/// alerts, tooltips, per-frame updates, the mod itself) runs game code that changes saved game state.
/// Such code is the whole class of desyncs D-18, D-19 and D-21: it runs on one peer only, at a moment
/// that differs between peers.
///
/// The candidate list (qa/UiWriteTargets.cs) is generated from the game's IL: every RimWorld/Verse
/// method outside UI classes that writes a field of a type with ExposeData or mutates a collection held
/// there (about 8 500 methods). Each one gets a prefix that, while lockstep owns the clock and no tick is
/// running, counts the call; the first call of each logs who made it:
/// "[RimCoop QA UIWRITE HOST|CLIENT] first Type.Method tick=… via Caller&lt;-Caller…".
/// Every 10 s "[RimCoop QA UIWRITES …] Type.Method=count …" lists the totals. Patching takes a while at
/// startup; the probe is meant for dedicated runs (QA_UIWRITES=1 qa/run.sh).
/// </summary>
[StaticConstructorOnStartup]
static class UiWriteProbe {
 static readonly bool on = GenCommandLine.CommandLineArgPassed("rimcoopuiwrites");
 static readonly Dictionary<MethodBase, int> counts = new Dictionary<MethodBase, int>();
 static float nextReport;
 static bool inside;

 static UiWriteProbe() {
  if (!on) return;
  var clock = Stopwatch.StartNew();
  var harmony = new Harmony("local.rimcoop.qa.uiwrites");
  var prefix = new HarmonyMethod(AccessTools.Method(typeof(UiWriteProbe), nameof(Prefix)));
  int patched = 0, missing = 0, failed = 0;
  var done = new HashSet<MethodBase>();
  foreach (var line in UiWriteTargets.List.Split('\n')) {
   var parts = line.Split('|');
   if (parts.Length != 3) continue;
   var type = AccessTools.TypeByName(parts[0]);
   if (type == null) { missing++; continue; }
   int count = int.Parse(parts[2]);
   bool any = false;
   foreach (var m in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)) {
    if (m.Name != parts[1] || m.GetParameters().Length != count) continue;
    any = true;
    if (m.IsAbstract || m.ContainsGenericParameters || m.GetMethodBody() == null || !done.Add(m)) continue;
    try { harmony.Patch(m, prefix: prefix); patched++; } catch { failed++; }
   }
   if (!any) missing++;
  }
  Log.Message("[RimCoop QA UIWRITE] probe patched " + patched + " methods (" + missing + " not found, " + failed + " failed) in " + clock.ElapsedMilliseconds + " ms");
 }

 static void Prefix(MethodBase __originalMethod) {
  if (inside || !Session.LockstepControllingClock || Session.InSimulation) return;
  if (!UnityData.IsInMainThread || Current.ProgramState != ProgramState.Playing) return;
  if (LongEventHandler.AnyEventNowOrWaiting || Scribe.mode != LoadSaveMode.Inactive) return;
  inside = true;
  try {
   counts.TryGetValue(__originalMethod, out int n);
   counts[__originalMethod] = n + 1;
   if (n == 0) Log.Message("[RimCoop QA UIWRITE " + Role + "] first " + Name(__originalMethod) + " tick=" + Find.TickManager.TicksGame + " via " + Callers());
  } finally { inside = false; }
 }

 static string Role => Session.Hosting ? "HOST" : "CLIENT";
 static string Name(MethodBase m) => (m.DeclaringType?.FullName ?? "?").Replace('+', '/') + "." + m.Name;

 static string Callers() {
  var trace = new StackTrace(false);
  var names = new List<string>();
  for (int i = 0; i < trace.FrameCount && names.Count < 7; i++) {
   var m = trace.GetFrame(i)?.GetMethod();
   var type = m?.DeclaringType;
   if (m == null || type == null || type == typeof(UiWriteProbe)) continue;
   string full = type.FullName ?? type.Name;
   if (type.Name == "DynamicMethodDefinition" || m.Name.Contains("_Patch") || full.StartsWith("HarmonyLib", StringComparison.Ordinal) || full.StartsWith("System.", StringComparison.Ordinal)) continue;
   names.Add(type.Name + "." + m.Name);
  }
  return names.Count > 0 ? string.Join("<-", names) : "?";
 }

 internal static void Report() {
  if (!on || counts.Count == 0 || Current.Game == null) return;
  float now = Time.realtimeSinceStartup;
  if (now < nextReport) return;
  nextReport = now + 10f;
  Log.Message("[RimCoop QA UIWRITES " + Role + "] tick=" + Find.TickManager.TicksGame + " "
   + string.Join(" ", counts.OrderByDescending(e => e.Value).Select(e => Name(e.Key) + "=" + e.Value)));
 }
}
}
#endif
