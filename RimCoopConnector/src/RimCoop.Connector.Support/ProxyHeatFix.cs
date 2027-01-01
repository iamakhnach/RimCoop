using System;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>
/// Proxy Heat (bundled with Vanilla Temperature Expanded): reading the temperature of an indoor cell asks for the
/// sources there to be recalculated on the next tick. The mouse-over temperature and inspect panes read it too, so
/// only the player who looked recalculated, and the two games could keep different warmed cells.
/// </summary>
[HarmonyPatch]
static class ProxyHeatReadPatch {
 static readonly Type? Manager = AccessTools.TypeByName("ProxyHeat.ProxyHeatManager");
 static readonly MethodInfo? Read = Manager == null ? null : AccessTools.DeclaredMethod(Manager, "GetTemperatureOutcomeFor");
 static readonly MethodInfo? Dirty = Manager == null ? null : AccessTools.DeclaredMethod(Manager, "MarkDirty");

 static bool Prepare() => Read != null && Dirty != null;
 static MethodBase TargetMethod() => Read!;

 static void Prefix(out bool __state) {
  __state = ProxyHeatMarkPatch.InterfaceRead;
  ProxyHeatMarkPatch.InterfaceRead = Session.LockstepControllingClock && !Session.InSimulation;
 }

 static void Finalizer(bool __state) => ProxyHeatMarkPatch.InterfaceRead = __state;
}

[HarmonyPatch]
static class ProxyHeatMarkPatch {
 internal static bool InterfaceRead;
 static readonly Type? Manager = AccessTools.TypeByName("ProxyHeat.ProxyHeatManager");
 static readonly MethodInfo? Dirty = Manager == null ? null : AccessTools.DeclaredMethod(Manager, "MarkDirty");

 static bool Prepare() => Dirty != null;
 static MethodBase TargetMethod() => Dirty!;
 static bool Prefix() => !InterfaceRead;
}
}
