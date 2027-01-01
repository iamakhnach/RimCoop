using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// Fortified Features Framework, the missiles, the strike planner, the structural piles and the transfer ship.
/// The mod's own note says these are not synchronized: its windows and tabs write the game directly, some buttons
/// open a cursor or a window that a replayed press never shows, and a few values are first computed by the drawing.
/// </summary>
internal static class FortifiedSyncA {
 internal static Type? T(string name) => AccessTools.TypeByName("Fortified." + name);
 internal static bool InCoop => Session.LockstepControllingClock || Session.LockstepInputActive;

 internal static MethodInfo? M(string type, string name, Type[]? args = null) => T(type) is Type t ? AccessTools.DeclaredMethod(t, name, args) : null;

 static object? Get(object source, string name) => AccessTools.Field(source.GetType(), name) is FieldInfo f ? f.GetValue(source) : AccessTools.Property(source.GetType(), name)?.GetValue(source);

 static ThingComp? Comp(Thing? thing, string type) => (thing as ThingWithComps)?.AllComps.FirstOrDefault(c => c.GetType() == T(type));

 /// <summary>The methods the compiler made for the lambdas written inside a type.</summary>
 internal static IEnumerable<MethodInfo> Lambdas(string type) {
  if (T(type) is not Type root) return Enumerable.Empty<MethodInfo>();
  var types = new List<Type> { root };
  for (int i = 0; i < types.Count; i++) types.AddRange(types[i].GetNestedTypes(AccessTools.all));
  return types.SelectMany(AccessTools.GetDeclaredMethods).Where(m => m.Name.Contains(">b__") && m.GetMethodBody() != null);
 }

 internal static bool Uses(MethodBase method, string member) =>
  PatchProcessor.ReadMethodBody(method).Any(p => (p.Key == OpCodes.Call || p.Key == OpCodes.Callvirt || p.Key == OpCodes.Ldftn) && p.Value is MethodBase called && called.Name == member);

 /// <summary>What a lambda captured, through the captures of the methods around it.</summary>
 internal static IEnumerable<object> Captured(object closure, int depth = 0) {
  yield return closure;
  if (depth >= 3 || !closure.GetType().Name.Contains("<")) yield break;
  foreach (var field in closure.GetType().GetFields(AccessTools.all))
   if (!field.IsStatic && field.GetValue(closure) is object value)
    foreach (var inner in Captured(value, depth + 1)) yield return inner;
 }

