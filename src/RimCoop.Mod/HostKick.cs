using System;
using System.Linq;
using System.Threading.Tasks;
using RimCoop.Core;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// The host removes a player from the session. The player gets a "kicked" frame, goes back to the main menu
/// with a notice (its copy of the colony is saved as a backup) and does not reconnect by itself; the host also
/// remembers the player's permanent key until it stops hosting, so the same player cannot come straight back.
/// </summary>
public static partial class Session {
 static string? pendingNotice, pendingNoticeTitle;

 /// <summary>Host: whether the player in the list (<see cref="Players"/>) can be removed: a guest, not the host and not this player.</summary>
 internal static bool CanKick(RosterEntry p) => Hosting && !p.Host && !p.You;

 /// <summary>Host: asks, then removes the guest at this place of the player list (0 is the host).</summary>
 internal static void AskKick(int index, string name) =>
  Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(CoopUi.T("Kick.Confirm", name), () => KickPlayer(index, name), true));

 /// <summary>Host: removes the guest at this place of the player list (0 is the host).</summary>
 internal static void KickPlayer(int index, string name) {
  if (!Hosting) return;
  var live = guests.Where(g => g.Connected).ToList();
  if (index < 1 || index > live.Count) return;
  var peer = live[index - 1];
  if (NameOf(peer) != name) return;   // the list changed while the question was open
  if (peer.GuestKey.Length > 0 && server != null) { server.Kicked[peer.GuestKey] = 0; HostAdmission.Forget(peer.GuestKey); }
  if (peer.Source.Length > 0 && server != null) server.Kicked["from:" + peer.Source] = 0;
  CoopLog.Write("SESSION", "The host removed player \"" + name + "\" from the session.");
  try { peer.Send(Kind.Kick, Wire.Payload(w => Wire.Text(w, ""))); } catch { }
  Task.Delay(1500).ContinueWith(_ => { try { peer.Dispose(); } catch { } });   // the frame is on its way first
  Messages.Message(CoopUi.T("Kick.Done", name), MessageTypeDefOf.NeutralEvent, false);
 }

 /// <summary>Host: removes the guest with this name (the player strip).</summary>
 internal static void KickByName(string name) {
  var list = Players;
  for (int i = 1; i < list.Count; i++) if (list[i].Name == name && CanKick(list[i])) { AskKick(i, name); return; }
 }

 /// <summary>Guest: the host removed this player.</summary>
 static void HandleKicked() {
  CoopLog.Write("SESSION", "The host removed you from the session.");
  bool inSharedGame = nativeClientLoaded || LockstepIsGuest;
  client?.Dispose(); client = null;
  LockstepReset(); nativeClientLoaded = false;
  joinTarget = null; retryingSince = -1; retryDelay = 1;
  ClearClientWorld();
  JoinRefused = CoopUi.T("Kick.Notice");
  Status = "Offline";
  string notice = CoopUi.T("Kick.Notice");
  if (inSharedGame && Current.ProgramState == ProgramState.Playing) {
   string backup = SaveGuestBackup();
   if (backup.Length > 0) notice += "\n\n" + CoopUi.T("Kick.Backup", backup);
   returningToMenu = true;
   pendingNotice = notice;
   GenScene.GoToMainMenu();
  } else pendingNotice = notice;
 }

 /// <summary>Every frame: a notice waiting for the main menu.</summary>
 internal static void ShowPendingNotice() {
  if (pendingNotice == null || Current.ProgramState != ProgramState.Entry || LongEventHandler.AnyEventNowOrWaiting || Find.WindowStack == null) return;
  string text = pendingNotice;
  pendingNotice = null;
  Find.WindowStack.Add(new Dialog_MessageBox(text, title: pendingNoticeTitle ?? CoopUi.T("Kick.Title")));
  pendingNoticeTitle = null;
 }
}
}
