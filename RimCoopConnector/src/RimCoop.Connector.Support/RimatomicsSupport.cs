using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld.Planet;
using Verse;

namespace RimCoop {
/// <summary>
/// Dubs Rimatomics synchronizes its own buttons through the Multiplayer API. Two things stay: the two power limit
/// buttons of a transformer read Shift of the player who presses them, so the press stays on that computer (the limit
/// itself is sent by the mod), and the check for finished research steps counts frames.
/// </summary>
internal static class RimatomicsSupport {
 internal const string PackageId = "Dubwise.Rimatomics";

 internal static readonly Type? Research = AccessTools.TypeByName("Rimatomics.GameComp_RimatomicsResearch");

 internal static void Register() {
  var transformer = AccessTools.TypeByName("Rimatomics.Transformer");
  var buttons = transformer == null ? null : AccessTools.GetDeclaredMethods(transformer).Where(m => m.Name.StartsWith("<GetGizmos>b__", StringComparison.Ordinal)).ToList();
  if (buttons == null || buttons.Count == 0) Log.Warning("[RimCoop] Rimatomics has changed: the transformer power limit buttons are not synchronized.");
  else foreach (var button in buttons) GizmoInput.LocalActions.Add(button);
 }
}

/// <summary>Finished steps are looked for once in 2000 frames, so each computer finished them at its own moment: ticks in co-op.</summary>
[ForMod(RimatomicsSupport.PackageId)]
[HarmonyPatch]
static class RimatomicsResearchFramePatch {
 static MethodBase? Target => RimatomicsSupport.Research is { } t ? AccessTools.DeclaredMethod(t, "WorldComponentUpdate") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix() => !Session.LockstepControllingClock;
}

[ForMod(RimatomicsSupport.PackageId)]
[HarmonyPatch(typeof(World), nameof(World.WorldTick))]
static class RimatomicsResearchTickPatch {
 static readonly FieldInfo? Notify = RimatomicsSupport.Research == null ? null : AccessTools.Field(RimatomicsSupport.Research, "notify");
 static readonly MethodInfo? Check = RimatomicsSupport.Research == null ? null : AccessTools.Method(RimatomicsSupport.Research, "CheckAllStepsAllBenches");
 static bool Prepare() => Notify != null && Check != null;
 static void Postfix(World __instance) {
  if (!Session.LockstepControllingClock || __instance.GetComponent(RimatomicsSupport.Research!) is not { } research) return;
  if (!(bool)Notify!.GetValue(research) && Find.TickManager.TicksGame % 2000 != 0) return;
  Notify.SetValue(research, false);
  Check!.Invoke(research, null);
 }
}

/// <summary>A large nuclear blast is queued by the mod as long events: they ran on a later frame, outside the shared
/// tick and its random numbers, after a different number of ticks on every computer. In co-op they run at once.</summary>
[ForMod(RimatomicsSupport.PackageId)]
[HarmonyPatch(typeof(LongEventHandler), nameof(LongEventHandler.QueueLongEvent), new[] { typeof(Action), typeof(string), typeof(bool), typeof(Action<Exception>), typeof(bool), typeof(bool), typeof(Action) })]
static class RimatomicsBlastPatch {
 static bool Prefix(Action action, Action<Exception> exceptionHandler) {
  if (!Session.InSimulation || action?.Target?.GetType().Name != "NuclearStrike") return true;
  try { action(); }
  catch (Exception e) { if (exceptionHandler != null) exceptionHandler(e); else Log.Error("[RimCoop] Rimatomics blast failed: " + e); }
  return false;
 }
}
}