 internal static void Register() {
  var missing = new List<string>();
  void Sync(MethodInfo? method, string name) { if (method != null) MpApi.MpBridge.SyncMethod(method); else missing.Add(name); }
  // The assembly bench window.
  foreach (var name in new[] { "PlaceOrder", "SetDraft", "SetOutputMode", "SetRemaining", "CancelOrder" }) Sync(M("CompMissileAssemblyBench", name), "bench." + name);
  // The strike planner and its window.
  Sync(M("CompStrikeConsole", "CancelMission"), "CancelMission");
  Sync(M("CompStrikeConsole", "TryFireFromUI"), "TryFireFromUI");
  // "Stop observing" of the alert, landing the transfer ship, a transfer plan and its launch.
  Sync(M("Alert_StrikeMapExpiry", "EndObservationEarly"), "EndObservationEarly");
  Sync(M("TransferLandingUtility", "Land"), "Land");
  Sync(M("CompTransferConsole", "SetPlan"), "SetPlan");
  Sync(M("CompTransferConsole", "BeginLaunchSequence"), "BeginLaunchSequence");
  foreach (var name in new[] { nameof(SetPending), nameof(Eject), nameof(Commit), nameof(Adjust), nameof(SetAutoFire), nameof(RenameMission), nameof(Link), nameof(ChooseAim) })
   MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(FortifiedSyncA), name));

  // Buttons that open this player's own cursor or window: pressed where they are, what they confirm is sent.
  void Local(string name, int expected, IEnumerable<MethodBase?> methods) {
   var found = methods.OfType<MethodBase>().ToList();
   foreach (var m in found) GizmoInput.LocalActions.Add(m);
   if (found.Count < expected) missing.Add(name);
  }
  Local("strike targeting", 1, new MethodBase?[] { M("CompStrikeConsole", "BeginTargeting") });
  Local("transfer planning", 2, Lambdas("CompTransferConsole").Where(m => Uses(m, "StartPlanning") || Uses(m, "StartPlanningImpact")));
  Local("fire wave", 1, Lambdas("CompStrikeConsole").Where(m => Uses(m, "TryFireFromUI")));
  Local("link selected piles", 1, Lambdas("CompStructuralPile").Where(m => m.GetParameters().Length == 0 && Uses(m, "OrderLink")));

  DesignatorHooks.All.Add((d, method, args) => d.GetType() == T("Designator_LandTransferShip") ? DesignatorHook.Local : DesignatorHook.None);
  RenameHooks.All.Add(Rename);
  if (missing.Count > 0) Log.Warning("[RimCoop] Fortified Features Framework has changed, not synchronized: " + string.Join(", ", missing));
 }

 // ---- the missile tab: the next configuration of a missile ----

 internal sealed class Pending { public ThingComp Comp = null!; public Def? Body; public List<Def> Parts = null!; public bool Confirmed; }

 static object Config(ThingComp comp) => Get(comp, "pending")!;
 static List<Def> Parts(object config) => ((IList)Get(config, "parts")!).Cast<Def>().ToList();

 internal static Pending? Snapshot(ThingComp? comp) {
  if (comp == null || !MpApi.MpBridge.Capturing) return null;
  AccessTools.Method(comp.GetType(), "EnsureInit").Invoke(comp, null);
  var config = Config(comp);
  return new Pending { Comp = comp, Body = Get(config, "body") as Def, Parts = Parts(config), Confirmed = (bool)Get(comp, "assemblyConfirmed")! };
 }

 static void Write(ThingComp comp, Def? body, List<Def> parts, bool confirmed) {
  var config = Config(comp);
  AccessTools.Field(config.GetType(), "body").SetValue(config, body);
  var list = (IList)Activator.CreateInstance(AccessTools.Field(config.GetType(), "parts").FieldType)!;
  foreach (var part in parts) list.Add(part);
  AccessTools.Field(config.GetType(), "parts").SetValue(config, list);
  AccessTools.Field(comp.GetType(), "assemblyConfirmed").SetValue(comp, confirmed);
 }

 internal static void Send(Pending? before) {
  if (before == null) return;
  var config = Config(before.Comp);
  var body = Get(config, "body") as Def;
  var parts = Parts(config);
  bool confirmed = (bool)Get(before.Comp, "assemblyConfirmed")!;
  if (body == before.Body && confirmed == before.Confirmed && parts.SequenceEqual(before.Parts)) return;
  Write(before.Comp, before.Body, before.Parts, before.Confirmed);
  SetPending(before.Comp, body, parts, confirmed);
 }

 static void SetPending(ThingComp comp, Def? body, List<Def> parts, bool confirmed) {
  if (comp == null) return;
  AccessTools.Method(comp.GetType(), "EnsureInit").Invoke(comp, null);
  Write(comp, body, parts, confirmed);
  AccessTools.Method(comp.GetType(), "RefundDeliveredIfIdle").Invoke(comp, null);
 }

 // ---- the rack's inventory tab ----

 static void Eject(Thing rackThing, Thing missile, int count) {
  if (rackThing == null || missile == null) return;
  var rack = M("MissileRackUtility", "Of")?.Invoke(null, new object[] { rackThing });
  if (rack != null) M("ITab_MissileInventory", "EjectMissile")?.Invoke(null, new[] { rack, missile, count });
 }

 internal static bool CaptureEject(object rack, Thing missile, int count) {
  if (!MpApi.MpBridge.Capturing || Get(rack, "RackThing") is not Thing thing) return true;
  Eject(thing, missile, count);
  return false;
 }

 // ---- the strike plan ----

 static string Save(object saveable) => ScribeSync.Save((IExposable)saveable) ?? throw new InvalidOperationException("Could not save " + saveable.GetType().Name);

 static object Load(string xml, Type type) => AccessTools.Method(typeof(ScribeSync), nameof(ScribeSync.Load)).MakeGenericMethod(type).Invoke(null, new object[] { xml })
  ?? throw new InvalidOperationException("Could not load " + type.Name);

 internal static bool CaptureCommit(ThingComp console, object draft, ref string? reason, ref bool result) {
  if (!MpApi.MpBridge.Capturing) return true;
  reason = (string?)AccessTools.Method(console.GetType(), "ValidateDraft").Invoke(console, new[] { draft });
  result = reason == null;
  if (result) Commit(console, Save(draft));
  return false;
 }

 static void Commit(ThingComp console, string xml) {
  if (console == null) return;
  var args = new object?[] { Load(xml, T("StrikeMission")!), null };
  if (AccessTools.Method(console.GetType(), "Commit").Invoke(console, args) is false && args[1] is string reason)
   Messages.Message(reason, MessageTypeDefOf.RejectInput, false);
 }

 internal static bool CaptureAdjust(ThingComp console, IEnumerable waves, ref string? reason, ref bool result) {
  if (!MpApi.MpBridge.Capturing) return true;
  reason = (string?)AccessTools.Method(console.GetType(), "CannotAdjustReason").Invoke(console, null)
   ?? (string?)AccessTools.Method(console.GetType(), "ValidateAdjustment").Invoke(console, new object[] { waves });
  result = reason == null;
  if (result) Adjust(console, waves.Cast<object>().Select(Save).ToList());
  return false;
 }

 static void Adjust(ThingComp console, List<string> xml) {
  if (console == null || Get(console, "mission") is not object mission) return;
  var type = T("StrikeWave")!;
  var waves = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(type))!;
  // The mod tells a fired or skipped round apart by the object itself: those are the mission's own again.
  var closed = ((IList)Get(mission, "waves")!).Cast<object>().SelectMany(w => ((IList)Get(w, "slots")!).Cast<object>())
   .Where(s => Get(s, "state")!.ToString() is not ("Pending" or "Queued")).ToList();
  foreach (var text in xml) {
   var wave = Load(text, type);
   var slots = (IList)Get(wave, "slots")!;
   for (int i = 0; i < slots.Count; i++) {
    var slot = slots[i]!;
    var own = closed.FirstOrDefault(s => new[] { "state", "round", "launcher", "launchTick", "track", "skipReason" }.All(f => Equals(Get(s, f), Get(slot, f))));
    if (own == null) continue;
    slots[i] = own;
    closed.Remove(own);
   }
   waves.Add(wave);
  }
  var args = new object?[] { waves, null };
  if (AccessTools.Method(console.GetType(), "ApplyAdjustment").Invoke(console, args) is false && args[1] is string reason)
   Messages.Message(reason, MessageTypeDefOf.RejectInput, false);
 }

 static IEnumerable<ThingComp> Consoles() => Find.Maps.SelectMany(m => m.listerBuildings.allBuildingsColonist).Select(b => Comp(b, "CompStrikeConsole")).OfType<ThingComp>();

 /// <summary>A wave of a confirmed mission (a draft in a window is this player's own until it is confirmed).</summary>
 internal static (ThingComp console, int index) WaveOf(object wave) {
  foreach (var console in Consoles())
   if (Get(console, "mission") is object mission && ((IList)Get(mission, "waves")!).IndexOf(wave) is int i && i >= 0) return (console, i);
  return (null!, -1);
 }

 static void SetAutoFire(ThingComp console, int index, bool value) {
  if (console == null || Get(console, "mission") is not object mission) return;
  var waves = (IList)Get(mission, "waves")!;
  if (index >= 0 && index < waves.Count) AccessTools.Field(waves[index]!.GetType(), "autoFire").SetValue(waves[index], value);
 }

 internal static void SendAutoFire(object wave, bool before) {
  var field = AccessTools.Field(wave.GetType(), "autoFire");
  bool now = (bool)field.GetValue(wave)!;
  if (now == before) return;
  var (console, index) = WaveOf(wave);
  if (console == null) return;
  field.SetValue(wave, before);
  SetAutoFire(console, index, now);
 }

 static RenameHook Rename(object target, string name) {
  if (target.GetType() != T("StrikeMission")) return RenameHook.None;
  var console = Consoles().FirstOrDefault(c => ReferenceEquals(Get(c, "mission"), target));
  // A plan not yet confirmed exists only in this player's window: its name goes with the confirmation.
  if (console == null) return RenameHook.Local;
  RenameMission(console, name);
  return RenameHook.Handled;
 }

 static void RenameMission(ThingComp console, string name) {
  if (console != null && Get(console, "mission") is object mission) AccessTools.Property(mission.GetType(), "RenamableLabel").SetValue(mission, name);
 }

 // ---- structural piles ----

 internal static bool CaptureLink(ThingComp a, ThingComp b) {
  if (!MpApi.MpBridge.Capturing) return true;
  Link(a, b);
  return false;
 }

 static void Link(ThingComp a, ThingComp b) {
  if (a != null && b != null) M("PileLinkUtility", "OrderLink")!.Invoke(null, new object[] { a, b });
 }

 // ---- a warhead whose target the player chooses on arrival ----

 /// <summary>The missiles that arrived and wait for a target, by world object id; the same on every computer (cleared on load).</summary>
 internal static readonly Dictionary<int, object> Arrived = new Dictionary<int, object>();
 /// <summary>Those this player has already answered for.</summary>
 internal static readonly HashSet<int> Answered = new HashSet<int>();

 internal static void Aim(object closure, IntVec3? cell) {
  if (!MpApi.MpBridge.Capturing) return;
  var missile = Captured(closure).OfType<RimWorld.Planet.WorldObject>().FirstOrDefault();
  var map = Captured(closure).SelectMany(o => o.GetType().GetFields(AccessTools.all).Where(f => !f.IsStatic && f.FieldType == typeof(Map)).Select(f => f.GetValue(o))).OfType<Map>().FirstOrDefault();
  if (missile == null || map == null || !Answered.Add(missile.ID)) return;
  ChooseAim(missile.ID, map, cell ?? map.Center);
 }

 static void ChooseAim(int id, Map map, IntVec3 cell) {
  if (map == null || !Arrived.TryGetValue(id, out var missile)) return;
  Arrived.Remove(id);
  var group = Get(missile, "MirvWarheadGroup");
  if (group != null) AccessTools.Method(group.GetType(), "SetAim").Invoke(group, new object[] { map, cell, false });
  AccessTools.Method(missile.GetType(), "SpawnIncoming").Invoke(missile, new object[] { Get(missile, "IncomingThingDef")!, cell, map, false });
  // Someone else still holds the cursor for this missile: put it away (the cancel patch keeps it from firing).
  if (AccessTools.Field(typeof(Targeter), "actionWhenFinished").GetValue(Find.Targeter) is Delegate finished && finished.Target != null
      && Captured(finished.Target).Contains(missile)) Find.Targeter.StopTargeting();
 }

}

