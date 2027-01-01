using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RimCoop {
/// <summary>
/// The News: every button of its windows (aid, diplomats, covert operations, requests, subscriptions, dismissing and
/// pinning stories) calls the mod's world component straight from the interface, so in co-op it happened only for the
/// player who clicked. The call is sent as tn.call and made on every computer; why it failed comes back to the sender.
/// The subscription window also writes into the subscriptions themselves: those changes are taken back and sent as
/// tn.subscription.
/// </summary>
internal static class TheNewsSupport {
 internal const string PackageId = ModFixes.TheNews;
 const string CallKind = "tn.call", SubscriptionKind = "tn.subscription";

 static readonly string[] Actions = {
  "TrySendAid", "TryAidBesieged", "TrySendDiplomat", "TryRecallDiplomat", "SetAutoRecallAtCap", "TryLaunchCovOp", "TryRequestIntelReport",
  "TryRequestVerify", "TryRequestBriefing", "TryRequestCeasefire", "TryRequestSanctionsRelief", "TryRequestTradeCorridorStatus",
  "TrySupportRegime", "TryJamBroadcast", "TryExposePropaganda", "TryRequestCredibilityChallenge", "TryIssueColonyAdvisory",
  "TryDecodeNumbersFeed", "AddDefaultSubscriptionsIfMissing", "CreateNewSubscription", "DeleteSubscription",
  "ResetSubscriptionsToDefaults", "MarkViewed", "SetStoryDismissed", "SetThreadPinned", "RestoreAllDismissed", "CycleColonyInformationPosture",
 };

 static readonly Type? component = AccessTools.TypeByName("TheNews.NewsWorldComponent");
 static readonly Type? item = AccessTools.TypeByName("TheNews.NewsItem");
 static readonly Type? subscription = AccessTools.TypeByName("TheNews.NewsWorldComponent+NewsSubscription");
 static readonly Type? dialog = AccessTools.TypeByName("TheNews.Dialog_NewsSubscriptions");
 static readonly PropertyInfo? news = component == null ? null : AccessTools.Property(component, "News");
 static readonly FieldInfo? eventId = item == null ? null : AccessTools.Field(item, "EventId");
 static readonly FieldInfo? viewed = component == null ? null : AccessTools.Field(component, "_viewedEventIds");
 static readonly FieldInfo? subscriptions = component == null ? null : AccessTools.Field(component, "_subscriptions");
 static readonly FieldInfo? subscriptionId = subscription == null ? null : AccessTools.Field(subscription, "Id");
 static readonly MethodInfo? candidates = component == null ? null : AccessTools.DeclaredMethod(component, "GetEligibleDiplomatCandidates");
 internal static readonly MethodInfo? Contents = dialog == null ? null : AccessTools.DeclaredMethod(dialog, "DoWindowContents");

 internal static bool Available => component != null && news != null && eventId != null && viewed != null && candidates != null;
 internal static bool SubscriptionsAvailable => Available && subscriptions != null && subscriptionId != null && Contents != null;

 internal static IEnumerable<MethodBase> Methods(bool returnsBool) => component == null ? Enumerable.Empty<MethodBase>()
  : component.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
   .Where(m => Actions.Contains(m.Name) && m.ReturnType == (returnsBool ? typeof(bool) : typeof(void))).Cast<MethodBase>();

 internal static void Register() {
  if (!Available) return;
  ModSupport.Register(CallKind, ApplyCall);
  if (!SubscriptionsAvailable) return;
  ModSupport.Register(SubscriptionKind, ApplySubscription);
  // Its edits are sent from here; the general window watch would see them a second time.
  ModWindowWatch.LeaveAlone(dialog!);
 }

 static WorldComponent? Component() => Find.World.components.FirstOrDefault(c => c.GetType() == component);
 static string I(int v) => v.ToString(CultureInfo.InvariantCulture);
 static bool N(string s, out int v) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v);

 // ---- buttons ----

 static string? Encode(Type type, object? value) {
  if (type == typeof(string)) return ((string?)value ?? "").Replace("\n", " ");
  if (type == typeof(bool)) return value is true ? "1" : "0";
  if (type.IsEnum) return I(Convert.ToInt32(value, CultureInfo.InvariantCulture));
  if (type == item) return value == null ? "" : (string?)eventId!.GetValue(value);
  if (typeof(Faction).IsAssignableFrom(type)) return I((value as Faction)?.loadID ?? -1);
  if (typeof(Pawn).IsAssignableFrom(type)) return I((value as Pawn)?.thingIDNumber ?? -1);
  return null;
 }

 static bool Decode(Type type, string text, object target, out object? value) {
  value = null;
  if (type == typeof(string)) { value = text; return true; }
  if (type == typeof(bool)) { value = text == "1"; return true; }
  if (type.IsEnum) { if (!N(text, out var e)) return false; value = Enum.ToObject(type, e); return true; }
  if (type == item) {
   value = ((IEnumerable)news!.GetValue(target)).Cast<object>().FirstOrDefault(x => (string?)eventId!.GetValue(x) == text);
   return value != null;
  }
  if (!N(text, out var id)) return false;
  if (typeof(Faction).IsAssignableFrom(type)) { value = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => f.loadID == id); return id < 0 || value != null; }
  if (typeof(Pawn).IsAssignableFrom(type)) { value = ((IEnumerable)candidates!.Invoke(target, null)).Cast<Pawn>().FirstOrDefault(p => p.thingIDNumber == id); return value != null; }
  return false;
 }

 /// <summary>The player's click: sent instead of made. True lets the mod's own method run.</summary>
 internal static bool Send(object instance, MethodBase method, object?[] args) {
  if (!MpApi.MpBridge.Capturing) return true;
  // Selecting a story already read changes nothing and happens on every click in the list.
  if (method.Name == "MarkViewed" && (args[0] is not string read || viewed!.GetValue(instance) is HashSet<string> seen && seen.Contains(read))) return true;
  var fields = new List<string> { method.Name };
  var parameters = method.GetParameters();
  for (int i = 0; i < parameters.Length; i++) {
   if (parameters[i].IsOut) continue;
   var text = Encode(parameters[i].ParameterType, args[i]);
   if (text == null) { Log.ErrorOnce("[RimCoop] The News has changed: " + method.Name + " cannot be sent.", 0x52434D14); return true; }
   fields.Add(text);
  }
  ModSupport.Submit(CallKind, null, string.Join("\n", fields));
  return false;
 }

 static string? ApplyCall(Intent c) {
  var p = c.Option.Split('\n');
  var target = Component();
  if (target == null || !Actions.Contains(p[0])) return "Invalid command";
  var method = component!.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
   .FirstOrDefault(m => m.Name == p[0] && m.GetParameters().Count(x => !x.IsOut) == p.Length - 1);
  if (method == null) return "Invalid command";
  var parameters = method.GetParameters();
  var args = new object?[parameters.Length];
  for (int i = 0, next = 1; i < parameters.Length; i++) {
   if (parameters[i].IsOut) continue;
   if (!Decode(parameters[i].ParameterType, p[next++], target, out args[i])) return "That news or person is no longer available";
  }
  try {
   var map = Find.Maps.FirstOrDefault(m => m.uniqueID.ToString() == c.Map);
   Func<string?> call = () => {
    if (method.Invoke(target, args) is not false) return null;
    var reason = parameters.Select((x, i) => x.IsOut ? args[i] as string : null).FirstOrDefault(s => !s.NullOrEmpty());
    return reason ?? "The News refused this action";
   };
   return map == null ? call() : MapContext.Run(map, call);
  } catch (TargetInvocationException e) { return "The News action failed: " + (e.InnerException?.Message ?? e.Message); }
 }

 // ---- subscription settings ----

 /// <summary>What a subscription window last saw, and after which command.</summary>
 internal sealed class Seen { public int Version = -1; public Dictionary<string, Dictionary<FieldInfo, object?>> Values = new Dictionary<string, Dictionary<FieldInfo, object?>>(); }
 static readonly ConditionalWeakTable<object, Seen> windows = new ConditionalWeakTable<object, Seen>();
 static int version;

 static IEnumerable<object> Subscriptions() => Component() is { } target && subscriptions!.GetValue(target) is IEnumerable list
  ? list.Cast<object?>().Where(s => s != null).Select(s => s!) : Enumerable.Empty<object>();
 static IEnumerable<FieldInfo> Settings() => subscription!.GetFields(BindingFlags.Public | BindingFlags.Instance).Where(f => f != subscriptionId);

 /// <summary>Before and after the window draws (its menus write between draws): a change not made by a command is the
 /// player's, so it is taken back and sent.</summary>
 internal static void Watch(object window) {
  if (!Session.LockstepInputActive) return;
  var seen = windows.GetValue(window, _ => new Seen());
  bool mine = seen.Version == version && MpApi.MpBridge.Capturing;
  foreach (var sub in Subscriptions()) {
   var id = subscriptionId!.GetValue(sub) as string ?? "";
   if (mine && seen.Values.TryGetValue(id, out var before)) {
    var changed = before.Where(x => !Equals(x.Key.GetValue(sub), x.Value)).ToList();
    if (changed.Count > 0) {
     var lines = changed.Select(x => x.Key.Name + "=" + Convert.ToString(x.Key.FieldType.IsEnum ? Convert.ToInt32(x.Key.GetValue(sub), CultureInfo.InvariantCulture) : x.Key.GetValue(sub), CultureInfo.InvariantCulture));
     ModSupport.Submit(SubscriptionKind, null, string.Join("\n", new[] { id }.Concat(lines)));
     foreach (var x in changed) x.Key.SetValue(sub, x.Value);
    }
   }
   seen.Values[id] = Settings().ToDictionary(f => f, f => (object?)f.GetValue(sub));
  }
  seen.Version = version;
 }

 static string? ApplySubscription(Intent c) {
  var p = c.Option.Split('\n');
  var sub = Subscriptions().FirstOrDefault(s => subscriptionId!.GetValue(s) as string == p[0]);
  if (sub == null) return "That news or person is no longer available";
  foreach (var line in p.Skip(1)) {
   int eq = line.IndexOf('=');
   var field = eq < 0 ? null : Settings().FirstOrDefault(f => f.Name == line.Substring(0, eq));
   if (field == null) return "Invalid command";
   var text = line.Substring(eq + 1);
   if (field.FieldType == typeof(string)) field.SetValue(sub, text);
   else if (field.FieldType == typeof(bool)) field.SetValue(sub, text == "True");
   else if (N(text, out var number)) field.SetValue(sub, field.FieldType.IsEnum ? Enum.ToObject(field.FieldType, number) : number);
   else return "Invalid command";
  }
  version++;
  return null;
 }

 /// <summary>A command also changes what open windows saw.</summary>
 internal static void Changed() => version++;
}

