#if RIMCOOP_QA
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>QA builds: who moves a setup page on (DoNext / DoBack), with the call stack, to find pages that move by themselves.</summary>
[HarmonyPatch]
static class QaPageTrace {
 static IEnumerable<MethodBase> TargetMethods() {
  foreach (var t in new[] { typeof(Page) }.Concat(GenTypes.AllSubclasses(typeof(Page))))
   foreach (var name in new[] { "DoNext", "DoBack" }) {
    var m = AccessTools.DeclaredMethod(t, name);
    if (m != null && !m.IsAbstract && m.GetMethodBody() != null) yield return m;
   }
 }
 static void Prefix(Page __instance, MethodBase __originalMethod) =>
  Log.Message("[RimCoop QA PAGE] " + __instance.GetType().Name + "." + __originalMethod.Name + " at " + UnityEngine.Time.realtimeSinceStartup.ToString("F1") + " event=" + UnityEngine.Event.current?.type + " state=" + Current.ProgramState + "\n" + System.Environment.StackTrace);
}
}
#endif
