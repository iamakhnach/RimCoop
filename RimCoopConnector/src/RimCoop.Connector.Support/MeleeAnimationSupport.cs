using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>
/// Melee Animation moves its animations while they are drawn: by the length of each frame, on the map this player looks
/// at. An animation's events (damage, the kill) and its end (pawns put on their final cells, the next animation of a duel)
/// therefore came on a different tick on every computer. It also looks for new attacks on several threads at once, which
/// draw from the shared random stream in an order of their own.
///
/// In co-op the animations of every map advance by 1/60 of a second on each tick of the simulation, finished ones are
/// removed there, and drawing only shows the current moment. Attacks are looked for on one thread. In single player the
/// mod works as before.
/// </summary>
internal static class MeleeAnimationSupport {
 internal const string PackageId = "co.uk.epicguru.meleeanimation";

 static Type? T(string name) => AccessTools.TypeByName("AM." + name);
 internal static readonly Type? Renderer = T("AnimRenderer"), Manager = T("AnimationManager"), Processor = T("Processing.MapPawnProcessor");

 internal static MethodInfo? Seek => Renderer == null ? null : AccessTools.DeclaredMethod(Renderer, "Seek");
 internal static MethodInfo? RemoveDestroyed => Renderer == null ? null : AccessTools.DeclaredMethod(Renderer, "RemoveDestroyed");
 internal static MethodInfo? Draw => Manager == null ? null : AccessTools.DeclaredMethod(Manager, "Draw", new[] { typeof(float) });

 static readonly PropertyInfo? activeRenderers = Renderer == null ? null : AccessTools.Property(Renderer, "ActiveRenderers");
 static readonly PropertyInfo? destroyed = Renderer == null ? null : AccessTools.Property(Renderer, "IsDestroyed");
 static readonly MethodInfo? doEvent = Manager == null ? null : AccessTools.DeclaredMethod(Manager, "DoEvent");

 static MemberInfo? mapOfRenderer;
 static Map? MapOf(object renderer) {
  mapOfRenderer ??= (MemberInfo?)AccessTools.Property(Renderer, "Map") ?? AccessTools.Field(Renderer, "Map");
  return mapOfRenderer is PropertyInfo p ? p.GetValue(renderer) as Map : (mapOfRenderer as FieldInfo)?.GetValue(renderer) as Map;
 }

 static Action<TEvent> Handler<TEvent>(object renderer) => e => doEvent!.Invoke(null, new object?[] { renderer, e });

 /// <summary>One tick of one map's animations.</summary>
 internal static void Step(MapComponent manager) {
  if (!(activeRenderers?.GetValue(null) is IList list) || destroyed == null || doEvent == null) return;
  var handler = AccessTools.Method(typeof(MeleeAnimationSupport), nameof(Handler)).MakeGenericMethod(doEvent.GetParameters()[1].ParameterType);
  // By index: an event may start another animation.
  for (int i = 0; i < list.Count; i++) {
   var renderer = list[i];
   if (renderer == null || (bool)destroyed.GetValue(renderer)! || MapOf(renderer) != manager.map) continue;
   try { Seek!.Invoke(renderer, new object?[] { null, 1f / 60f, handler.Invoke(null, new[] { renderer }), false }); }
   catch (Exception e) { Log.ErrorOnce("[RimCoop] Melee Animation: an animation failed: " + e, 0x52434D61); }
  }
  RemoveDestroyed!.Invoke(null, null);
 }
}

/// <summary>Drawing shows the animation where the simulation left it.</summary>
[ForMod(MeleeAnimationSupport.PackageId)]
[HarmonyPatch]
static class MeleeAnimationFrameTime {
 static bool Prepare() => MeleeAnimationSupport.Draw != null;
 static MethodBase TargetMethod() => MeleeAnimationSupport.Draw!;
 static void Prefix(ref float __0) { if (Session.LockstepControllingClock) __0 = 0f; }
}

/// <summary>A frame's own seek (a mirrored animation is recomputed even with no time passed) raises no events.</summary>
[ForMod(MeleeAnimationSupport.PackageId)]
[HarmonyPatch]
static class MeleeAnimationFrameEvents {
 static bool Prepare() => MeleeAnimationSupport.Seek != null;
 static MethodBase TargetMethod() => MeleeAnimationSupport.Seek!;
 static void Prefix(object?[] __args) {
  // __args[0] is the time asked for: the mod's own tools seek to a time of their choice and are left alone.
  if (!Session.LockstepControllingClock || Session.InSimulation || __args[0] != null) return;
  __args[1] = 0f;
  __args[2] = null;
 }
}

