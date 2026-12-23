using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>Four mods added on 23 December: their player actions become commands, their private caches stay with the simulation.</summary>
internal static class NewModsSupport {
 internal const string Achievements = "vanillaexpanded.achievements", FieldTents = "lordfelix.FieldTents",
  MoveTogether = "sk.movetogether", Conversion = "BlackPhoenix.ConversionOverhaul";
 const string RewardKind = "vae-reward", TentKind = "fieldtent-copy", GroupKind = "movetogether-group";

 /// <summary>A click or key of this player, not the shared simulation.</summary>
 internal static bool Pressed => Session.LockstepInputActive && !Session.InSimulation;

 static Map? MapOf(Intent c) => Find.Maps.FirstOrDefault(m => m.uniqueID.ToString() == c.Map);

 internal static void Register() {
  ModSupport.Register(RewardKind, ApplyReward);
  ModSupport.Register(TentKind, ApplyTent);
  ModSupport.Register(GroupKind, ApplyGroup);
 }

 // ---- Vanilla Achievements Expanded: a reward bought for points ----

 static readonly Type? rewardType = AccessTools.TypeByName("AchievementsExpanded.AchievementReward");

 internal static void SendReward(Def reward) => ModSupport.Submit(RewardKind, Find.CurrentMap, reward.defName);

 static string? ApplyReward(Intent c) {
  var map = MapOf(c);
  if (rewardType == null || map == null) return "The reward cannot be given here";
  if (GenDefDatabase.GetDefSilentFail(rewardType, c.Option, false) is not Def reward) return "Unknown reward";
  // The reward picks its map by Find.CurrentMap: the buyer's, on every computer.
  return MapContext.Run(map, () => {
   if (!(bool)AccessTools.Method(rewardType, "PurchaseReward").Invoke(reward, null)) return "Not enough achievement points";
   if (!(bool)AccessTools.Method(reward.GetType(), "TryExecuteEvent").Invoke(reward, null)) {
    AccessTools.Method(rewardType, "RefundPoints").Invoke(reward, null);
    return "The reward could not be given now";
   }
   return (string?)null;
  });
 }

 // ---- Field Tents: "copy with contents" places a whole layout with its own designator ----

 internal static readonly Type? Layout = AccessTools.TypeByName("FieldTents.TentCopyLayout");
 /// <summary>The tent each captured layout was copied from: the command names it, every computer captures it again.</summary>
 internal static readonly ConditionalWeakTable<object, Thing> Sources = new ConditionalWeakTable<object, Thing>();

 internal static void SendTent(Designator_Build designator, IntVec3 cell) {
  var layout = AccessTools.Field(designator.GetType(), "layout")?.GetValue(designator);
  if (layout == null || !Sources.TryGetValue(layout, out var tent) || tent.Destroyed) return;
  var rot = (Rot4)AccessTools.Field(typeof(Designator_Place), "placingRot").GetValue(designator);
  ModSupport.Submit(TentKind, tent.Map, rot.AsInt.ToString(), target: tent.thingIDNumber, stuff: cell.x + ":" + cell.z);
 }

 static string? ApplyTent(Intent c) {
  var at = c.Stuff.Split(':');
  if (Layout == null || at.Length != 2 || !int.TryParse(at[0], out int x) || !int.TryParse(at[1], out int z) || !int.TryParse(c.Option, out int rot)) return "Invalid command";
  if (EditAddress.FindThing(c.Target) is not { Spawned: true } tent) return "The tent is no longer there";
  return MapContext.Run(tent.Map, () => {
   var capture = new object?[] { tent, null, null };
   if (!(bool)AccessTools.Method(Layout, "TryCapture").Invoke(null, capture)) return (string?)capture[2];
   var place = new object?[] { tent.Map, new IntVec3(x, 0, z), new Rot4(rot), null };
   return (bool)AccessTools.Method(Layout, "Place").Invoke(capture[1], place) ? null : (string?)place[3];
  });
 }

 // ---- Move Together: pawns ordered together keep one pace ----

 internal static void SendGroup(List<Pawn> pawns, List<IntVec3> dests) {
  if (pawns.Count < 2 || pawns.Count != dests.Count) return;
  ModSupport.Submit(GroupKind, pawns[0].Map, string.Join(";", pawns.Select((p, i) => p.thingIDNumber + ":" + dests[i].x + ":" + dests[i].z)));
 }

 static string? ApplyGroup(Intent c) {
  var component = Current.Game?.components.FirstOrDefault(g => g.GetType().FullName == "Move_Together.MoveTogetherGameComponent");
  if (component == null) return "Move Together is not running here";
  var pawns = new List<Pawn>(); var dests = new List<IntVec3>();
  foreach (var part in c.Option.Split(';')) {
   var v = part.Split(':');
   if (v.Length != 3 || !int.TryParse(v[0], out int id) || !int.TryParse(v[1], out int x) || !int.TryParse(v[2], out int z)) return "Invalid command";
   if (EditAddress.FindThing(id) is Pawn pawn) { pawns.Add(pawn); dests.Add(new IntVec3(x, 0, z)); }
  }
  AccessTools.Method(component.GetType(), "RegisterOrder").Invoke(component, new object[] { pawns, dests });
  return null;
 }
}

