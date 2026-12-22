using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// Triumphant Research: "snooze the research windows" decides whether a finished project sends a letter, and it is
/// saved with the game. In co-op the snooze is the colony's: setting and cancelling it reach everyone.
/// </summary>
internal static class TriumphantResearchSupport {
 internal const string PackageId = "ferny.TriumphantResearch";

 internal static void Register() {
  var tracker = AccessTools.TypeByName("TriumphantResearch.ResearchSnoozeTracker");
  var snooze = tracker == null ? null : AccessTools.Method(tracker, "Snooze");
  var cancel = tracker == null ? null : AccessTools.Method(tracker, "CancelSnooze");
  if (snooze == null || cancel == null) { Log.Warning("[RimCoop] Triumphant Research has changed: the snooze is not synchronized and will desynchronize the game."); return; }
  MpApi.MpBridge.SyncMethod(snooze);
  // The mod also cancels the snooze when it unloads a game: only the button in its settings is the player's.
  MpApi.MpBridge.SyncMethod(cancel, _ => Find.WindowStack == null || !Find.WindowStack.IsOpen<Dialog_ModSettings>());
  Log.Message("[RimCoop] Co-op support for Triumphant Research enabled.");
 }
}
}
