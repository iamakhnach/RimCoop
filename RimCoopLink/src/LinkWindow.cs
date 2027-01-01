using System;
using UnityEngine;
using Verse;
using static RimCoopLink.LinkMod;

namespace RimCoopLink {
/// <summary>Everything Link does, in one window: from the main menu, the pause menu's mod settings.</summary>
public sealed class LinkWindow : Window {
 string code, port;
 bool hostTab;
 Vector2 scroll;
 float height = 500f, copiedAt = -10f;

 public LinkWindow() {
  var mod = Instance;
  code = mod.Store.Load("invite.txt");
  port = mod.Store.Load("port.txt");
  if (port.Length == 0) port = "30503";
  hostTab = mod.Helper.Running ? mod.Hosting : mod.HasKey;
  doCloseX = true; closeOnAccept = false; closeOnClickedOutside = false; absorbInputAroundWindow = true; forcePause = false;
 }

 internal static void Open() {
  if (Find.WindowStack.WindowOfType<LinkWindow>() == null) Find.WindowStack.Add(new LinkWindow());
 }

 public override Vector2 InitialSize => new Vector2(620f, Math.Min(UI.screenHeight - 40f, 640f));

 public override void DoWindowContents(Rect rect) {
  var outer = new Rect(rect.x, rect.y, rect.width, rect.height);
  var view = new Rect(0f, 0f, outer.width - 20f, Math.Max(height, outer.height));
  Widgets.BeginScrollView(outer, ref scroll, view);
  var list = new Listing_Standard { maxOneColumn = true };
  list.Begin(view);
  Text.Font = GameFont.Medium;
  list.Label("RimCoop Link");
  Text.Font = GameFont.Small;
  list.Label(T("Intro"));
  list.GapLine();
  var mod = Instance;
  if (mod.Helper.Running) Running(list, mod);
  else Stopped(list, mod);
  Problems(list, mod);
  height = list.CurHeight + 20f;
  list.End();
  Widgets.EndScrollView();
 }

 void Stopped(Listing_Standard list, LinkMod mod) {
  if (list.ButtonText(T(hostTab ? "SwitchToGuest" : "SwitchToHost"))) { hostTab = !hostTab; mod.Failure = ""; }
  list.Gap();
  if (hostTab) HostSetup(list, mod);
  else {
   list.Label(T("GuestTitle"));
   code = list.TextEntry(code);
   if (list.ButtonText(T("PasteCode"))) code = (GUIUtility.systemCopyBuffer ?? "").Trim();
   if (list.ButtonText(T("Join"))) mod.Join(code);
  }
  list.GapLine();
  if (list.ButtonText(T("Forget")))
   Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(T("ForgetConfirm"), () => { mod.Forget(); code = ""; }, true));
 }

 void HostSetup(Listing_Standard list, LinkMod mod) {
  list.Label(T("HostTitle"));
  // The key is a secret: never drawn as text, so it does not get into screenshots and streams.
  int age = mod.Store.AgeDays("host.key");
  list.Label(age < 0 ? T("KeyMissing") : T("KeySaved", age));
  // Tailscale keys live 90 days at most.
  if (age >= 80) list.Label(T("KeyOld").Colorize(ColorLibrary.Yellow));
  if (list.ButtonText(T("PasteKey"))) mod.PasteKey();
  if (list.ButtonText(T("Guide"))) Application.OpenURL("https://github.com/iamakhnach/RimCoop/blob/main/RimCoopLink/HOST-SETUP.md");
  port = list.TextEntryLabeled(T("Port"), port);
  if (!RimCoop.Session.Hosting && list.ButtonText(T("NewRoom"))) { mod.Store.Room(renew: true); Messages.Message(T("NewRoomDone"), RimWorld.MessageTypeDefOf.TaskCompletion, false); }
  list.Gap();
  if (list.ButtonText(T(Current.ProgramState == ProgramState.Playing ? "HostColony" : "Host"))) mod.Host(port);
 }

 void Running(Listing_Standard list, LinkMod mod) {
  var now = mod.Helper.Now;
  if (mod.Hosting) {
   if (now.Code.Length == 0) list.Label(T("Connecting"));
   else {
    list.Label(T("HostReady"));
    list.Label(T("Guests", now.Guests));
    if (list.ButtonText(T(Time.realtimeSinceStartup - copiedAt < 3f ? "Copied" : "CopyCode"))) { GUIUtility.systemCopyBuffer = now.Code; copiedAt = Time.realtimeSinceStartup; }
   }
   if (list.ButtonText(T("Lobby"))) {
    Close();
    if (Current.ProgramState == ProgramState.Playing) RimCoop.MainTabWindow_Coop.Open();
    else if (Find.WindowStack.WindowOfType<RimCoop.CoopMenuWindow>() == null) Find.WindowStack.Add(new RimCoop.CoopMenuWindow());
   }
  }
  else {
   if (now.Address.Length == 0) list.Label(T("Connecting"));
   else if (!now.Reported) list.Label(T("Looking"));
   else if (!now.Online) list.Label(T("HostOffline").Colorize(ColorLibrary.Yellow));
   else list.Label(T(now.Relay ? "OnlineRelay" : "OnlineDirect", now.Ms));
  }
  list.Gap();
  if (list.ButtonText(T("Stop"))) mod.Disconnect();
 }

 static void Problems(Listing_Standard list, LinkMod mod) {
  var now = mod.Helper.Now;
  var problem = mod.Failure;
  if (problem.Length == 0 && now.Error.Length > 0) {
   problem = T("Error." + now.Error);
   if (now.Error == "internal") problem += " " + now.Detail;
  }
  // The program ended without saying why: blocked or broken.
  if (problem.Length == 0 && mod.Helper.Started && !mod.Helper.Running) problem = T("Error.internal");
  if (problem.Length == 0) return;
  list.Gap();
  list.Label(problem.Colorize(ColorLibrary.RedReadable));
  if (list.ButtonText(T("CopyLog"))) GUIUtility.systemCopyBuffer = mod.Diagnostics();
 }
}
}
