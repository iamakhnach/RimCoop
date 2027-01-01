using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>
/// Rimefeller's well place workers remember the oil field of the last cell they were asked about, keyed by the cell
/// alone. The ghost under one player's mouse left that memory filled, and the check of a placed well then answered
/// from it, possibly with a field of another map: the blueprint appeared on some computers only. In co-op the field
/// is looked up again every time.
/// </summary>
[ForMod(RimefellerWellFix.PackageId)]
[HarmonyPatch]
static class RimefellerWellFix {
 internal const string PackageId = "dubwise.rimefeller";

 static readonly string[] Workers = { "Rimefeller.PlaceWorker_WellHead", "Rimefeller.PlaceWorker_DeepWellHead" };

 static bool Prepare() => AccessTools.TypeByName(Workers[0]) != null;

 static IEnumerable<MethodBase> TargetMethods() {
  foreach (var name in Workers)
   if (AccessTools.TypeByName(name) is Type type && AccessTools.Field(type, "slunter") != null)
    yield return AccessTools.DeclaredMethod(type, "AllowsPlacing");
 }

 static void Prefix(PlaceWorker __instance) {
  if (Session.LockstepControllingClock) AccessTools.Field(__instance.GetType(), "slunter").SetValue(__instance, IntVec3.Invalid);
 }
}
}