[ForMod(NewModsSupport.Achievements)]
[HarmonyPatch]
static class AchievementRewardPatch {
 static MethodBase? Target => InterfaceCache.Method("AchievementsExpanded.AchievementReward", "PurchaseReward");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 // False: the window neither runs the event nor closes; the command does the first on every computer.
 static bool Prefix(Def __instance, ref bool __result) {
  if (!NewModsSupport.Pressed) return true;
  NewModsSupport.SendReward(__instance);
  return __result = false;
 }
}

[ForMod(NewModsSupport.FieldTents)]
[HarmonyPatch]
static class FieldTentCapturePatch {
 static MethodBase? Target => InterfaceCache.Method("FieldTents.TentCopyLayout", "TryCapture");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static void Postfix(object[] __args, bool __result) {
  if (__result && __args[1] is object layout && __args[0] is Thing tent) { NewModsSupport.Sources.Remove(layout); NewModsSupport.Sources.Add(layout, tent); }
 }
}

[ForMod(NewModsSupport.FieldTents)]
[HarmonyPatch]
static class FieldTentPlacePatch {
 static MethodBase? Target => InterfaceCache.Method("FieldTents.Designator_TentCopyContents", "DesignateSingleCell");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix(Designator_Build __instance, IntVec3 __0) {
  if (!NewModsSupport.Pressed) return true;
  NewModsSupport.SendTent(__instance, __0);
  return false;
 }
}

[ForMod(NewModsSupport.MoveTogether)]
[HarmonyPatch]
static class MoveTogetherOrderPatch {
 static MethodBase? Target => InterfaceCache.Method("Move_Together.MoveTogetherGameComponent", "RegisterOrder");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 // Runs right after the clicking player's move orders were sent, so the command arrives after them.
 static bool Prefix(List<Pawn> __0, List<IntVec3> __1) {
  if (!NewModsSupport.Pressed) return true;
  NewModsSupport.SendGroup(__0, __1);
  return false;
 }
}

/// <summary>Move Together: saving regrouped the pawns, and each computer saves at its own moment.</summary>
[ForMod(NewModsSupport.MoveTogether)]
[HarmonyPatch]
static class MoveTogetherSavePatch {
 static MethodBase? Target => InterfaceCache.Method("Move_Together.MoveTogetherGameComponent", "Reconcile");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix() => !(Session.LockstepControllingClock && Scribe.mode == LoadSaveMode.Saving);
}

/// <summary>Move Together: its countdown and remembered links are not saved, so a player who loaded the game differs.
/// In co-op it regroups on fixed ticks and without the memory.</summary>
[ForMod(NewModsSupport.MoveTogether)]
[HarmonyPatch]
static class MoveTogetherTickPatch {
 static MethodBase? Target => InterfaceCache.Method("Move_Together.MoveTogetherGameComponent", "GameComponentTick");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix(GameComponent __instance) {
  if (!Session.LockstepControllingClock) return true;
  if (Find.TickManager.TicksGame % 30 == 0) {
   (AccessTools.Field(__instance.GetType(), "linksPrev").GetValue(null) as HashSet<long>)?.Clear();
   AccessTools.Method(__instance.GetType(), "Reconcile").Invoke(__instance, null);
  }
  return false;
 }
}

/// <summary>Conversion Overhaul: temple status kept for 250 ticks and filled by tooltips too. A look from the
/// interface works it out on the side and leaves the simulation's entry as it was.</summary>
[ForMod(NewModsSupport.Conversion)]
[HarmonyPatch]
static class ConversionTempleCachePatch {
 static MethodBase? Target => InterfaceCache.Method("BlackPhoenix.ConversionOverhaul.ConversionModifiers", "GetTempleStatus");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static IDictionary Caches => (IDictionary)AccessTools.Field(AccessTools.TypeByName("BlackPhoenix.ConversionOverhaul.ConversionModifiers"), "mapCaches").GetValue(null);
 static void Prefix(Map __1, out (int map, object? kept)? __state) {
  __state = null;
  if (__1 == null || !Session.LockstepActive || Session.InSimulation) return;
  __state = (__1.uniqueID, Caches[__1.uniqueID]);
  Caches.Remove(__1.uniqueID);
 }
 static void Finalizer((int map, object? kept)? __state) {
  if (__state is not { } s) return;
  if (s.kept != null) Caches[s.map] = s.kept; else Caches.Remove(s.map);
 }
}

/// <summary>Conversion Overhaul: the follower count is refreshed by the simulation only.</summary>
[ForMod(NewModsSupport.Conversion)]
[HarmonyPatch]
static class ConversionFollowersPatch {
 static MethodBase? Target => InterfaceCache.Method("BlackPhoenix.ConversionOverhaul.ConversionModifiers", "RefreshFollowers");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix() => !Session.LockstepActive || Session.InSimulation;
}

/// <summary>Conversion Overhaul asks each player whether to turn prisoner conversion off and writes the answer into
/// that player's own settings in the middle of the game. In co-op the question waits for single player; the
/// setting is changed in the mod's options, which are compared when joining.</summary>
[ForMod(NewModsSupport.Conversion)]
[HarmonyPatch]
static class ConversionPromptPatch {
 static MethodBase? Target => InterfaceCache.Method("BlackPhoenix.ConversionOverhaul.PrisonerConversionPrompt", "TryShow");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix() => !Session.LockstepControllingClock;
}
}
