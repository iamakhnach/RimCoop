using System;
using System.Collections.Generic;
using System.Linq;
using RimCoop.Core;
using Verse;

namespace RimCoop {
/// <summary>
/// The hosts this player joined by address, by the identity they showed (SecureStream). The first answer from an
/// address is taken on trust; a different identity later stops the join until the player says it is the same friend.
/// An address of this computer is left out: a tunnel listens there (RimCoop Link), one address for every friend.
/// </summary>
public static partial class Session {
 const int MaxHostKeys = 32;
 // Set by the connecting thread, saved on the main one.
 static volatile string? seenHostKey;

 static string HostAt(string address, int port) => address.Trim().ToLowerInvariant().Replace("|", "") + ":" + port;

 static bool ThisComputer(string address) => address.Trim().Equals("localhost", StringComparison.OrdinalIgnoreCase)
  || System.Net.IPAddress.TryParse(address.Trim(), out var ip) && System.Net.IPAddress.IsLoopback(ip);

 static IEnumerable<string[]> HostKeyLines() => (RimCoopSettings.Current.hostKeys ?? "").Split('\n').Select(l => l.Split('|')).Where(p => p.Length == 2);

 // ---- the warning before the first join ----

 const int MaxWarnedHosts = 64;

 static IEnumerable<string> WarnedHosts() => (RimCoopSettings.Current.warnedHosts ?? "").Split('\n').Where(l => l.Length > 0);

 static bool HostWarned(string address, int port) => WarnedHosts().Contains(HostAt(address, port));

 /// <summary>Joining a host means loading its colony and, if the player agrees, its mods: said once for each host.
 /// The join goes on only from the button.</summary>
 static void WarnAboutHost(string address, int port, string code) {
  if (Find.WindowStack.Windows.Any(w => w is Dialog_HostWarning)) return;
  Find.WindowStack.Add(new Dialog_HostWarning(() => {
   string at = HostAt(address, port);
   RimCoopSettings.Current.warnedHosts = string.Join("\n", new[] { at }.Concat(WarnedHosts().Where(l => l != at)).Take(MaxWarnedHosts));
   RimCoopSettings.Current.Write();
   try {
    Join(address, port, code);
    if (!Find.WindowStack.Windows.Any(w => w is CoopMenuWindow)) Find.WindowStack.Add(new CoopMenuWindow(join: true));
   } catch (Exception e) { Notify(e.Message); }
  }));
 }

 /// <summary>The check for one connection, made from what is saved now.</summary>
 static Func<string, bool> HostCheck(string address, int port) {
  string at = HostAt(address, port);
  string? known = HostKeyLines().FirstOrDefault(p => p[0] == at)?[1];
  seenHostKey = null;
  if (ThisComputer(address)) return _ => true;
  return id => {
   if (known != null && known != id) return false;
   seenHostKey = id;
   return true;
  };
 }

 static void KeepHostKey(string address, int port, string id) {
  string at = HostAt(address, port);
  var lines = new[] { at + "|" + id }.Concat(HostKeyLines().Where(p => p[0] != at).Select(p => p[0] + "|" + p[1])).Take(MaxHostKeys);
  string kept = string.Join("\n", lines);
  if (kept == RimCoopSettings.Current.hostKeys) return;
  RimCoopSettings.Current.hostKeys = kept;
  RimCoopSettings.Current.Write();
 }

 /// <summary>After a connection attempt: remembers the identity a new address showed.</summary>
 static void KeepSeenHostKey() {
  var id = seenHostKey; seenHostKey = null;
  if (id != null && joinTargetAddress != null) KeepHostKey(joinTargetAddress, joinTargetPort, id);
 }

 /// <summary>The last join stopped because the host at that address shows another identity.</summary>
 internal static bool HostKeyChanged => Refusal?.Code == Wire.RefuseHostKey && joinTargetAddress != null;

 /// <summary>The player says it is still the same friend: takes the new identity and joins.</summary>
 internal static void TrustNewHostKey() {
  if (!HostKeyChanged) return;
  KeepHostKey(joinTargetAddress!, joinTargetPort, Refusal!.Detail);
  Join(joinTargetAddress!, joinTargetPort, joinTargetCode);
 }
}

/// <summary>"Join only people you know and trust", over every other window until answered.</summary>
internal sealed class Dialog_HostWarning : Dialog_MessageBox {
 internal Dialog_HostWarning(Action join)
  : base(CoopUi.T("HostWarning.Text"), CoopUi.T("HostWarning.Join"), join, CoopUi.T("ModSync.Close"), null, CoopUi.T("HostWarning.Title")) {
  layer = WindowLayer.Super;
 }
}
}