[ForMod(TheNewsSupport.PackageId)]
[HarmonyPatch]
static class TheNewsButtonPatch {
 static bool Prepare() => TheNewsSupport.Available;
 static IEnumerable<MethodBase> TargetMethods() => TheNewsSupport.Methods(true);
 static bool Prefix(object __instance, MethodBase __originalMethod, object?[] __args, ref bool __result) {
  if (TheNewsSupport.Send(__instance, __originalMethod, __args)) return true;
  __result = true;
  return false;
 }
}

[ForMod(TheNewsSupport.PackageId)]
[HarmonyPatch]
static class TheNewsVoidButtonPatch {
 static bool Prepare() => TheNewsSupport.Available;
 static IEnumerable<MethodBase> TargetMethods() => TheNewsSupport.Methods(false);
 static bool Prefix(object __instance, MethodBase __originalMethod, object?[] __args) {
  if (!TheNewsSupport.Send(__instance, __originalMethod, __args)) return false;
  TheNewsSupport.Changed();
  return true;
 }
}

[ForMod(TheNewsSupport.PackageId)]
[HarmonyPatch]
static class TheNewsSubscriptionPatch {
 static bool Prepare() => TheNewsSupport.SubscriptionsAvailable;
 static MethodBase TargetMethod() => TheNewsSupport.Contents!;
 static void Prefix(object __instance) => TheNewsSupport.Watch(__instance);
 static void Postfix(object __instance) => TheNewsSupport.Watch(__instance);
}

