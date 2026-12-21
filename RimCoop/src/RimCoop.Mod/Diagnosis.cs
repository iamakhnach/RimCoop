using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RimCoop.Core;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// Turns what the mod notices (a resync, a lost connection, a guest that stopped answering) into advice in
/// plain words for the Console tab: what happened, the usual cause, what to try. Several of the same kind
/// in a short time are named for what they point at (a poor connection, differing mods).
/// </summary>
public static partial class Session {
 const double OftenWindowSeconds = 300;
 static readonly List<double> diagResyncs = new List<double>(), diagAckTimeouts = new List<double>(), diagLosses = new List<double>(), diagSilences = new List<double>();
 static bool diagAckLagReported;

 static int Recent(List<double> times, double now) {
  times.RemoveAll(t => now - t > OftenWindowSeconds);
  return times.Count;
 }

 /// <summary>Host: the shared game is about to be restarted from a fresh save for everyone.</summary>
 static void DiagResync(string reason) {
  try {
   double now = Time.realtimeSinceStartup;
   string r = reason ?? "";
   string kind;
   if (r.StartsWith("peer acknowledgement timeout", StringComparison.Ordinal)) { kind = "Ack"; diagAckTimeouts.Add(now); }
   else if (r.StartsWith("Step ", StringComparison.Ordinal)) kind = "Step";
   else if (r.StartsWith("digest mismatch", StringComparison.Ordinal)) kind = "Digest";
   else if (r.StartsWith("peer requested resync", StringComparison.Ordinal)) kind = "Peer";
   else if (r.IndexOf("outside the shared simulation", StringComparison.Ordinal) >= 0 || r.StartsWith("the host finished", StringComparison.Ordinal)) kind = "Window";
   else if (r.StartsWith("unissued", StringComparison.Ordinal)) kind = "Internal";
   else kind = "Other";
   diagResyncs.Add(now);
   CoopConsole.Advise("resync" + kind, F("Diag.Resync" + kind, (int)LockAckTimeout, r), 20);
   int total = Recent(diagResyncs, now), acks = Recent(diagAckTimeouts, now);
   if (total >= 3) {
    string cause = acks * 2 >= total ? F("Diag.OftenNet") : F("Diag.OftenOther");
    CoopConsole.Advise("resyncOften", F("Diag.Often", total, (int)(OftenWindowSeconds / 60)) + " " + cause, 120);
   }
  } catch (Exception e) { Log.Warning("[RimCoop] Diagnosis failed: " + e.Message); }
 }

 /// <summary>Host: a guest has not confirmed the game for several seconds (before the resync timeout).</summary>
 static void DiagAckLag(double seconds) {
  if (diagAckLagReported) return;
  diagAckLagReported = true;
  CoopConsole.Advise("ackLag", F("Diag.AckLag", (int)seconds, (int)LockAckTimeout), 30);
 }
 static void DiagAckLagCleared() { diagAckLagReported = false; }

 /// <summary>Guest: the host connection failed or dropped.</summary>
 static void DiagConnectionLost(string reason, bool neverConnected) {
  try {
   double now = Time.realtimeSinceStartup;
   string r = reason ?? "";
   string key;
   if (r.StartsWith("No data from the other player", StringComparison.Ordinal)) { key = "LostSilent"; diagSilences.Add(now); }
   else if (r.StartsWith("Steam could not reach", StringComparison.Ordinal)) key = "LostSteam";
   else if (r.StartsWith("Steam refused to send", StringComparison.Ordinal)) key = "LostSteamSend";
   else if (r.StartsWith("Slow receiver", StringComparison.Ordinal) || r.StartsWith("Incoming queue stalled", StringComparison.Ordinal)) key = "LostSlow";
   else if (r.IndexOf("closed the connection", StringComparison.Ordinal) >= 0 || r.StartsWith("Host stopped", StringComparison.Ordinal) || r.StartsWith("Closed", StringComparison.Ordinal)) key = "LostClosed";
   else if (r.StartsWith("Out-of-order", StringComparison.Ordinal) || r.StartsWith("Unexpected", StringComparison.Ordinal)) key = "LostBroken";
   else key = neverConnected ? "" : "LostOther";
   if (!neverConnected) diagLosses.Add(now);
   if (key.Length > 0) CoopConsole.Advise("lost" + key, F("Diag." + key, r), 15);
   int losses = Recent(diagLosses, now);
   if (losses >= 3) CoopConsole.Advise("lostOften", F("Diag.LostOften", losses, (int)(OftenWindowSeconds / 60)), 120);
  } catch (Exception e) { Log.Warning("[RimCoop] Diagnosis failed: " + e.Message); }
 }

 /// <summary>Set when more than one copy of RimCoop is installed (Mods folder and Steam Workshop, or a development copy); shown in the co-op window.</summary>
 internal static string DuplicateWarning = "";
 internal static int DuplicateCount;
 /// <summary>The Workshop item of the second copy ("" when none comes from the Workshop).</summary>
 internal static string DuplicateWorkshopId = "";
 static bool duplicatesChecked;

 /// <summary>Once, in the main menu: finds a second installed copy of this mod. Two copies get different ids
 /// ("_steam"/"_copy") and may hold different files, which is the commonest reason for being refused.</summary>
 internal static void CheckOwnDuplicates() {
  if (duplicatesChecked || Current.ProgramState != ProgramState.Entry || LongEventHandler.AnyEventNowOrWaiting) return;
  duplicatesChecked = true;
  try {
   var copies = ModLister.AllInstalledMods.Where(m => ModListDiff.Normalize(m.PackageIdNonUnique) == ModListDiff.RimCoopId).ToList();
   if (copies.Count < 2) return;
   string list = string.Join("; ", copies.Select(m => (m.Source == ContentSource.SteamWorkshop ? F("Diag.SourceWorkshop") : F("Diag.SourceFolder")) + " " + m.RootDir.FullName + " (" + m.ModVersion + (m.Active ? ", " + F("Diag.Active") : "") + ")"));
   DuplicateWarning = F("Diag.DuplicateOwn", copies.Count, list);
   DuplicateCount = copies.Count;
   var workshop = copies.FirstOrDefault(m => m.Source == ContentSource.SteamWorkshop);
   DuplicateWorkshopId = workshop != null && ulong.TryParse(workshop.RootDir.Name, out _) ? workshop.RootDir.Name : "";
   CoopConsole.Advise("duplicateOwn", DuplicateWarning, 3600);
  } catch (Exception e) { Log.Warning("[RimCoop] Could not check for a second copy of RimCoop: " + e.Message); }
 }

 /// <summary>Guest: nothing from the host for several seconds while joining.</summary>
 static void DiagJoinSilence(double seconds) {
  CoopConsole.Advise("joinSilent", F("Diag.JoinSilent", (int)seconds), 45);
 }

 /// <summary>Host: a guest was turned away because of its mods; says what differs.</summary>
 static void DiagGuestRefused(string code, string plain, string detail) {
  CoopConsole.Advise("refused" + code + plain, plain + (detail.Length > 0 ? " " + detail : ""), 5);
 }
}
}
