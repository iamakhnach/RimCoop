using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace RimCoop {
[ForMod(VaccinesEpidemiologyHistoryPatch.PackageId)]
[HarmonyPatch]
static class VaccinesEpidemiologyHistoryPatch {
 internal const string PackageId = "onofre150.me.vaccines";
 internal static readonly System.Type? WindowType = AccessTools.TypeByName("MedicalExpansionVaccines.MainTabWindow_Epidemiology");
 internal static bool Applied { get; private set; }
 static readonly MethodInfo? DrawDetails = WindowType == null ? null : AccessTools.DeclaredMethod(WindowType, "DrawCampaignDetails");
 static readonly MethodInfo? GetHistory = FindMethod("GameComponent_Epidemiology", "GetHistory");
 static readonly FieldInfo? Histories = GetHistory == null ? null : AccessTools.Field(GetHistory.DeclaringType, "histories");
 static readonly FieldInfo? CampaignName = GetHistory == null ? null : AccessTools.Field(GetHistory.ReturnType, "campaignDefName");

 static MethodInfo? FindMethod(string type, string method) {
  var owner = AccessTools.TypeByName("MedicalExpansionVaccines." + type);
  return owner == null ? null : AccessTools.DeclaredMethod(owner, method);
 }

 static bool Prepare() => DrawDetails != null && GetHistory != null &&
  typeof(IList).IsAssignableFrom(Histories?.FieldType) && CampaignName?.FieldType == typeof(string) &&
  GetHistory.ReturnType.GetConstructor(System.Type.EmptyTypes) != null;

 static MethodBase TargetMethod() => DrawDetails!;

 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
  var read = AccessTools.Method(typeof(VaccinesEpidemiologyHistoryPatch), nameof(ReadHistory))
   .MakeGenericMethod(GetHistory!.ReturnType);
  Applied = false;
  foreach (var instruction in instructions) {
   if (instruction.Calls(GetHistory)) {
    Applied = true;
    instruction.opcode = OpCodes.Call;
    instruction.operand = read;
   }
   yield return instruction;
  }
 }

 // The tab reads counters, but GetHistory creates a saved entry on the first read.
 // Only replace the tab's call. Simulation events still create and update the real history.
 static THistory ReadHistory<THistory>(GameComponent component, Def campaign) where THistory : class, new() {
  if (!Session.LockstepControllingClock)
   return (THistory)GetHistory!.Invoke(component, new object[] { campaign });

  foreach (var history in (IList)Histories!.GetValue(component))
   if (history is THistory entry && (string)CampaignName!.GetValue(entry) == campaign.defName)
    return entry;

  return new THistory();
 }
}

[ForMod(VaccinesEpidemiologyHistoryPatch.PackageId)]
[HarmonyPatch]
static class VaccinesEpidemiologyCampaignListPatch {
 static readonly MethodInfo? DrawList = VaccinesEpidemiologyHistoryPatch.WindowType is System.Type window
  ? AccessTools.DeclaredMethod(window, "DrawCampaignList") : null;

 static bool Prepare() => DrawList != null;
 static MethodBase TargetMethod() => DrawList!;

 // A profile may still remember the window as unsafe from before the fix. Its campaign list
 // only changes the local selection, so allow clicks there while retaining the window watcher.
 static void Prefix(out EventType? __state) =>
  __state = VaccinesEpidemiologyHistoryPatch.Applied ? ModWindowWatch.EnterView() : null;

 static void Finalizer(EventType? __state) {
  if (__state.HasValue) ModWindowWatch.ExitView(__state.Value);
 }
}
}
