using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using Verse;
using static RimCoop.CoopUi;

namespace RimCoop {
/// <summary>
/// A full-screen "please wait" for guests while nothing can be done: the host is generating the planet
/// or the colony's map, or loading a save, and then while this player downloads and loads the host's
/// colony. Before, the guest saw the lobby saying the host was still choosing.
///
/// Host: <see cref="HostBusy"/> names the game's long event in the lobby state (LobbyState.Busy).
/// Guest: <see cref="Update"/> opens <see cref="Window_CoopLoading"/> while the host is busy or the colony
/// is on its way, and closes it when the shared game (or the next setup page) is there.
/// </summary>
internal static class LoadingScreen {
 static readonly System.Reflection.FieldInfo? currentEvent = AccessTools.Field(typeof(LongEventHandler), "currentEvent");

 internal static string EventKey() {
  try {
   var ev = currentEvent?.GetValue(null);
   return ev == null ? "" : AccessTools.Field(ev.GetType(), "eventTextKey")?.GetValue(ev) as string ?? "";
  } catch { return ""; }
 }

 /// <summary>Host, with each lobby state: what the game is busy with ("" nothing).</summary>
 internal static string HostBusy(string selectedSave) {
  if (!LongEventHandler.AnyEventNowOrWaiting) return "";
  string key = EventKey();
  string busy = key switch {
   "GeneratingWorld" => "world",
   "GeneratingMap" or "GeneratingMapForNewEncounter" => "map",
   "LoadingLongEvent" => "load|" + selectedSave,
   _ => "other|" + key,
  };
  return busy.Length > 300 ? busy.Substring(0, 300) : busy;
 }

 // ---- guest ----

 static Window_CoopLoading? window;
 static string hidden = "", seen = "";
 static float seenAt;

 /// <summary>What the guest waits for now ("" nothing), with the title and the line under it.</summary>
 internal static string Waiting(out string title, out string detail) {
  title = ""; detail = "";
  if (Session.Hosting || !Session.Connected || Current.ProgramState == ProgramState.Playing) return "";
  // The colony is on its way to this player (downloading, then loading).
  if (Session.CurrentStage == Session.Stage.Loading || Session.JoinFraction >= 0f) {
   title = T("Loading.Colony");
   detail = Session.JoinDetail;
   return "colony";
  }
  var busy = Session.Lobby?.Busy ?? "";
  if (busy.Length == 0) return "";
  int bar = busy.IndexOf('|');
  string kind = bar < 0 ? busy : busy.Substring(0, bar), arg = bar < 0 ? "" : busy.Substring(bar + 1);
  switch (kind) {
   case "setup": title = T("Loading.Setup"); break;
   case "world": title = T("Loading.World"); break;
   case "map": title = T("Loading.Map"); break;
   case "load": title = arg.Length > 0 ? T("Loading.Save", arg) : T("Loading.SaveNoName"); break;
   default:
    // A short event of the host (a mod's preview, a texture) is not worth a screen.
    title = T("Loading.Other", arg.Length > 0 && arg.CanTranslate() ? arg.Translate().ToString() : "…");
    break;
  }
  // The host's game is ready and on its way: the join progress says how far.
  if (Session.JoinDetail.Length > 0) detail = Session.JoinDetail;
  return kind;
 }

 /// <summary>Every frame (Session.Update).</summary>
 internal static void Update() {
  if (Current.ProgramState != ProgramState.Entry && Current.ProgramState != ProgramState.MapInitializing) { CloseWindow(); return; }
  string what = Waiting(out _, out _);
  if (what != hidden) hidden = "";
  if (what != seen) { seen = what; seenAt = Time.realtimeSinceStartup; }
  // A short "other" event of the host (a mod's preview, a texture) is not worth covering the screen.
  bool show = what.Length > 0 && hidden.Length == 0 && Find.WindowStack != null && (what != "other" || Time.realtimeSinceStartup - seenAt > 1.5f);
  if (show && (window == null || !Find.WindowStack!.IsOpen(window))) { window = new Window_CoopLoading(); Find.WindowStack!.Add(window); }
  else if (!show) CloseWindow();
 }

