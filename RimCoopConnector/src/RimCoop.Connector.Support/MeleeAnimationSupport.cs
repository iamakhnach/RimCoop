using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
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

/// <summary>
/// Ordering an execution or a skill on a friendly asks for a held Shift, and reads the keyboard where the order runs:
/// in co-op, on every computer. The key is asked of the player who clicks, and not again while the order replays.
/// </summary>
[ForMod(MeleeAnimationSupport.PackageId)]
[HarmonyPatch(typeof(FloatMenuOption), nameof(FloatMenuOption.Chosen))]
static class MeleeAnimationFriendlyOrders {
 static readonly FieldInfo? settings = AccessTools.Field("AM.Core:Settings");
 static readonly FieldInfo? warn = settings == null ? null : AccessTools.Field(settings.FieldType, "WarnOfFriendlyExecution");
 static bool Prepare() => warn != null;

 // The mod's options that read the key; its lasso order does not.
 static bool Asks(Delegate? action) =>
  action?.Method is MethodInfo m && m.DeclaringType?.Assembly == MeleeAnimationSupport.Renderer?.Assembly
  && (m.Name.Contains("<GetEnabledExecuteOption>") || m.Name.Contains("<GenAllOptions>") || m.Name.Contains("<GenerateSkillOptions>"));

 [HarmonyPriority(Priority.First)]
 static bool Prefix(FloatMenuOption __instance, out bool __state) {
  __state = false;
  if (!Session.LockstepControllingClock || !Asks(__instance.action)) return true;
  var options = settings!.GetValue(null);
  if (!(bool)warn!.GetValue(options)!) return true;
  if (Session.InSimulation) {
   warn.SetValue(options, false);
   __state = true;
   return true;
  }
  if (__instance.revalidateClickTarget is Pawn target && !target.HostileTo(Faction.OfPlayer) && !target.RaceProps.Animal
      && !UnityEngine.Input.GetKey(UnityEngine.KeyCode.LeftShift)) {
   // Run here, the mod only says to hold the key.
   __instance.action();
   return false;
  }
  return true;
 }

 static void Finalizer(bool __state) { if (__state) warn!.SetValue(settings!.GetValue(null), true); }
}

/// <summary>
/// Drawing may restart the idle animation of a pawn on screen. It must not roll the next flourish there (only the
/// drawing computer would have it, and the next tick would draw a different amount of random numbers) or count a step.
/// </summary>
[ForMod(MeleeAnimationSupport.PackageId)]
[HarmonyPatch]
static class MeleeAnimationFlourishOnTicks {
 static MethodBase? Target => AccessTools.TypeByName("AM.Idle.IdleControllerComp") is Type t ? AccessTools.DeclaredMethod(t, "HandleStartingFlavourAnim") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix() => !Session.LockstepControllingClock || Session.InSimulation;
}

[ForMod(MeleeAnimationSupport.PackageId)]
[HarmonyPatch]
static class MeleeAnimationStepsOnTicks {
 static readonly Type? comp = AccessTools.TypeByName("AM.Idle.IdleControllerComp");
 static readonly FieldInfo? moving = comp == null ? null : AccessTools.Field(comp, "ticksMoving");
 static MethodBase? Target => comp == null ? null : AccessTools.DeclaredMethod(comp, "TickActive");
 static bool Prepare() => Target != null && moving != null;
 static MethodBase TargetMethod() => Target!;
 static void Prefix(object __instance, out object? __state) =>
  __state = Session.LockstepControllingClock && !Session.InSimulation ? moving!.GetValue(__instance) : null;
 static void Finalizer(object __instance, object? __state) { if (__state != null) moving!.SetValue(__instance, __state); }
}

/// <summary>
/// Animations of a loaded game are registered by the first frame drawn. A tick that ran before that frame found no
/// animation and ended the job of every pawn in one, so they are registered before either, whichever comes first.
/// </summary>
internal static class MeleeAnimationLoaded {
 static readonly FieldInfo? pending = MeleeAnimationSupport.Renderer == null ? null : AccessTools.Field(MeleeAnimationSupport.Renderer, "PostLoadPendingAnimators");
 internal static readonly MethodInfo? Add = MeleeAnimationSupport.Renderer == null ? null : AccessTools.DeclaredMethod(MeleeAnimationSupport.Renderer, "AddFromPostLoad");
 internal static bool Found => pending != null && Add != null;

