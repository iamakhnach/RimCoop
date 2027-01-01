using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// Dubs Bad Hygiene. "Assign bed" on a fixture reads Shift inside the targeting callback, which every computer runs:
/// each answered from its own keyboard, and the list of beds differed. The key held by the player who picked the bed
/// travels with the command. The septic tank's "drain at" slider was opened by the replayed button, which builds one
/// button without the other selected tanks: only the first tank changed. The slider now stays on this computer and the
/// mod's own synchronized method is called for every selected tank. Without a co-op game both patches step aside.
/// </summary>
internal static class DubsBadHygieneSupport {
 internal const string PackageId = "Dubwise.DubsBadHygiene";
 static readonly Harmony harmony = new Harmony("stickeers.rimcoop.dubsbadhygiene");
 static readonly MethodInfo getKey = AccessTools.Method(typeof(Input), nameof(Input.GetKey), new[] { typeof(KeyCode) });

 static Type Named(string name) => AccessTools.TypeByName("DubsBadHygiene." + name) ?? throw new MissingMemberException("DubsBadHygiene." + name);
 static HarmonyMethod Own(string name) => new HarmonyMethod(typeof(DubsBadHygieneSupport), name);

 static void Try(string name, Action register) {
  try { register(); }
  catch (Exception e) { Log.Warning("[RimCoop] Dubs Bad Hygiene " + name + ": not synchronized, using it will desynchronize the game: " + e); }
 }

 internal static void Register() {
  Try("assign bed", ShiftInFixtureButtons);
  Try("septic tank drain level", DrainLevelButton);
 }

 static void ShiftInFixtureButtons() {
  var fixture = Named("Building_AssignableFixture");
  // The callback is a lambda: it sits in the class itself or in a class the compiler nested in it.
  var readers = new[] { fixture }.Concat(fixture.GetNestedTypes(AccessTools.all))
   .SelectMany(t => AccessTools.GetDeclaredMethods(t))
   .Where(m => !m.IsGenericMethodDefinition && IlCalls.Of(m).Contains(getKey)).ToList();
  if (readers.Count == 0) throw new MissingMethodException(fixture.FullName, "a method that reads Shift");
  foreach (var method in readers) harmony.Patch(method, transpiler: Own(nameof(KeyTranspiler)));
 }

 static IEnumerable<CodeInstruction> KeyTranspiler(IEnumerable<CodeInstruction> instructions) {
  foreach (var i in instructions) {
   if (i.Calls(getKey)) { i.opcode = OpCodes.Call; i.operand = AccessTools.Method(typeof(DubsBadHygieneSupport), nameof(Held)); }
   yield return i;
  }
 }

 static bool Held(KeyCode key) {
  int bit = key == KeyCode.LeftShift || key == KeyCode.RightShift ? 1 : key == KeyCode.LeftControl || key == KeyCode.RightControl ? 2 : 0;
  return (bit == 0 ? null : ModSupport.HeldOverride(bit)) ?? Input.GetKey(key);
 }

 // ---- "drain at": one slider for every selected septic tank ------------------

 static FieldInfo tank = null!, others = null!;
 static MethodInfo setLevel = null!;
 static readonly AccessTools.FieldRef<Dialog_Slider, Action<int>> confirm = AccessTools.FieldRefAccess<Dialog_Slider, Action<int>>("confirmAction");

 static void DrainLevelButton() {
  var button = Named("Command_SetTargetDrainLevel");
  var comp = Named("CompSepticTank");
  tank = AccessTools.Field(button, "refuelable") ?? throw new MissingFieldException(button.FullName, "refuelable");
  others = AccessTools.Field(button, "refuelables") ?? throw new MissingFieldException(button.FullName, "refuelables");
  setLevel = AccessTools.Method(comp, "SetPcntToEmpty") ?? throw new MissingMethodException(comp.FullName, "SetPcntToEmpty");
  harmony.Patch(AccessTools.Method(button, "ProcessInput") ?? throw new MissingMethodException(button.FullName, "ProcessInput"), postfix: Own(nameof(DrainLevelPostfix)));
  SharedCalls.OwnButtons.Add(button);
 }

 static void DrainLevelPostfix(Command __instance) {
  if (!SharedCalls.Capturing || !(Find.WindowStack.Windows.LastOrDefault(w => w is Dialog_Slider) is Dialog_Slider slider)) return;
  var comps = new List<object?> { tank.GetValue(__instance) };
  if (others.GetValue(__instance) is System.Collections.IEnumerable group) comps.AddRange(group.Cast<object>());
  var targets = comps.Where(c => c != null).Distinct().ToList();
  // SetPcntToEmpty is the mod's own [SyncMethod]: calling it here sends it to everyone.
  confirm(slider) = level => { foreach (var target in targets) setLevel.Invoke(target, new object[] { level / 100f }); };
 }
}
}