/// <summary>
/// The News fills some of its data on first use, and its windows are often the first: a faction's leader persona
/// (drawn with another random stream inside the simulation), its capital and tech tier. In co-op the simulation
/// prepares them for every faction, so a window finds them ready and writes nothing on one computer only.
/// </summary>
[ForMod(TheNewsSupport.PackageId)]
[HarmonyPatch]
static class TheNewsPrewarmPatch {
 static readonly Type? component = AccessTools.TypeByName("TheNews.NewsWorldComponent");
 static readonly MethodInfo?[] getters = new[] { "GetLeaderPersona", "GetFactionCapitalTile", "GetFactionTechTier", "GetFactionReputation", "GetFactionPowerScore" }
  .Select(n => component == null ? null : AccessTools.DeclaredMethod(component, n, new[] { typeof(Faction) })).ToArray();
 static MethodInfo? Target => component == null ? null : AccessTools.DeclaredMethod(component, "WorldComponentTick");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;

 static void Postfix(object __instance) {
  if (!Session.LockstepControllingClock || Find.TickManager.TicksGame % 15 != 0) return;
  try {
   foreach (var faction in Find.FactionManager.AllFactionsListForReading) {
    if (faction == null || faction.IsPlayer || faction.def.hidden || faction.defeated) continue;
    foreach (var getter in getters) getter?.Invoke(__instance, new object[] { faction });
   }
  } catch (Exception e) { Log.ErrorOnce("[RimCoop] Could not prepare The News faction data: " + (e.InnerException?.Message ?? e.Message), 0x52434D15); }
 }
}