 internal static void Register() {
  if (!(pending!.GetValue(null) is IList { Count: > 0 })) return;
  Rand.PushState(Find.TickManager.TicksGame);
  try { Add!.Invoke(null, null); }
  finally { Rand.PopState(); }
 }
}

[ForMod(MeleeAnimationSupport.PackageId)]
[HarmonyPatch]
static class MeleeAnimationLoadedPatch {
 static bool Prepare() => MeleeAnimationLoaded.Found;
 static System.Collections.Generic.IEnumerable<MethodBase> TargetMethods() {
  yield return AccessTools.Method(typeof(Game), nameof(Game.UpdatePlay));
  yield return AccessTools.Method(typeof(TickManager), nameof(TickManager.DoSingleTick));
 }
 static void Prefix() { if (Session.LockstepControllingClock) MeleeAnimationLoaded.Register(); }
}

/// <summary>
/// A pawn's melee data is made the first time anything asks, and its cooldowns then count every tick. Asked by one
/// player's interface (a table column, a right-click menu), it must not enter that player's game only.
/// </summary>
[ForMod(MeleeAnimationSupport.PackageId)]
[HarmonyPatch]
static class MeleeAnimationDataOnTicks {
 static readonly Type? component = AccessTools.TypeByName("AM.PawnData.GameComp") ?? AccessTools.TypeByName("AM.GameComp");
 static readonly Type? data = AccessTools.TypeByName("AM.PawnData.PawnMeleeData");
 static readonly FieldInfo? known = component == null ? null : AccessTools.Field(component, "pawnMeleeData");
 static readonly FieldInfo? owner = data == null ? null : AccessTools.Field(data, "Pawn");
 // The same stand-in for the same pawn, so that a click on a column is still seen as a change of it.
 static readonly ConditionalWeakTable<Pawn, object> shown = new ConditionalWeakTable<Pawn, object>();
 static MethodBase? Target => component == null ? null : AccessTools.DeclaredMethod(component, "GetOrCreateData");
 static bool Prepare() => Target != null && known != null && owner != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix(object __instance, Pawn __0, ref object? __result) {
  if (!Session.LockstepControllingClock || Session.InSimulation || __0 == null || __0.Destroyed
      || !(known!.GetValue(__instance) is IDictionary all) || all.Contains(__0)) return true;
  __result = shown.GetValue(__0, pawn => {
   var made = Activator.CreateInstance(data!)!;
   owner!.SetValue(made, pawn);
   return made;
  });
  return false;
 }
}

/// <summary>The auto-execute and auto-lasso columns of the pawn tables write the pawn's data while they draw.</summary>
internal static class MeleeAnimationOptions {
 internal static MethodInfo? Cell => AccessTools.TypeByName("AM.ColumnWorkers.PawnColumnWorker_Base") is Type t ? AccessTools.DeclaredMethod(t, "DoCell") : null;

 internal static void Register() {
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(MeleeAnimationOptions), nameof(Send)));
  if (Cell == null) Log.Warning("[RimCoop] Melee Animation has changed: its columns are not synchronized.");
  // The duel spot: the two duelists are picked in this player's menus, the start of the duel is shared.
  var spot = AccessTools.TypeByName("AM.Buildings.Building_DuelSpot");
  var pick = spot == null ? null : AccessTools.DeclaredMethod(spot, "ClickedStartDuel");
  var start = spot == null ? null : AccessTools.DeclaredMethod(spot, "TryStartDuel");
  if (pick == null || start == null) Log.Warning("[RimCoop] Melee Animation has changed: duels started at a duel spot are not synchronized.");
  else {
   GizmoInput.LocalActions.Add(pick);
   MpApi.MpBridge.SyncMethod(start);
  }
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