 internal static void Hide(string what) { hidden = what; CloseWindow(); }

 static void CloseWindow() {
  var w = window;
  window = null;
  if (w != null && Find.WindowStack != null && Find.WindowStack.IsOpen(w)) Find.WindowStack.TryRemove(w, false);
 }
}

/// <summary>The guest's full-screen "please wait" (LoadingScreen).</summary>
public sealed class Window_CoopLoading : Window {
 string lastWhat = "";
 float whatSince;

 public Window_CoopLoading() {
  layer = WindowLayer.Super;
  doWindowBackground = false; drawShadow = false; doCloseX = false; doCloseButton = false;
  closeOnCancel = false; closeOnAccept = false; closeOnClickedOutside = false;
  absorbInputAroundWindow = true; preventCameraMotion = true; forcePause = false;
  soundAppear = null; soundClose = null;
 }

 protected override float Margin => 0f;
 public override Vector2 InitialSize => new Vector2(UI.screenWidth, UI.screenHeight);
 protected override void SetInitialSizeAndPosition() => windowRect = new Rect(0f, 0f, UI.screenWidth, UI.screenHeight);

 /// <summary>The host is setting up a new colony and chose not to show it: a calm screen instead of the setup pages.</summary>
 void DrawSetupStub(Rect rect, string what) {
  // A soft glow behind the panel.
  float t = Time.realtimeSinceStartup;
  float pulse = 0.5f + 0.5f * Mathf.Sin(t * 1.2f);
  var center = rect.center;
  Widgets.DrawBoxSolid(new Rect(center.x - 340f, center.y - 250f, 680f, 500f), new Color(0.35f, 0.28f, 0.14f, 0.05f + 0.03f * pulse));
  float w = Math.Min(620f, rect.width - 60f), h = 400f;
  var panel = new Rect(center.x - w / 2f, center.y - h / 2f, w, h);
  Widgets.DrawMenuSection(panel);
  var r = panel.ContractedBy(26f);
  LoadingMascot.Draw(new Rect(r.center.x - 100f, r.y - 6f, 200f, 130f), LoadingMascot.Scene.World);
  float y = r.y + 134f;
  string host = Session.Players.FirstOrDefault(p => p.Host)?.Name ?? T("RoleHost");
  int dots = (int)(t * 2f) % 4;
  Text.Font = GameFont.Medium; GUI.color = Accent; Text.Anchor = TextAnchor.UpperCenter;
  Widgets.Label(new Rect(r.x, y, r.width, 36f), T("Loading.Setup") + new string('.', dots));
  Text.Font = GameFont.Small; GUI.color = Color.white;
  y += 44f;
  string line = T("Loading.SetupText", host.Colorize(Accent));
  float lh = Text.CalcHeight(line, r.width);
  Widgets.Label(new Rect(r.x, y, r.width, lh), line);
  y += lh + 14f;
  // A slow stripe: nothing to wait for but the host.
  var bar = new Rect(r.x + 40f, y, r.width - 80f, 8f);
  Widgets.DrawBoxSolid(bar, new Color(1f, 1f, 1f, 0.07f));
  float p0 = (t * 0.35f) % 1.4f - 0.2f;
  var seg = new Rect(bar.x + bar.width * Mathf.Clamp01(p0), bar.y, bar.width * 0.2f, bar.height);
  seg.xMax = Math.Min(seg.xMax, bar.xMax);
  if (seg.width > 0f) Widgets.DrawBoxSolid(seg, new Color(0.85f, 0.75f, 0.55f, 0.5f));
  y += 22f;
  GUI.color = Subtle; Text.Font = GameFont.Tiny;
  Widgets.Label(new Rect(r.x, y, r.width, 40f), T("Loading.SetupHint"));
  Text.Font = GameFont.Small; GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft;
  float by = panel.yMax - 22f - 32f;
  if (Widgets.ButtonText(new Rect(panel.center.x - 186f, by, 180f, 32f), T("Loading.SetupChat"))) LoadingScreen.Hide(what);
  if (Widgets.ButtonText(new Rect(panel.center.x + 6f, by, 180f, 32f), T("Loading.Leave")))
   Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(T("Loading.LeaveConfirm"), Session.Stop, true));
 }