/// <summary>A finished animation is removed (and its ending runs) on a tick, never while a frame is drawn.</summary>
[ForMod(MeleeAnimationSupport.PackageId)]
[HarmonyPatch]
static class MeleeAnimationRemoval {
 static bool Prepare() => MeleeAnimationSupport.RemoveDestroyed != null;
 static MethodBase TargetMethod() => MeleeAnimationSupport.RemoveDestroyed!;
 static bool Prefix() => !Session.LockstepControllingClock || Session.InSimulation;
}

[ForMod(MeleeAnimationSupport.PackageId)]
[HarmonyPatch]
static class MeleeAnimationTick {
 static MethodBase? Target => MeleeAnimationSupport.Manager == null ? null : AccessTools.DeclaredMethod(MeleeAnimationSupport.Manager, "MapComponentTick");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static void Postfix(MapComponent __instance) {
  if (Session.LockstepControllingClock && Session.InSimulation) MeleeAnimationSupport.Step(__instance);
 }
}

[ForMod(MeleeAnimationSupport.PackageId)]
[HarmonyPatch]
static class MeleeAnimationOneThread {
 static MethodBase? Target => MeleeAnimationSupport.Processor == null ? null : AccessTools.DeclaredMethod(MeleeAnimationSupport.Processor, "Tick");
 static readonly FieldInfo? settings = AccessTools.Field("AM.Core:Settings");
 static readonly FieldInfo? threads = settings == null ? null : AccessTools.Field(settings.FieldType, "MaxProcessingThreads");
 static bool Prepare() => Target != null && threads != null;
 static MethodBase TargetMethod() => Target!;
 static void Prefix(out int? __state) {
  __state = null;
  if (!Session.LockstepControllingClock) return;
  var s = settings!.GetValue(null);
  __state = (int)threads!.GetValue(s)!;
  threads.SetValue(s, 1);
 }
 static void Finalizer(int? __state) {
  if (__state is int before) threads!.SetValue(settings!.GetValue(null), before);
 }
}

/// <summary>The auto-execute and auto-lasso columns of the pawn tables write the pawn's data while they draw.</summary>
internal static class MeleeAnimationOptions {
 internal static MethodInfo? Cell => AccessTools.TypeByName("AM.ColumnWorkers.PawnColumnWorker_Base") is Type t ? AccessTools.DeclaredMethod(t, "DoCell") : null;

 internal static void Register() {
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(MeleeAnimationOptions), nameof(Send)));
  if (Cell == null) Log.Warning("[RimCoop] Melee Animation has changed: its columns are not synchronized.");
 }

 internal static object? Data(Pawn pawn) {
  var type = AccessTools.TypeByName("AM.PawnData.GameComp") ?? AccessTools.TypeByName("AM.GameComp");
  var component = type == null ? null : Current.Game.components.FirstOrDefault(c => c.GetType() == type);
  return component == null ? null : AccessTools.Method(type, "GetOrCreateData", new[] { typeof(Pawn) })?.Invoke(component, new object[] { pawn });
 }

 internal static (int execute, int grapple) Read(object data) =>
  ((int)AccessTools.Field(data.GetType(), "AutoExecute").GetValue(data)!, (int)AccessTools.Field(data.GetType(), "AutoGrapple").GetValue(data)!);

 internal static void Write(object data, int execute, int grapple) {
  foreach (var (name, value) in new[] { ("AutoExecute", execute), ("AutoGrapple", grapple) }) {
   var field = AccessTools.Field(data.GetType(), name);
   field.SetValue(data, Enum.ToObject(field.FieldType, value));
  }
 }

 internal static void Send(Pawn pawn, int execute, int grapple) {
  if (pawn != null && Data(pawn) is object data) Write(data, execute, grapple);
 }
}

[ForMod(MeleeAnimationSupport.PackageId)]
[HarmonyPatch]
static class MeleeAnimationColumnPatch {
 static bool Prepare() => MeleeAnimationOptions.Cell != null;
 static MethodBase TargetMethod() => MeleeAnimationOptions.Cell!;
 static void Prefix(Pawn __1, out (object data, (int, int) values)? __state) =>
  __state = MpApi.MpBridge.Capturing && __1.RaceProps.Humanlike && MeleeAnimationOptions.Data(__1) is object data ? (data, MeleeAnimationOptions.Read(data)) : null;
 static void Postfix(Pawn __1, (object data, (int, int) values)? __state) {
  if (!(__state is var (data, before))) return;
  var now = MeleeAnimationOptions.Read(data);
  if (now == before) return;
  MeleeAnimationOptions.Write(data, before.Item1, before.Item2);
  MeleeAnimationOptions.Send(__1, now.execute, now.grapple);
 }
}
}
