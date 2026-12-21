using System;
using System.Linq;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// The host is gone (crash, closed game, long outage): the guest already saved its copy of the shared colony.
/// In the main menu it is offered to open a lobby with that copy and continue as the host, while the reconnect
/// attempts go on underneath. The offer closes by itself when the old host answers again.
/// </summary>
public static partial class Session {
 static string takeoverSave = "";
 static Window? takeoverDialog;

 /// <summary>Guest: the connection was lost in the shared game and this copy was saved.</summary>
 static void OfferTakeover(string save) {
  takeoverSave = save;
  takeoverDialog = null;
 }

 /// <summary>Every frame (with the pending notices).</summary>
 internal static void ShowTakeoverOffer() {
  if (takeoverSave.Length == 0) return;
  // The old host is back, or the player has started hosting or loaded something: nothing to offer any more.
  if (client != null || Hosting) { takeoverDialog?.Close(false); takeoverDialog = null; takeoverSave = ""; return; }
  if (takeoverDialog != null || Current.ProgramState != ProgramState.Entry || LongEventHandler.AnyEventNowOrWaiting || Find.WindowStack == null) return;
  string save = takeoverSave;
  takeoverDialog = new Dialog_MessageBox(CoopUi.T("Takeover.Text", save), CoopUi.T("Takeover.Host"), () => TakeOver(save),
   CoopUi.T("Takeover.Wait"), () => takeoverSave = "", CoopUi.T("Takeover.Title"));
  Find.WindowStack.Add(takeoverDialog);
#if RIMCOOP_QA
  if (GenCommandLine.CommandLineArgPassed("rimcoopqatakeover")) QaTakeover.Offered(save);
#endif
 }
#if RIMCOOP_QA
 internal static void QaAcceptTakeover(string save) { takeoverDialog?.Close(false); TakeOver(save); }
#endif

 /// <summary>Opens a lobby with the saved copy selected; the player loads it when the friends are in (or at once).</summary>
 static void TakeOver(string save) {
  takeoverSave = "";
  takeoverDialog = null;
  if (!LobbySaves().Contains(save, StringComparer.Ordinal)) {
   Messages.Message(CoopUi.T("Takeover.NoSave", save), RimWorld.MessageTypeDefOf.RejectInput, false);
   return;
  }
  try {
   CoopMenuWindow.HostAgain();
   SelectLobbySave(save);
   Find.WindowStack.Add(new CoopMenuWindow());
   CoopLog.Write("SESSION", "Took over as host with the saved copy \"" + save + "\".");
  } catch (Exception e) {
   Log.Warning("[RimCoop] Could not continue the colony as host: " + e);
   Find.WindowStack.Add(new Dialog_MessageBox(CoopUi.T("Takeover.Failed", save) + "\n\n" + LocalizeLines(e.Message)));
  }
 }
}
}
