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
/// Romance On The Rim: the diplomatic marriage proposal is answered in a window that one player opens from the
/// letter, and "accept" / "reject" change the colony right there. The answer (the letter and the chosen colonist)
/// is sent, and every computer gives it at the same tick; the first answer closes the window for everyone.
/// </summary>
internal static class RomanceOnTheRimSupport {
 internal const string PackageId = "telardo.RomanceOnTheRim";

 static Type? Dialog => AccessTools.TypeByName("RomanceOnTheRim.Dialog_DiplomaticMarriage");
 internal static MethodInfo? Buttons => AccessTools.Method("RomanceOnTheRim.Dialog_DiplomaticMarriage:AddRejectAndAcceptButtons");
 static readonly MethodInfo? buttonText = AccessTools.Method(typeof(Widgets), nameof(Widgets.ButtonText),
  new[] { typeof(Rect), typeof(string), typeof(bool), typeof(bool), typeof(bool), typeof(TextAnchor?) });

 internal static bool Usable => Buttons != null && buttonText != null && PatchProcessor.ReadMethodBody(Buttons).Count(i => Equals(i.Value, buttonText)) == 2;

 internal static void Register() {
  if (!Usable) { Log.Warning("[RimCoop] Romance On The Rim has changed: the answer to a diplomatic marriage is not synchronized and will desynchronize the game."); return; }
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(RomanceOnTheRimSupport), nameof(Answer)));
  Log.Message("[RimCoop] Co-op support for Romance On The Rim enabled.");
 }

 // The mod draws "reject" first, "accept" second.
 internal static IEnumerable<CodeInstruction> Filter(IEnumerable<CodeInstruction> instructions) {
  int n = 0;
  foreach (var i in instructions) {
   yield return i;
   if (!i.Calls(buttonText)) continue;
   yield return new CodeInstruction(OpCodes.Ldarg_0);
   yield return new CodeInstruction(n++ == 0 ? OpCodes.Ldc_I4_0 : OpCodes.Ldc_I4_1);
   yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(RomanceOnTheRimSupport), nameof(Clicked)));
  }
 }

 static bool Clicked(bool clicked, Window window, bool accept) {
  if (!clicked || !MpApi.MpBridge.Capturing) return clicked;
  var letter = (Letter)AccessTools.Field(window.GetType(), "letter").GetValue(window)!;
  var chosen = accept ? (Pawn?)AccessTools.Field(window.GetType(), "betrothed").GetValue(window) : null;
  window.Close();
  Answer(letter, chosen);
  return false;
 }

 /// <summary>A null colonist is "reject".</summary>
 static void Answer(Letter letter, Pawn? betrothed) {
  var type = Dialog!;
  if (!Find.LetterStack.LettersListForReading.Contains(letter)) return;   // already answered
  object? Of(string name) => AccessTools.Field(letter.GetType(), name).GetValue(letter);
  if (betrothed == null) {
   Find.LetterStack.RemoveLetter(letter);
   Find.SignalManager.SendSignal(new Signal((string)Of("rejectSignal")!, false));
  } else {
   var dialog = Activator.CreateInstance(type, letter, Of("quest"), Of("suitor"), Of("acceptSignal"), Of("rejectSignal"), Of("isAway"), Of("playerForced"))!;
   AccessTools.Field(type, "betrothed").SetValue(dialog, betrothed);
   // For a marriage away from home the mod opens the quest tab: only for the player who answered.
   var tab = Find.MainTabsRoot.OpenTab;
   AccessTools.Method(type, "FinalizeBetrothedSelection").Invoke(dialog, null);
   if (ModSupport.Quiet && Find.MainTabsRoot.OpenTab != tab) {
    if (tab == null) Find.MainTabsRoot.EscapeCurrentTab(false); else Find.MainTabsRoot.SetCurrentTab(tab, false);
   }
   Find.LetterStack.RemoveLetter(letter);
  }
  foreach (var open in Find.WindowStack.Windows.Where(w => w.GetType() == type && ReferenceEquals(AccessTools.Field(type, "letter").GetValue(w), letter)).ToList()) open.Close(false);
 }
}

[ForMod(RomanceOnTheRimSupport.PackageId)]
[HarmonyPatch]
static class RomanceMarriageButtonsPatch {
 static bool Prepare() => RomanceOnTheRimSupport.Usable;
 static MethodBase TargetMethod() => RomanceOnTheRimSupport.Buttons!;
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) => RomanceOnTheRimSupport.Filter(instructions);
}
}
