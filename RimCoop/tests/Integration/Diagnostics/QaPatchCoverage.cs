#if RIMCOOP_QA
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// Patch coverage: every method RimCoop patches gets a counting prefix once the game is playing. Every 60 s and
/// whenever a run ends the log gets "[RimCoop QA PATCHCOV] hit N of M" and the list of patched methods that no
/// test has made the game call yet ("never hit"). A patch that nothing exercises is code no test has run.
/// Always on in QA builds; qa/run.sh --coverage prints the union over host and guest.
/// </summary>
static class QaPatchCoverage {
 static readonly Dictionary<MethodBase, int> hits = new Dictionary<MethodBase, int>();
 static bool installed;
 static float next, nextGui;
 static int repaints, events;

 /// <summary>Real time of the last repaint; a window that macOS hides (covered, minimized, another Space) stops repainting.</summary>
 internal static float LastRepaint = -1f;
 internal static bool WindowRendering => LastRepaint >= 0f && UnityEngine.Time.realtimeSinceStartup - LastRepaint < 3f;
 static void GuiSeen() { events++; if (Event.current != null && Event.current.type == EventType.Repaint) { repaints++; LastRepaint = UnityEngine.Time.realtimeSinceStartup; } }

 static void Hit(MethodBase __originalMethod) {
  hits.TryGetValue(__originalMethod, out int n);
  hits[__originalMethod] = n + 1;
 }

 internal static void Update() {
  if (Current.ProgramState != ProgramState.Playing) return;
  float now = Time.realtimeSinceStartup;
  if (!installed) {
   installed = true;
   var h = new Harmony("stickeers.rimcoop.qa.coverage");
   var prefix = new HarmonyMethod(typeof(QaPatchCoverage), nameof(Hit)) { priority = Priority.First };
   foreach (var m in Harmony.GetAllPatchedMethods().ToList()) {
    try {
     var info = Harmony.GetPatchInfo(m);
     if (info == null) continue;
     bool ours = info.Prefixes.Concat(info.Postfixes).Concat(info.Transpilers).Concat(info.Finalizers).Any(p => p.owner == "stickeers.rimcoop");
     if (!ours || m.IsAbstract || m.ContainsGenericParameters) continue;
     hits[m] = 0;
     h.Patch(m, prefix: prefix);
    } catch (Exception e) { Log.Warning("[RimCoop QA PATCHCOV] cannot watch " + m.DeclaringType?.Name + "." + m.Name + ": " + e.Message); }
   }
   try { var ui = AccessTools.Method(typeof(UIRoot), "UIRootOnGUI"); if (ui != null) h.Patch(ui, postfix: new HarmonyMethod(typeof(QaPatchCoverage), nameof(GuiSeen))); } catch (Exception e) { Log.Warning("[RimCoop QA ONGUI] cannot watch OnGUI: " + e.Message); }
   Log.Message("[RimCoop QA PATCHCOV] watching " + hits.Count + " patched methods");
   next = now + 60f;
   return;
  }
  if (now >= nextGui) { nextGui = now + 10f; Log.Message("[RimCoop QA ONGUI " + (Session.Hosting ? "HOST" : "CLIENT") + "] last 10 s: ui events=" + events + " repaints=" + repaints); events = 0; repaints = 0; }
  if (now < next) return;
  next = now + 60f;
  Report();
 }

 internal static void Report() {
  if (hits.Count == 0) return;
  var never = hits.Where(e => e.Value == 0).Select(e => e.Key.DeclaringType?.FullName + "." + e.Key.Name).OrderBy(s => s).ToList();
  Log.Message("[RimCoop QA PATCHCOV " + (Session.Hosting ? "HOST" : "CLIENT") + "] hit " + (hits.Count - never.Count) + " of " + hits.Count + "; never hit: " + string.Join(" ", never));
 }
}
}
#endif