 public override void DoWindowContents(Rect rect) {
  windowRect = new Rect(0f, 0f, UI.screenWidth, UI.screenHeight);
  string what = LoadingScreen.Waiting(out string title, out _);
  if (what != lastWhat) { lastWhat = what; whatSince = Time.realtimeSinceStartup; }
  if (what.Length == 0) return;
  // Opaque: nothing of the menu behind (a Steam message box, the lobby) shows through.
  Widgets.DrawBoxSolid(rect, new Color(0.035f, 0.035f, 0.045f, 1f));
  if (what == "setup") { DrawSetupStub(rect, what); return; }

  float artHeight = Mathf.Clamp(rect.height - 440f, 0f, 88f);
  if (artHeight < 38f) artHeight = 0f;
  float w = Math.Min(680f, rect.width - 60f), h = 420f + artHeight;
  var panel = new Rect((rect.width - w) / 2f, (rect.height - h) / 2f, w, h);
  Widgets.DrawMenuSection(panel);
  var r = panel.ContractedBy(22f);
  var stage = Session.JoinStage;
  var scene = stage switch {
   Session.JoinStep.Downloading => LoadingMascot.Scene.Transfer,
   Session.JoinStep.Loading => LoadingMascot.Scene.Restore,
   _ => what switch {
    "world" => LoadingMascot.Scene.World,
    "map" => LoadingMascot.Scene.Map,
    "load" => LoadingMascot.Scene.Restore,
    "colony" => LoadingMascot.Scene.Save,
    _ => LoadingMascot.Scene.Signal,
   },
  };
  float titleWidth = r.width;
  if (artHeight > 0f) {
   LoadingMascot.Draw(new Rect(r.center.x - 80f, r.y - 8f, 160f, artHeight), scene);
  } else {
   LoadingMascot.Draw(new Rect(r.xMax - 72f, r.y, 72f, 36f), scene);
   titleWidth -= 76f;
  }
  float y = r.y + artHeight;
  int dots = (int)(Time.realtimeSinceStartup * 2f) % 4;
  Text.Font = GameFont.Medium; GUI.color = Accent;
  Widgets.Label(new Rect(r.x, y, titleWidth, 34f), (title + new string('.', dots)).Truncate(titleWidth));
  GUI.color = Color.white; Text.Font = GameFont.Small;
  y += 44f;

  // The steps: the host's work, the host saving the colony, the download, loading it here.
  int current = what != "colony" && stage != Session.JoinStep.Downloading && stage != Session.JoinStep.Loading ? 0
   : stage == Session.JoinStep.Downloading ? 2 : stage == Session.JoinStep.Loading ? 3 : 1;
  string[] steps = { T(what == "colony" ? "Loading.StepHostDone" : "Loading.StepHost"), T("Loading.StepSave"), T("Loading.StepDownload"), T("Loading.StepLoad") };
  float sw = r.width / steps.Length;
  for (int i = 0; i < steps.Length; i++) {
   var cell = new Rect(r.x + i * sw, y, sw - 6f, 30f);
   Widgets.DrawBoxSolid(cell, i < current ? new Color(0.25f, 0.4f, 0.22f, 0.6f) : i == current ? new Color(0.45f, 0.38f, 0.2f, 0.7f) : new Color(1f, 1f, 1f, 0.05f));
   GUI.color = i <= current ? Color.white : Subtle;
   Text.Anchor = TextAnchor.MiddleCenter; Text.Font = GameFont.Tiny;
   Widgets.Label(cell, (i < current ? "✓ " : "") + steps[i]);
   Text.Font = GameFont.Small; Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white;
  }
  y += 44f;

  // The bar: the real share while downloading, a moving stripe otherwise.
  var bar = new Rect(r.x, y, r.width, 26f);
  Widgets.DrawBoxSolid(bar, new Color(1f, 1f, 1f, 0.06f));
  if (stage == Session.JoinStep.Downloading && Session.JoinTotal > 0) {
   float f = Mathf.Clamp01((float)Session.JoinGot / Session.JoinTotal);
   Widgets.DrawBoxSolid(new Rect(bar.x, bar.y, bar.width * f, bar.height), new Color(0.38f, 0.62f, 0.32f, 0.9f));
   Text.Anchor = TextAnchor.MiddleCenter; Widgets.Label(bar, ((int)(f * 100f)) + "%"); Text.Anchor = TextAnchor.UpperLeft;
  } else {
   float t = (Time.realtimeSinceStartup * 0.6f) % 1.3f - 0.3f;
   var seg = new Rect(bar.x + bar.width * Mathf.Clamp01(t), bar.y, bar.width * 0.3f, bar.height);
   seg.xMax = Math.Min(seg.xMax, bar.xMax);
   Widgets.DrawBoxSolid(seg, new Color(0.85f, 0.75f, 0.55f, 0.45f));
  }
  y += 38f;

  // The numbers.
  string size = Session.JoinTotal > 0 ? Session.FormatSize(Session.JoinGot) + " / " + Session.FormatSize(Session.JoinTotal) : T("Loading.SizeUnknown");
  var rows = new List<(string, string, Color)> {
   (T("Loading.Downloaded"), size, Color.white),
   (T("Loading.Speed"), Session.JoinSpeedBps > 1 ? Session.FormatSize(Session.JoinSpeedBps) + "/s" : "—", Color.white),
   (T("Loading.Eta"), Session.JoinEtaSeconds >= 0 ? Session.FormatDuration(Session.JoinEtaSeconds) : "—", Color.white),
   (T("Loading.Elapsed"), Session.FormatDuration(Time.realtimeSinceStartup - whatSince), Color.white),
   (T("Loading.Received"), Session.FormatSize(Session.JoinReceivedAll), Color.white),
   (T("Loading.LastData"), Session.JoinSilentSeconds < 1 ? T("Loading.Now") : Session.FormatDuration(Session.JoinSilentSeconds), Session.JoinStalled ? Warn : Color.white),
  };
  float cw = r.width / 2f;
  for (int i = 0; i < rows.Count; i++) {
   var cell = new Rect(r.x + (i % 2) * cw, y + (i / 2) * 26f, cw - 10f, 24f);
   GUI.color = Subtle; Widgets.Label(new Rect(cell.x, cell.y, cell.width * 0.5f, 24f), rows[i].Item1);
   GUI.color = rows[i].Item3; Widgets.Label(new Rect(cell.x + cell.width * 0.5f, cell.y, cell.width * 0.5f, 24f), rows[i].Item2);
   GUI.color = Color.white;
  }
  y += 3 * 26f + 10f;
  GUI.color = Session.JoinStalled ? Warn : Subtle;
  string hint = Session.JoinStalled ? T("Loading.StalledHint") : T("Loading.Hint");
  float hh = Text.CalcHeight(hint, r.width);
  Widgets.Label(new Rect(r.x, y, r.width, hh), hint);
  GUI.color = Color.white;
  float by = panel.yMax - 22f - 32f;
  if (Widgets.ButtonText(new Rect(panel.center.x - 186f, by, 180f, 32f), T("Loading.Hide"))) LoadingScreen.Hide(what);
  if (Widgets.ButtonText(new Rect(panel.center.x + 6f, by, 180f, 32f), T("Loading.Leave")))
   Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(T("Loading.LeaveConfirm"), Session.Stop, true));
 }
}
}