/// <summary>The colony standing is recomputed every 2500 ticks and the news generator reads it: a window must not
/// restart that period on one computer. It reads the simulation's value; before there is one it computes its own
/// and leaves the period unstarted.</summary>
[ForMod(TheNewsSupport.PackageId)]
[HarmonyPatch]
static class TheNewsStandingPatch {
 static readonly Type? component = AccessTools.TypeByName("TheNews.NewsWorldComponent");
 static readonly FieldInfo? tick = component == null ? null : AccessTools.Field(component, "_standingCacheTick");
 static MethodInfo? Target => component == null ? null : AccessTools.DeclaredMethod(component, "EnsureStandingCache");
 static bool Prepare() => Target != null && tick != null;
 static MethodBase TargetMethod() => Target!;

 static bool Prefix(object __instance, out bool __state) {
  __state = false;
  if (!Session.LockstepControllingClock || Session.InSimulation) return true;
  if ((int)tick!.GetValue(__instance) >= 0) return false;
  __state = true;
  return true;
 }
 static void Postfix(object __instance, bool __state) { if (__state) tick!.SetValue(__instance, -1); }
}

/// <summary>The radio reception cache is read by the news generator and by colonists' thoughts; the same rule.</summary>
[ForMod(TheNewsSupport.PackageId)]
[HarmonyPatch]
static class TheNewsReceptionInterfacePatch {
 static readonly Type? utility = AccessTools.TypeByName("TheNews.TN_ReceptionUtility");
 static readonly FieldInfo? next = utility == null ? null : AccessTools.Field(utility, "_nextCheckTickGame");
 static MethodInfo? Target => utility == null ? null : AccessTools.DeclaredMethod(utility, "RefreshCacheIfNeeded");
 static bool Prepare() => Target != null && next != null;
 static MethodBase TargetMethod() => Target!;

 static bool Prefix(out bool __state) {
  __state = false;
  if (!Session.LockstepControllingClock || Session.InSimulation) return true;
  if ((int)next!.GetValue(null) >= 0) return false;
  __state = true;
  return true;
 }
 static void Postfix(bool __state) { if (__state) next!.SetValue(null, -1); }
}

/// <summary>The average technology of the world is computed on first use and news events weigh factions by it: a
/// window computes its own and leaves it to the simulation to compute again.</summary>
[ForMod(TheNewsSupport.PackageId)]
[HarmonyPatch]
static class TheNewsTechReferencePatch {
 static readonly Type? component = AccessTools.TypeByName("TheNews.NewsWorldComponent");
 static readonly FieldInfo? ready = component == null ? null : AccessTools.Field(component, "_techReferenceInitialized");
 static MethodInfo? Target => component == null ? null : AccessTools.DeclaredMethod(component, "EnsureTechReference");
 static bool Prepare() => Target != null && ready != null;
 static MethodBase TargetMethod() => Target!;

