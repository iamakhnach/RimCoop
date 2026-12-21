using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>
/// HostageTaker. Its negotiation, ransom and exchange windows are opened by the game (or the comms console) on
/// every computer, and each of their buttons rolls dice and changes the colony: they are the host's alone
/// (HostOnlyWindows.AddSolo) — the clock waits, and guests continue from the host's result.
/// </summary>
internal static class HostageTakerSupport {
 internal const string PackageId = "lejunior4.HostageTaker";

 internal static void Register() {
  foreach (var name in new[] { "Dialog_RansomOffer", "Dialog_RansomDemand", "Dialog_RelationNegotiation", "Dialog_HostageNegotiation", "Dialog_HostageExchange", "Dialog_RecoveryExchange" })
   if (AccessTools.TypeByName("HostageTaker." + name) != null) HostOnlyWindows.AddSolo("HostageTaker." + name);
   else Log.Warning("[RimCoop] HostageTaker has changed: " + name + " is not there; it will desynchronize the game.");
  Log.Message("[RimCoop] Co-op support for HostageTaker enabled.");
 }
}
}
