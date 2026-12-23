using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// Dubs Mint Menus.
///  - Its research window sets the current project by writing the field itself and keeps the queue in static
///    lists, so RimCoop's research command never sees it. The mod declares those methods synchronized, but
///    through classes of the real Multiplayer mod that are not here: they are synchronized from this side.
///  - The "Off" button of the power window writes each switch directly, on the map the player looks at.
/// </summary>
internal static class DubsMintMenusSupport {
 internal const string PackageId = "dubwise.dubsmintmenus";

 static Type? Window => AccessTools.TypeByName("DubsMintMenus.MainTabWindow_MintResearch");
 static readonly string[] QueueMethods = { "SetTargetProject", "OrderQueue", "PushToQueue", "InsertQueue", "RemoveFromQueue", "NullOff", "RollQueue" };
 static MethodInfo? nullOff;
 static readonly FieldInfo? currentProj = AccessTools.Field(typeof(ResearchManager), "currentProj");
 static readonly FieldInfo? wantSwitchOn = AccessTools.Field(typeof(CompFlickable), "wantSwitchOn");

 internal static void Register() {
  var window = Window;
  var box = window == null ? null : AccessTools.Inner(window, "MysterBox");
  var methods = box == null ? new List<MethodInfo>() : QueueMethods.Select(n => AccessTools.DeclaredMethod(box, n)).Where(m => m != null).ToList();
  if (methods.Count != QueueMethods.Length) Log.Warning("[RimCoop] Dubs Mint Menus has changed: its research queue is not synchronized and will desynchronize the game.");
  else {
   foreach (var m in methods) MpApi.MpBridge.SyncMethod(m);
   nullOff = methods.Single(m => m.Name == "NullOff");
  }
  if (PowerOffButton != null && wantSwitchOn != null) MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(DubsMintMenusSupport), nameof(PowerOff)));
  DubsMintMenusScreens.Register();
  Log.Message("[RimCoop] Co-op support for Dubs Mint Menus enabled.");
 }

 internal static MethodInfo? PowerOffButton => AccessTools.Method("DubsMintMenus.Dialog_PowerManager:SwitchOffAllOf");

 internal static void PowerOff(Map map, ThingDef def) {
  foreach (var thing in map.listerThings.ThingsOfDef(def).ToList()) {
   var flick = thing.TryGetComp<CompFlickable>();
   if (flick == null || !flick.SwitchIsOn) continue;
   wantSwitchOn!.SetValue(flick, false);
   FlickUtility.UpdateFlickDesignation(thing);
  }
 }

 // ---- the research window's own writes (the close button of a queued project) ----

 internal static IEnumerable<MethodBase> WindowWriters() {
  var window = Window;
  if (window == null || currentProj == null) yield break;
  foreach (var m in window.GetMethods(AccessTools.allDeclared))
   if (m.GetMethodBody() != null && PatchProcessor.ReadMethodBody(m).Any(i => i.Key == OpCodes.Stfld && Equals(i.Value, currentProj))) yield return m;
 }

 internal static IEnumerable<CodeInstruction> Redirect(IEnumerable<CodeInstruction> instructions) {
  foreach (var i in instructions) {
   if (i.opcode == OpCodes.Stfld && Equals(i.operand, currentProj)) { i.opcode = OpCodes.Call; i.operand = AccessTools.Method(typeof(DubsMintMenusSupport), nameof(WriteCurrent)); }
   else if (i.opcode == OpCodes.Stsfld && i.operand is FieldInfo f && f.Name == "TargetProject") { i.opcode = OpCodes.Call; i.operand = AccessTools.Method(typeof(DubsMintMenusSupport), nameof(WriteTarget)); }
   yield return i;
  }
 }

 // The window only ever clears the two fields there: one synchronized NullOff clears both for everyone.
 static void WriteCurrent(ResearchManager manager, ResearchProjectDef? project) {
  if (nullOff != null && project == null && MpApi.MpBridge.Capturing) nullOff.Invoke(null, null);
  else currentProj!.SetValue(manager, project);
 }

 static void WriteTarget(ResearchProjectDef? project) {
  if (nullOff != null && project == null && MpApi.MpBridge.Capturing) return;
  AccessTools.Field("DubsMintMenus.HarmonyPatches+Patch_FinishProject:TargetProject")?.SetValue(null, project);
 }
}

[ForMod(DubsMintMenusSupport.PackageId)]
[HarmonyPatch]
static class DubsMintResearchWritesPatch {
 static bool Prepare() => DubsMintMenusSupport.WindowWriters().Any();
 static IEnumerable<MethodBase> TargetMethods() => DubsMintMenusSupport.WindowWriters();
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) => DubsMintMenusSupport.Redirect(instructions);
}

[ForMod(DubsMintMenusSupport.PackageId)]
[HarmonyPatch]
static class DubsMintPowerOffPatch {
 static bool Prepare() => DubsMintMenusSupport.PowerOffButton != null;
 static MethodBase TargetMethod() => DubsMintMenusSupport.PowerOffButton!;
 static bool Prefix(ThingDef __0) {
  if (!MpApi.MpBridge.Capturing || Find.CurrentMap == null) return true;
  DubsMintMenusSupport.PowerOff(Find.CurrentMap, __0);
  return false;
 }
}
}