 static bool Prefix(object __instance, out bool __state) {
  __state = false;
  if (!Session.LockstepControllingClock || Session.InSimulation) return true;
  if ((bool)ready!.GetValue(__instance)) return false;
  __state = true;
  return true;
 }
 static void Postfix(object __instance, bool __state) { if (__state) ready!.SetValue(__instance, false); }
}

/// <summary>
/// The News puts incident flags on the world map as real world objects, and the map's "incident overlay" button,
/// a setting of each player, creates and removes them. In co-op the objects exist for everyone whatever the button
/// says, and the button only hides them on this computer.
/// The mod also forgets after a load which flags it made and saves nothing to find them by, so each load added a
/// second set (co-op loads at every checkpoint): the old ones are removed before new ones are made.
/// </summary>
internal static class TheNewsFlags {
 static readonly Type? mod = AccessTools.TypeByName("TheNews.TheNewsMod");
 static readonly FieldInfo? settings = mod == null ? null : AccessTools.Field(mod, "Settings");
 static readonly FieldInfo? show = settings == null ? null : AccessTools.Field(settings.FieldType, "ShowWorldIncidentFlags");
 internal static readonly Type? Flag = AccessTools.TypeByName("TheNews.TN_ThreadFlagWorldObject");
 internal static readonly Type? Component = AccessTools.TypeByName("TheNews.NewsWorldComponent");
 internal static readonly FieldInfo? Known = Component == null ? null : AccessTools.Field(Component, "_flagsByKey");
 internal static bool Available => Flag != null && Known != null && show != null;

 internal static bool Shown => settings!.GetValue(null) is not { } current || (bool)show!.GetValue(current);
 internal static bool Hidden(WorldObject o) => Session.LockstepControllingClock && Flag!.IsInstanceOfType(o) && !Shown;

 internal static object? ForceShown() {
  if (!Session.LockstepControllingClock || Shown) return null;
  var current = settings!.GetValue(null);
  show!.SetValue(current, true);
  return current;
 }
 internal static void Restore(object? forced) { if (forced != null) show!.SetValue(forced, false); }
}

[ForMod(TheNewsSupport.PackageId)]
[HarmonyPatch]
static class TheNewsFlagTickPatch {
 static MethodInfo? Target => TheNewsFlags.Component == null ? null : AccessTools.DeclaredMethod(TheNewsFlags.Component, "TickWorldFlags");
 static bool Prepare() => Target != null && TheNewsFlags.Available;
 static MethodBase TargetMethod() => Target!;
 static void Prefix(out object? __state) => __state = TheNewsFlags.ForceShown();
 static void Finalizer(object? __state) => TheNewsFlags.Restore(__state);
}

/// <summary>The button's own refresh: in co-op the simulation alone keeps the objects.</summary>
[ForMod(TheNewsSupport.PackageId)]
[HarmonyPatch]
static class TheNewsFlagTogglePatch {
 static MethodInfo? Target => TheNewsFlags.Component == null ? null : AccessTools.DeclaredMethod(TheNewsFlags.Component, "OnIncidentOverlayToggled");
 static bool Prepare() => Target != null && TheNewsFlags.Available;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix() => !Session.LockstepControllingClock;
}

[ForMod(TheNewsSupport.PackageId)]
[HarmonyPatch]
static class TheNewsFlagRefreshPatch {
 static MethodInfo? Target => TheNewsFlags.Component == null ? null : AccessTools.DeclaredMethod(TheNewsFlags.Component, "RefreshWorldFlags");
 static bool Prepare() => Target != null && TheNewsFlags.Available;
 static MethodBase TargetMethod() => Target!;
 static void Prefix(object __instance) {
  if (!Session.LockstepControllingClock || ((ICollection)TheNewsFlags.Known!.GetValue(__instance)).Count > 0) return;
  foreach (var old in Find.WorldObjects.AllWorldObjects.Where(o => TheNewsFlags.Flag!.IsInstanceOfType(o)).ToList()) Find.WorldObjects.Remove(old);
 }
}