[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedPendingTabPatch {
 static MethodBase? Target => FortifiedSyncA.M("ITab_MissileAssembly", "FillTab");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static void Prefix(object __instance, out FortifiedSyncA.Pending? __state) =>
  __state = FortifiedSyncA.Snapshot(AccessTools.Property(__instance.GetType(), "Comp").GetValue(__instance) as ThingComp);
 static void Postfix(FortifiedSyncA.Pending? __state) => FortifiedSyncA.Send(__state);
}

[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedPendingDesignPatch {
 static MethodBase? Target => FortifiedSyncA.M("ITab_MissileAssembly", "ApplyDesign");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static void Prefix(ThingComp __0, out FortifiedSyncA.Pending? __state) => __state = FortifiedSyncA.Snapshot(__0);
 static void Postfix(FortifiedSyncA.Pending? __state) => FortifiedSyncA.Send(__state);
}

/// <summary>The choices of the body and part menus of the missile tab.</summary>
[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedPendingChoicePatch {
 static IEnumerable<MethodBase> Choices() => FortifiedSyncA.Lambdas("ITab_MissileAssembly").Where(m => m.GetParameters().Length == 0 && FortifiedSyncA.Uses(m, "RefundDeliveredIfIdle"));
 static bool Prepare() => Choices().Any();
 static IEnumerable<MethodBase> TargetMethods() => Choices();
 static void Prefix(object __instance, out FortifiedSyncA.Pending? __state) =>
  __state = FortifiedSyncA.Snapshot(FortifiedSyncA.Captured(__instance).OfType<ThingComp>().FirstOrDefault(c => c.GetType() == FortifiedSyncA.T("CompMissileConfig")));
 static void Postfix(FortifiedSyncA.Pending? __state) => FortifiedSyncA.Send(__state);
}

/// <summary>Resources are refunded by the command, not by the click; instant assembly (a developer mode cheat) is off.</summary>
[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedInterfaceAssemblyPatch {
 static IEnumerable<MethodBase> Targets() => new[] { FortifiedSyncA.M("CompMissileConfig", "RefundDeliveredIfIdle"), FortifiedSyncA.M("MissileAssemblyUtility", "TryInstantAssemble") }.OfType<MethodBase>();
 static bool Prepare() => Targets().Any();
 static IEnumerable<MethodBase> TargetMethods() => Targets();
 static bool Prefix() => !MpApi.MpBridge.Capturing;
}

[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedEjectPatch {
 static MethodBase? Target => FortifiedSyncA.M("ITab_MissileInventory", "EjectMissile");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix(object __0, Thing __1, int __2) => FortifiedSyncA.CaptureEject(__0, __1, __2);
}

[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedCommitPatch {
 static MethodBase? Target => FortifiedSyncA.M("CompStrikeConsole", "Commit");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix(ThingComp __instance, object __0, ref string? __1, ref bool __result) => FortifiedSyncA.CaptureCommit(__instance, __0, ref __1, ref __result);
}

[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedAdjustPatch {
 static MethodBase? Target => FortifiedSyncA.M("CompStrikeConsole", "ApplyAdjustment");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix(ThingComp __instance, object __0, ref string? __1, ref bool __result) => FortifiedSyncA.CaptureAdjust(__instance, (IEnumerable)__0, ref __1, ref __result);
}

[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedAutoFirePatch {
 static MethodBase? Target => FortifiedSyncA.M("Dialog_StrikePlan", "DrawAutoFireToggle");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static void Prefix(object __2, out bool? __state) => __state = MpApi.MpBridge.Capturing ? (bool)AccessTools.Field(__2.GetType(), "autoFire").GetValue(__2)! : (bool?)null;
 static void Postfix(object __2, bool? __state) { if (__state is bool before) FortifiedSyncA.SendAutoFire(__2, before); }
}

/// <summary>
/// The window that plans a strike remembers its draft in a static field, and the airframes of that draft count as
/// taken. Only the planning player has it, so the shared simulation does not look at it.
/// </summary>
[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedDraftSortiePatch {
 static FieldInfo? Draft => FortifiedSyncA.T("StrikeSorties") is Type t ? AccessTools.DeclaredField(t, "draft") : null;
 static IEnumerable<MethodBase> Targets() => FortifiedSyncA.T("StrikeSorties") is Type t ? AccessTools.GetDeclaredMethods(t).Where(m => m.Name == "For") : Enumerable.Empty<MethodInfo>();
 static bool Prepare() => Draft != null && Targets().Any();
 static IEnumerable<MethodBase> TargetMethods() => Targets();
 static void Prefix(out object? __state) {
  __state = null;
  if (!FortifiedSyncA.InCoop || !Session.InSimulation || MpApi.MpBridge.Executing > 0) return;
  __state = Draft!.GetValue(null);
  if (__state != null) Draft.SetValue(null, null);
 }
 static void Finalizer(object? __state) { if (__state != null) Draft!.SetValue(null, __state); }
}

/// <summary>The planner names a new mission with the game's random numbers, in one player's interface.</summary>
[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedPlannerRandPatch {
 static MethodBase? Target => FortifiedSyncA.M("CompStrikeConsole", "OpenPlanner");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static void Prefix() => Rand.PushState();
 static void Finalizer() => Rand.PopState();
}

/// <summary>The launch effects draw random numbers only on the computer that looks at that map.</summary>
[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedLaunchEffectPatch {
 static MethodBase? Target => FortifiedSyncA.M("CompEffecterLaunch", "CompTick");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static void Prefix() => Rand.PushState();
 static void Finalizer() => Rand.PopState();
}

[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedLinkPatch {
 static MethodBase? Target => FortifiedSyncA.M("PileLinkUtility", "OrderLink");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix(ThingComp __0, ThingComp __1) => FortifiedSyncA.CaptureLink(__0, __1);
}

/// <summary>
/// The ship's footprint and survey are kept for some ticks and computed by whoever asks first: a selected building
/// or an open tab made them on one computer only. The simulation computes its own, once a tick.
/// </summary>
[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedShipCachePatch {
 sealed class Ticks { public int Footprint = -1, Survey = -1; }
 static readonly ConditionalWeakTable<object, Ticks> computed = new ConditionalWeakTable<object, Ticks>();

 static IEnumerable<MethodBase> Targets() => FortifiedSyncA.T("PileNetwork") is Type t
  ? new MethodBase?[] { AccessTools.DeclaredMethod(t, "EnsureFootprint"), AccessTools.DeclaredPropertyGetter(t, "Survey") }.OfType<MethodBase>() : Enumerable.Empty<MethodBase>();
 static bool Prepare() => Targets().Count() == 2;
 static IEnumerable<MethodBase> TargetMethods() => Targets();

 static void Prefix(object __instance, MethodBase __originalMethod) {
  if (!FortifiedSyncA.InCoop || !Session.InSimulation) return;
  var ticks = computed.GetValue(__instance, _ => new Ticks());
  int now = Find.TickManager.TicksGame;
  if (__originalMethod.Name == "EnsureFootprint") {
   if (ticks.Footprint == now) return;
   ticks.Footprint = now;
   AccessTools.Field(__instance.GetType(), "footprintTick").SetValue(__instance, -1);
  } else if (ticks.Survey != now) {
   ticks.Survey = now;
   AccessTools.Field(__instance.GetType(), "survey").SetValue(__instance, null);
  }
 }
}

/// <summary>
/// The transfer ship leaves and lands through a loading screen started from the tick (or a button): the host's loading
/// screen made it resend the whole colony, and the cutscene finished the departure when each player's own animation
/// ended. In the shared game it all happens at once, in the same tick, without the cutscene.
/// </summary>
[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedTransferNowPatch {
 internal static int Depth;
 static IEnumerable<MethodBase> Targets() => new[] {
  FortifiedSyncA.M("ShipSeparationUtility", "Launch"), FortifiedSyncA.M("ShipSeparationUtility", "DebugSeparateNow"),
  FortifiedSyncA.M("TransferLandingUtility", "BeginLanding"), FortifiedSyncA.M("TransferLandingUtility", "Land") }.OfType<MethodBase>();
 static bool Prepare() => Targets().Any();
 static IEnumerable<MethodBase> TargetMethods() => Targets();
 static FieldInfo? Skip => FortifiedSyncA.T("TransferLandingUtility") is Type t ? AccessTools.DeclaredField(t, "skipLandingCutscene") : null;

 [HarmonyPriority(Priority.Low)]
 static void Prefix(MethodBase __originalMethod, object[] __args, bool __runOriginal, out bool? __state) {
  __state = null;
  // A click that was turned into a command does nothing here.
  if (!__runOriginal || !FortifiedSyncA.InCoop || !Session.InSimulation) return;
  __state = Skip?.GetValue(null) is true;
  Skip?.SetValue(null, true);
  Depth++;
 }
 static void Finalizer(bool? __state) {
  if (__state is not bool skip) return;
  Skip?.SetValue(null, skip);
  Depth--;
 }
}

[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedLongEventPatch {
 static MethodBase? Target => AccessTools.Method(typeof(LongEventHandler), nameof(LongEventHandler.QueueLongEvent),
  new[] { typeof(Action), typeof(string), typeof(bool), typeof(Action<Exception>), typeof(bool), typeof(bool), typeof(Action) });
 static bool Prepare() => Target != null && FortifiedSyncA.T("ShipSeparationUtility") != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix(Action action, Action<Exception>? exceptionHandler, Action? callback) {
  if (FortifiedTransferNowPatch.Depth == 0 || action == null) return true;
  try { action(); callback?.Invoke(); }
  catch (Exception e) { if (exceptionHandler != null) exceptionHandler(e); else Log.Error("[RimCoop] " + e); }
  return false;
 }
}

/// <summary>A second computer's placement of an already landed ship does nothing.</summary>
[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedLandedPatch {
 static MethodBase? Target => FortifiedSyncA.M("TransferLandingUtility", "Land");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix(RimWorld.Planet.MapParent __0, Map __1) => !FortifiedSyncA.InCoop || !Session.InSimulation || __0 != null && !__0.Destroyed && __0.HasMap && __1 != null;
}

/// <summary>The departure cutscene's end is what abandons the emptied map and sends the letter: that happens now.</summary>
[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedCutscenePatch {
 static bool Prepare() => FortifiedSyncA.T("TransferTakeoffCutscene") != null;
 static MethodBase TargetMethod() => AccessTools.Method(typeof(WindowStack), nameof(WindowStack.Add));
 [HarmonyPriority(Priority.First)]
 static bool Prefix(Window window) {
  if (!FortifiedSyncA.InCoop || !Session.InSimulation || window.GetType() != FortifiedSyncA.T("TransferTakeoffCutscene")) return true;
  (AccessTools.Field(window.GetType(), "onComplete").GetValue(window) as Action)?.Invoke();
  return false;
 }
}

[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedPlanLaunchPatch {
 static MethodBase? Target => FortifiedSyncA.M("CompTransferConsole", "SetPlan");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 /// <summary>"Launch on confirm": the window asked right after setting the plan, which is now a command.</summary>
 static void Postfix(ThingComp __instance, object __0, bool __runOriginal) {
  if (!__runOriginal || MpApi.MpBridge.Executing == 0 || AccessTools.Field(__0.GetType(), "launchOnConfirm").GetValue(__0) is not true) return;
  if (AccessTools.Method(__instance.GetType(), "LaunchBlockedReason").Invoke(__instance, null) == null)
   AccessTools.Method(__instance.GetType(), "BeginLaunchSequence").Invoke(__instance, null);
 }
}

[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedArrivalPatch {
 static MethodBase? Target => FortifiedSyncA.M("WorldObject_OutgoingMissile", "OnArrived");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static void Prefix(RimWorld.Planet.WorldObject __instance) {
  if (FortifiedSyncA.InCoop) FortifiedSyncA.Arrived[__instance.ID] = __instance;
 }
}

/// <summary>The cursor every player gets when such a missile arrives: the first answer is sent, and it fires for all.</summary>
[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedAimChosenPatch {
 static IEnumerable<MethodBase> Targets() => FortifiedSyncA.Lambdas("WorldObject_OutgoingMissile")
  .Where(m => m.ReturnType == typeof(void) && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(LocalTargetInfo) && FortifiedSyncA.Uses(m, "SpawnIncoming"));
 static bool Prepare() => Targets().Any();
 static IEnumerable<MethodBase> TargetMethods() => Targets();
 static bool Prefix(object __instance, LocalTargetInfo __0) {
  if (!FortifiedSyncA.InCoop) return true;
  FortifiedSyncA.Aim(__instance, __0.Cell);
  return false;
 }
}

[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedAimCancelledPatch {
 static IEnumerable<MethodBase> Targets() => FortifiedSyncA.Lambdas("WorldObject_OutgoingMissile")
  .Where(m => m.ReturnType == typeof(void) && m.GetParameters().Length == 0 && FortifiedSyncA.Uses(m, "SpawnIncoming"));
 static bool Prepare() => Targets().Any();
 static IEnumerable<MethodBase> TargetMethods() => Targets();
 static bool Prefix(object __instance) {
  if (!FortifiedSyncA.InCoop) return true;
  FortifiedSyncA.Aim(__instance, null);
  return false;
 }
}

/// <summary>While aiming, the mod pauses the game on every frame; in the shared game players pause themselves.</summary>
[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedAimPausePatch {
 static IEnumerable<MethodBase> Targets() => FortifiedSyncA.Lambdas("WorldObject_OutgoingMissile")
  .Where(m => m.GetParameters().Length == 1 && FortifiedSyncA.Uses(m, "set_CurTimeSpeed") && !FortifiedSyncA.Uses(m, "SpawnIncoming"));
 static bool Prepare() => Targets().Any();
 static IEnumerable<MethodBase> TargetMethods() => Targets();
 static bool Prefix() => !FortifiedSyncA.InCoop;
}
}
