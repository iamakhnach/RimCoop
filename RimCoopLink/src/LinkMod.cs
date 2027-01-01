using System;
using System.IO;
using HarmonyLib;
using RimCoop;
using UnityEngine;
using Verse;

namespace RimCoopLink {
public sealed class LinkMod : Mod {
 internal static LinkMod Instance = null!;
 internal readonly Store Store = new Store(Path.Combine(GenFilePaths.SaveDataFolderPath, "RimCoopLink"));
 internal readonly Helper Helper = new Helper();
 internal const int GuestPort = 30504;
 // How long a guest waits for the host to answer before RimCoop is asked to try anyway.
 const float JoinWait = 30f;

 internal bool Hosting { get; private set; }
 /// <summary>RimCoop is hosting the game Link opened, with Link's room code.</summary>
 bool opened;
 /// <summary>The guest asked to join; done when the connection is up.</summary>
 bool joinPending;
 float readyAt;
 /// <summary>Text for the player about what went wrong on this side ("" nothing).</summary>
 internal string Failure = "";

 public LinkMod(ModContentPack content) : base(content) {
  Instance = this;
  new Harmony("stickeers.rimcoop.link").PatchAll(typeof(LinkMod).Assembly);
 }

 internal static string T(string name) => ("RimCoopLink." + name).Translate();
 internal static string T(string name, object value) => ("RimCoopLink." + name).Translate(value.ToString());

 public override string SettingsCategory() => "RimCoop Link";

 public override void DoSettingsWindowContents(Rect rect) {
  var list = new Listing_Standard();
  list.Begin(rect);
  list.Label(T("Intro"));
  if (list.ButtonText(T("Open"))) LinkWindow.Open();
  list.End();
 }

 internal bool HasKey => Store.Load("host.key").Length > 0;

 internal void PasteKey() {
  var key = (GUIUtility.systemCopyBuffer ?? "").Trim();
  if (!key.StartsWith("tskey-auth-", StringComparison.Ordinal)) { Failure = T("NotKey"); return; }
  Failure = "";
  Try(() => Store.Save("host.key", key));
 }

 /// <summary>Opens RimCoop's lobby (or shares the loaded colony) and lets friends in through the tailnet.</summary>
 internal void Host(string portText) {
  Failure = "";
  if (!HasKey) { Failure = T("NoKey"); return; }
  if (!int.TryParse(portText, out var port) || port < 1024 || port > 65535) { Failure = T("BadPort"); return; }
  // A game Link itself opened stays as it is when only the connection is restarted.
  if (Session.Hosting && !opened) { Failure = T("AlreadyHosting"); return; }
  if (Session.Connected) { Failure = T("AlreadyJoined"); return; }
  Try(() => {
   Store.Save("port.txt", portText);
   int room = Store.Room();
   if (!Session.Hosting) {
    // Link carries an ordinary connection by address, so RimCoop has to accept those.
    var cfg = RimCoopSettings.Current;
    if (!cfg.allowIp) { cfg.allowIp = true; cfg.Write(); }
    Session.Host("0.0.0.0", port, room.ToString("D6"));
    opened = true;
   }
   Hosting = true;
   joinPending = false;
   Start("host", port, room, "TS_AUTHKEY", Store.Load("host.key"));
  });
 }

 internal void Join(string code) {
  Failure = "";
  code = code.Trim();
  if (code.Length == 0) { Failure = T("NoCode"); return; }
  if (Current.ProgramState != ProgramState.Entry) { Failure = T("FromMenu"); return; }
  if (Session.Hosting) { Failure = T("AlreadyHosting"); return; }
  Try(() => {
   Store.Save("invite.txt", code);
   Hosting = false;
   joinPending = true;
   readyAt = 0f;
   Start("join", GuestPort, 0, "RIMCOOP_INVITE", code);
  });
 }

 void Start(string role, int port, int room, string secretName, string secret) {
  Directory.CreateDirectory(Store.Folder);
  Helper.Start(Helper.PathIn(Content.RootDir), role, Store.StateFolder, port, room, secretName, secret, Store.LogFile);
 }

 /// <summary>Called every frame while the game runs: joins once the connection is ready.</summary>
 internal void Update() {
  if (opened && !Session.Hosting) opened = false;
  if (!joinPending) return;
  var now = Helper.Now;
  if (now.Error.Length > 0 || !Helper.Running) { joinPending = false; return; }
  if (now.Address.Length == 0) return;
  if (readyAt == 0f) readyAt = Time.realtimeSinceStartup;
  if (!now.Online && Time.realtimeSinceStartup - readyAt < JoinWait) return;
  joinPending = false;
  if (Current.ProgramState != ProgramState.Entry) { Failure = T("FromMenu"); return; }
  Try(() => {
   int colon = now.Address.LastIndexOf(':');
   Session.Join(now.Address.Substring(0, colon), int.Parse(now.Address.Substring(colon + 1)), now.Room);
   Find.WindowStack.TryRemove(typeof(LinkWindow));
   if (Find.WindowStack.WindowOfType<CoopMenuWindow>() == null) Find.WindowStack.Add(new CoopMenuWindow(join: true));
  });
 }

 internal void Disconnect() {
  joinPending = false;
  Helper.Stop();
  Helper.Now = new Helper.State();
 }

 internal void Forget() {
  Disconnect();
  Failure = "";
  Try(Store.Forget);
 }

 void Try(Action action) {
  try { action(); }
  catch (Exception e) {
   // A missing or blocked program (antivirus, Gatekeeper) and RimCoop's own refusals end up here.
   Failure = T("Failed") + " " + Helper.Redact(e.Message);
   Log.Warning("[RimCoop Link] " + Helper.Redact(e.ToString()));
  }
 }

 internal string Diagnostics() {
  var now = Helper.Now;
  var text = "RimCoop Link " + Content.ModMetaData.ModVersion + ", RimCoop " + Session.OwnVersion() + ", " + System.Runtime.InteropServices.RuntimeInformation.OSDescription
   + "\nrole: " + (Hosting ? "host" : "guest") + ", running: " + Helper.Running + ", online: " + now.Online + ", relay: " + now.Relay + ", ms: " + now.Ms
   + "\nerror: " + now.Error + " " + now.Detail + "\n" + Failure + "\n" + Store.Load("helper.log");
  return Helper.Redact(text);
 }
}
}
