using System;
using System.Reflection;
using HarmonyLib;
using RimCoop.Core;
using Verse;

namespace RimCoop {
/// <summary>
/// Replace Stuff's "blueprints over rock" button in the lower right corner flips a static switch that placing
/// blueprints reads during the game, and the mod saves it with the game. In co-op the switch is the game's, not a
/// player's: a click is sent as rs.rock and changes it on every computer.
/// </summary>
internal static class ReplaceStuffSupport {
 internal const string PackageId = "Memegoddess.ReplaceStuff";
 const string Kind = "rs.rock";

 static readonly Type? toggle = AccessTools.TypeByName("Replace_Stuff.OverMineable.PlaySettings_BlueprintOverRockToggle");
 static readonly FieldInfo? value = toggle == null ? null : AccessTools.Field(toggle, "blueprintOverRock");
 internal static MethodInfo? AddButton => toggle == null || value == null ? null : AccessTools.Method(toggle, "AddButton");

 internal static void Register() {
  if (AddButton != null) ModSupport.Register(Kind, c => { value!.SetValue(null, c.Option == "1"); return null; });
 }

 internal static void Before(out bool __state) => __state = (bool)value!.GetValue(null);

 internal static void After(bool before) {
  var now = (bool)value!.GetValue(null);
  if (now == before || !MpApi.MpBridge.Capturing) return;
  value.SetValue(null, before);
  ModSupport.Submit(Kind, null, now ? "1" : "0");
 }
}

[ForMod(ReplaceStuffSupport.PackageId)]
[HarmonyPatch]
static class ReplaceStuffRockTogglePatch {
 static bool Prepare() => ReplaceStuffSupport.AddButton != null;
 static MethodBase TargetMethod() => ReplaceStuffSupport.AddButton!;
 static void Prefix(out bool __state) => ReplaceStuffSupport.Before(out __state);
 static void Postfix(bool __state) => ReplaceStuffSupport.After(__state);
}
}
