#if RIMCOOP_QA
using System;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>
/// QA: a window the OS hides (covered by other windows, minimized, on another Space) stops repainting, and the
/// game then never runs a queued synchronous long event (a save, a load, the checkpoint for a joining player):
/// the event waits until its loading screen has been drawn once. The run hangs on the host or the guest with
/// "repaints=0" in the ONGUI lines. While nothing is being repainted this patch tells the game that the screen
/// has been shown, so the event runs from Update as it would with a visible window. Visible windows are untouched.
/// </summary>
[HarmonyPatch(typeof(LongEventHandler), "UpdateCurrentSynchronousEvent")]
static class QaHiddenWindowLongEvents {
 static readonly FieldInfo? current = AccessTools.Field(typeof(LongEventHandler), "currentEvent");
 static FieldInfo? displayed;
 static int logged;

 // Not the getter ShouldWaitUntilDisplayed itself: it is small enough for the JIT to inline into this method,
 // so a patch on it never ran.
 static void Prefix() {
  if (QaPatchCoverage.WindowRendering) return;
  var ev = current?.GetValue(null);
  if (ev == null) return;
  displayed ??= AccessTools.Field(ev.GetType(), "alreadyDisplayed");
  if (displayed == null || (bool)displayed.GetValue(ev)!) return;
  displayed.SetValue(ev, true);
  if (logged++ < 3) Log.Warning("[RimCoop QA LONGEVENT] the game window is not repainting (hidden by the OS): a long event runs without waiting for its screen to be drawn");
 }
}
}
#endif
