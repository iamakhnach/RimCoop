using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Serialization;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// NewRatkin: the buttons of the window that takes settlers from a wandering caravan change their faction straight from
/// the window, on the computer of the player who clicked. They are sent, and every computer takes the same settlers.
/// The prayer service button is an ability button that does all its work itself, without casting the ability, so
/// RimCoop's ability sync never sees it: the press is sent and run on every computer.
/// </summary>
internal static class RatkinSupport {
 internal const string PackageId = "Solaris.RatkinRaceMod";

 static readonly Type? Window = AccessTools.TypeByName("NewRatkin.Dialog_CaravanSettlers");
 internal static MethodInfo? One => Window == null ? null : AccessTools.DeclaredMethod(Window, "AcceptPawn");
 internal static MethodInfo? All => Window == null ? null : AccessTools.DeclaredMethod(Window, "AcceptAllSettlers");

 internal static void Register() {
  RegisterPrayer();
  if (One == null || All == null) { Log.Warning("[RimCoop] NewRatkin has changed: taking settlers from a caravan is not synchronized."); return; }
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(RatkinSupport), nameof(SendOne)));
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(RatkinSupport), nameof(SendAll)));
 }

 internal static readonly Type? Prayer = AccessTools.TypeByName("NewRatkin.Command_AbilityPrayService");
 internal static bool PrayerReady;

 internal static void RegisterPrayer() {
  if (Prayer == null) { Log.Warning("[RimCoop] NewRatkin has changed: the prayer service button is not synchronized."); return; }
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(RatkinSupport), nameof(Pray)));
  PrayerReady = true;
 }

 internal static void Pray(Pawn pawn, AbilityDef def) {
  var ability = pawn?.abilities?.GetAbility(def);
  if (ability == null || !pawn!.Spawned) return;
  ((Command)Activator.CreateInstance(Prayer!, ability, pawn)!).ProcessInput(null);
 }

 // The two methods use nothing of the window itself. A settler another player has already taken is left alone.
 static object Bare => FormatterServices.GetUninitializedObject(Window!);
 internal static void SendOne(Pawn pawn) {
  if (pawn != null && pawn.Faction != Faction.OfPlayer) One!.Invoke(Bare, new object[] { pawn });
 }
 internal static void SendAll(List<Pawn> pawns) {
  if (pawns == null) return;
  pawns.RemoveAll(p => p == null || p.Faction == Faction.OfPlayer);
  if (pawns.Count > 0) All!.Invoke(Bare, new object[] { pawns });
 }
}

[ForMod(RatkinSupport.PackageId)]
[HarmonyPatch]
static class RatkinSettlerPatch {
 static bool Prepare() => RatkinSupport.One != null;
 static MethodBase TargetMethod() => RatkinSupport.One!;
 static bool Prefix(Pawn __0) {
  if (!MpApi.MpBridge.Capturing) return true;
  RatkinSupport.SendOne(__0); return false;
 }
}

[ForMod(RatkinSupport.PackageId)]
[HarmonyPatch]
static class RatkinSettlersPatch {
 static bool Prepare() => RatkinSupport.All != null;
 static MethodBase TargetMethod() => RatkinSupport.All!;
 static bool Prefix(List<Pawn> __0) {
  if (!MpApi.MpBridge.Capturing) return true;
  RatkinSupport.SendAll(__0); return false;
 }
}

[ForMod(RatkinSupport.PackageId)]
[HarmonyPatch]
static class RatkinPrayerPatch {
 static MethodBase? Target => RatkinSupport.Prayer == null ? null : AccessTools.DeclaredMethod(RatkinSupport.Prayer, "ProcessInput");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix(Ability ___ability) {
  if (!Session.LockstepActive || Session.InSimulation || !RatkinSupport.PrayerReady) return true;
  RatkinSupport.Pray(___ability.pawn, ___ability.def);
  return false;
 }
}
}
