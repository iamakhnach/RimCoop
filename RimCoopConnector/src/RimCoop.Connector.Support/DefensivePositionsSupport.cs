using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>
/// Defensive Positions. Its own Multiplayer API layer refuses to start ("MP API version mismatch"), so nothing is
/// registered by the mod. Its buttons read Shift, Ctrl and Alt of the player who presses them, therefore the press stays
/// on that computer: the drafting it ends in is an ordinary order, and saving or clearing a position, a squad and the
/// four-slot mode are sent from here.
/// </summary>
internal static class DefensivePositionsSupport {
 internal const string PackageId = "UnlimitedHugs.DefensivePositions";

 static readonly Type? Handler = AccessTools.TypeByName("DefensivePositions.PawnSavedPositionHandler");
 static readonly Type? Squads = AccessTools.TypeByName("DefensivePositions.PawnSquadHandler");
 static readonly Type? Manager = AccessTools.TypeByName("DefensivePositions.DefensivePositionsManager");
 static MethodInfo? Of(Type? type, string name) => type == null ? null : AccessTools.DeclaredMethod(type, name);
 internal static MethodInfo? Save => Of(Handler, "SetDefensivePosition");
 internal static MethodInfo? Discard => Of(Handler, "DiscardSavedPosition");
 internal static MethodInfo? Assign => Of(Squads, "ReassignSquadMembers");
 internal static MethodInfo? ClearSquad => Of(Squads, "ClearSquad");
 internal static MethodInfo? Mode => Of(Manager, "ToggleAdvancedMode");

 internal static void Register() {
  if (Save == null || Discard == null || Assign == null || ClearSquad == null || Mode == null) {
   Log.Warning("[RimCoop] Defensive Positions has changed: saved positions and squads are not synchronized."); return;
  }
  foreach (var name in new[] { "DefensivePositions.Gizmo_DefensivePositionButton", "DefensivePositions.Gizmo_QuadButtonPanel" })
   if (AccessTools.TypeByName(name) is Type button) GizmoInput.LocalOnly.Add(button);
  foreach (var name in new[] { nameof(SendSave), nameof(SendDiscard), nameof(SendAssign), nameof(SendClear), nameof(SendMode) })
   MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(DefensivePositionsSupport), name));
 }

 static object? Instance => AccessTools.Property(Manager, "Instance")?.GetValue(null);
 static object? HandlerOf(Pawn pawn) => Instance is { } manager ? AccessTools.Method(Manager, "GetHandlerForPawn").Invoke(manager, new object[] { pawn }) : null;
 static object? SquadHandler => Instance is { } manager ? AccessTools.Field(Manager, "squadHandler").GetValue(manager) : null;
 internal static Pawn? OwnerOf(object handler) => AccessTools.Property(handler.GetType(), "Owner")?.GetValue(handler) as Pawn;

 internal static void SendSave(Pawn pawn, int slot) { if (pawn is { Spawned: true } && HandlerOf(pawn) is { } h) Save!.Invoke(h, new object[] { slot }); }
 internal static void SendDiscard(Pawn pawn, int slot) { if (pawn is { Spawned: true } && HandlerOf(pawn) is { } h) Discard!.Invoke(h, new object[] { slot }); }
 internal static void SendAssign(int squad, List<Thing> members) { if (members != null && SquadHandler is { } h) { members.RemoveAll(t => t == null); Assign!.Invoke(h, new object[] { squad, members }); } }
 internal static void SendClear(int squad) { if (SquadHandler is { } h) ClearSquad!.Invoke(h, new object[] { squad }); }
 internal static void SendMode(bool advanced) { if (Instance is { } manager) Mode!.Invoke(manager, new object[] { advanced }); }
}

[ForMod(DefensivePositionsSupport.PackageId)]
[HarmonyPatch]
static class DefensiveSavePatch {
 static bool Prepare() => DefensivePositionsSupport.Save != null;
 static MethodBase TargetMethod() => DefensivePositionsSupport.Save!;
 static bool Prefix(object __instance, int __0) {
  if (!MpApi.MpBridge.Capturing || DefensivePositionsSupport.OwnerOf(__instance) is not { } pawn) return true;
  DefensivePositionsSupport.SendSave(pawn, __0); return false;
 }
}

[ForMod(DefensivePositionsSupport.PackageId)]
[HarmonyPatch]
static class DefensiveDiscardPatch {
 static bool Prepare() => DefensivePositionsSupport.Discard != null;
 static MethodBase TargetMethod() => DefensivePositionsSupport.Discard!;
 static bool Prefix(object __instance, int __0) {
  if (!MpApi.MpBridge.Capturing || DefensivePositionsSupport.OwnerOf(__instance) is not { } pawn) return true;
  DefensivePositionsSupport.SendDiscard(pawn, __0); return false;
 }
}

[ForMod(DefensivePositionsSupport.PackageId)]
[HarmonyPatch]
static class DefensiveAssignPatch {
 static bool Prepare() => DefensivePositionsSupport.Assign != null;
 static MethodBase TargetMethod() => DefensivePositionsSupport.Assign!;
 static bool Prefix(int __0, List<Thing> __1) {
  if (!MpApi.MpBridge.Capturing) return true;
  DefensivePositionsSupport.SendAssign(__0, __1); return false;
 }
}

[ForMod(DefensivePositionsSupport.PackageId)]
[HarmonyPatch]
static class DefensiveClearPatch {
 static bool Prepare() => DefensivePositionsSupport.ClearSquad != null;
 static MethodBase TargetMethod() => DefensivePositionsSupport.ClearSquad!;
 static bool Prefix(int __0) {
  if (!MpApi.MpBridge.Capturing) return true;
  DefensivePositionsSupport.SendClear(__0); return false;
 }
}

[ForMod(DefensivePositionsSupport.PackageId)]
[HarmonyPatch]
static class DefensiveModePatch {
 static bool Prepare() => DefensivePositionsSupport.Mode != null;
 static MethodBase TargetMethod() => DefensivePositionsSupport.Mode!;
 static bool Prefix(bool __0) {
  if (!MpApi.MpBridge.Capturing) return true;
  DefensivePositionsSupport.SendMode(__0); return false;
 }
}
}