[ForMod(TheNewsSupport.PackageId)]
[HarmonyPatch(typeof(ExpandableWorldObjectsUtility), nameof(ExpandableWorldObjectsUtility.HiddenByRules))]
static class TheNewsFlagIconPatch {
 static bool Prepare() => TheNewsFlags.Available;
 static void Postfix(WorldObject wo, ref bool __result) { if (!__result && TheNewsFlags.Hidden(wo)) __result = true; }
}

[ForMod(TheNewsSupport.PackageId)]
[HarmonyPatch(typeof(WorldObject), nameof(WorldObject.Draw))]
static class TheNewsFlagDrawPatch {
 static bool Prepare() => TheNewsFlags.Available;
 static bool Prefix(WorldObject __instance) => !TheNewsFlags.Hidden(__instance);
}

/// <summary>Every question about a faction's capital looks at the world again and updates what is kept, and the map
/// asks while drawing. From the interface a found capital is only read; one not yet found is left for the simulation.</summary>
[ForMod(TheNewsSupport.PackageId)]
[HarmonyPatch]
static class TheNewsCapitalPatch {
 static readonly Type? component = AccessTools.TypeByName("TheNews.NewsWorldComponent");
 static MethodInfo? Target => component == null ? null : AccessTools.DeclaredMethod(component, "EnsureCapital");
 static readonly FieldInfo? resolved = Target == null ? null : AccessTools.Field(Target.GetParameters()[0].ParameterType, "CapitalResolved");
 static bool Prepare() => resolved != null;
 static MethodBase TargetMethod() => Target!;

 static bool Prefix(object? __0, out bool __state) {
  __state = false;
  if (__0 == null || !Session.LockstepControllingClock || Session.InSimulation) return true;
  if ((bool)resolved!.GetValue(__0)) return false;
  __state = true;
  return true;
 }
 static void Postfix(object? __0, bool __state) { if (__state) resolved!.SetValue(__0, false); }
}

/// <summary>A new leader's persona is built by whoever asks first, and a window would draw it with another random
/// stream than the simulation (and reset the faction's legitimacy on one computer). The interface reads what the
/// simulation has built; it rebuilds within a quarter of a second of the game running.</summary>
[ForMod(TheNewsSupport.PackageId)]
[HarmonyPatch]
static class TheNewsPersonaPatch {
 static readonly Type? component = AccessTools.TypeByName("TheNews.NewsWorldComponent");
 static MethodInfo? Target => component == null ? null : AccessTools.DeclaredMethod(component, "EnsurePersona");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix() => !Session.LockstepControllingClock || Session.InSimulation;
}

/// <summary>A faction's power score is computed when first asked and after news reset it, from the state of that
/// moment: a window computes it for itself and keeps nothing.</summary>
[ForMod(TheNewsSupport.PackageId)]
[HarmonyPatch]
static class TheNewsPowerScorePatch {
 static readonly Type? component = AccessTools.TypeByName("TheNews.NewsWorldComponent");
 static readonly FieldInfo? states = component == null ? null : AccessTools.Field(component, "_stateByFactionId");
 static readonly Type? state = states?.FieldType.GetGenericArguments().LastOrDefault();
 static readonly FieldInfo? score = state == null ? null : AccessTools.Field(state, "PowerScore");
 static readonly MethodInfo? compute = component == null ? null : AccessTools.DeclaredMethod(component, "ComputePowerScore");
 static MethodInfo? Target => component == null ? null : AccessTools.DeclaredMethod(component, "GetFactionPowerScore");
 static bool Prepare() => Target != null && score != null && compute != null;
 static MethodBase TargetMethod() => Target!;

 static bool Prefix(object __instance, Faction? __0, ref int __result) {
  if (!Session.LockstepControllingClock || Session.InSimulation || __0 == null || __0.IsPlayer || __0.defeated) return true;
  var known = states!.GetValue(__instance) is IDictionary all && all.Contains(__0.loadID) && all[__0.loadID] is { } entry ? (int)score!.GetValue(entry) : 0;
  __result = known > 0 ? known : (int)compute!.Invoke(__instance, new object[] { __0 });
  return false;
 }
}
}
