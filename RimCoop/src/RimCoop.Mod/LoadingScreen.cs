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

 internal static bool WindowShown => window != null && Find.WindowStack != null && Find.WindowStack.IsOpen(window);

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

 const float HeaderH = 108f, Pad = 22f, ButtonH = 34f;

 static string HostName() => Session.Players.FirstOrDefault(p => p.Host)?.Name ?? T("RoleHost");

 /// <summary>The panel with its header band: the animation, the title and one line under it.</summary>
 static Rect Frame(Rect rect, float width, float height, LoadingMascot.Scene scene, string title, string subtitle) {
  var panel = new Rect((rect.width - width) / 2f, (rect.height - height) / 2f, width, height);
  Widgets.DrawBoxSolid(panel, new Color(0.075f, 0.075f, 0.09f));
  var head = new Rect(panel.x, panel.y, panel.width, HeaderH);
  Widgets.DrawBoxSolid(head, new Color(Accent.r, Accent.g, Accent.b, 0.09f));
  Widgets.DrawBoxSolid(new Rect(head.x, head.yMax - 2f, head.width, 2f), Accent);
  CoopUi.Panel(panel);
  LoadingMascot.Draw(new Rect(head.x + 14f, head.y + 10f, 140f, HeaderH - 22f), scene);
  float x = head.x + 168f, w = head.xMax - Pad - x;
  string dots = new string('.', (int)(Time.realtimeSinceStartup * 2f) % 4);
  Text.Font = GameFont.Medium;
  Widgets.Label(new Rect(x, head.y + 28f, w, 34f), (title.TrimEnd('…') + dots).Truncate(w));
  Text.Font = GameFont.Small; GUI.color = Subtle;
  Widgets.Label(new Rect(x, head.y + 62f, w, 24f), subtitle.Truncate(w));
  GUI.color = Color.white;
  return new Rect(panel.x + Pad, head.yMax, panel.width - 2f * Pad, panel.yMax - head.yMax - Pad);
 }

 /// <summary>A moving stripe: something is going on, with no share to show.</summary>
 static void Busy(Rect bar) {
  Widgets.DrawBoxSolid(bar, new Color(1f, 1f, 1f, 0.07f));
  float t = (Time.realtimeSinceStartup * 0.5f) % 1.3f - 0.3f;
  var seg = new Rect(bar.x + bar.width * Mathf.Clamp01(t), bar.y, 0f, bar.height);
  seg.xMax = bar.x + bar.width * Mathf.Clamp01(t + 0.3f);
  if (seg.width > 0f) Widgets.DrawBoxSolid(seg, new Color(Accent.r, Accent.g, Accent.b, 0.7f));
 }

 void Buttons(Rect body, string what, string stay, bool primary) {
  float w = 200f, y = body.yMax - ButtonH;
  var left = new Rect(body.center.x - w - 6f, y, w, ButtonH);
  bool hide = primary ? CoopUi.PrimaryButton(left, stay) : Widgets.ButtonText(left, stay);
  if (hide) LoadingScreen.Hide(what);
  if (CoopUi.DangerButton(new Rect(body.center.x + 6f, y, w, ButtonH), T("Loading.Leave")))
   Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(T("Loading.LeaveConfirm"), Session.Stop, true));
 }

 /// <summary>The host is setting up a new colony and chose not to show it: a calm screen instead of the setup pages.</summary>
 void DrawSetupStub(Rect rect, string what) {
  var body = Frame(rect, Math.Min(620f, rect.width - 60f), 330f, LoadingMascot.Scene.World,
   T("Loading.Setup"), T("Loading.Joining", HostName()));
  float y = body.y + 22f;
  Text.Anchor = TextAnchor.UpperCenter;
  string line = T("Loading.SetupText", HostName().Colorize(Accent));
  float lh = Text.CalcHeight(line, body.width);
  Widgets.Label(new Rect(body.x, y, body.width, lh), line);
  y += lh + 20f;
  Busy(new Rect(body.x + 40f, y, body.width - 80f, 8f));
  y += 24f;
  GUI.color = Subtle; Text.Font = GameFont.Tiny;
  Widgets.Label(new Rect(body.x, y, body.width, 36f), T("Loading.SetupHint"));
  Text.Font = GameFont.Small; GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft;
  Buttons(body, what, T("Loading.SetupChat"), true);
 }

 /// <summary>The four steps of a join as numbered marks on a line, the current one lit.</summary>
 static void Steps(Rect r, string[] steps, int current) {
  float w = r.width / steps.Length;
  for (int i = 0; i < steps.Length; i++) {
   float cx = r.x + w * i + w / 2f;
   if (i > 0) Widgets.DrawBoxSolid(new Rect(cx - w + 18f, r.y + 12f, w - 36f, 2f), i <= current ? Good : new Color(1f, 1f, 1f, 0.12f));
   var mark = new Rect(cx - 13f, r.y, 26f, 26f);
   Widgets.DrawBoxSolid(mark, i < current ? new Color(0.27f, 0.45f, 0.24f) : i == current ? new Color(0.55f, 0.40f, 0.18f) : new Color(1f, 1f, 1f, 0.07f));
   GUI.color = i == current ? Accent : new Color(1f, 1f, 1f, 0.18f);
   Widgets.DrawBox(mark);
   Text.Anchor = TextAnchor.MiddleCenter;
   GUI.color = i <= current ? Color.white : Subtle;
   Widgets.Label(mark, i < current ? "✓" : (i + 1).ToString(CultureInfo.InvariantCulture));
   Text.Font = GameFont.Tiny; Text.Anchor = TextAnchor.UpperCenter;
   GUI.color = i == current ? Color.white : Subtle;
   Widgets.Label(new Rect(r.x + w * i + 2f, r.y + 30f, w - 4f, r.height - 30f), steps[i]);
   Text.Font = GameFont.Small; Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white;
  }
 }

 public override void DoWindowContents(Rect rect) {
  windowRect = new Rect(0f, 0f, UI.screenWidth, UI.screenHeight);
  string what = LoadingScreen.Waiting(out string title, out _);
  if (what != lastWhat) { lastWhat = what; whatSince = Time.realtimeSinceStartup; }
  if (what.Length == 0) return;
  // Opaque: nothing of the menu behind (a Steam message box, the lobby) shows through.
  Widgets.DrawBoxSolid(rect, new Color(0.035f, 0.035f, 0.045f, 1f));
  if (what == "setup") { DrawSetupStub(rect, what); return; }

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
  var body = Frame(rect, Math.Min(680f, rect.width - 60f), 488f, scene, title, T("Loading.Joining", HostName()));
  float y = body.y + 18f;

  // The steps: the host's work, the host saving the colony, the download, loading it here.
  int current = what != "colony" && stage != Session.JoinStep.Downloading && stage != Session.JoinStep.Loading ? 0
   : stage == Session.JoinStep.Downloading ? 2 : stage == Session.JoinStep.Loading ? 3 : 1;
  string[] steps = { T(what == "colony" ? "Loading.StepHostDone" : "Loading.StepHost"), T("Loading.StepSave"), T("Loading.StepDownload"), T("Loading.StepLoad") };
  Steps(new Rect(body.x, y, body.width, 62f), steps, current);
  y += 72f;

  // The bar: the real share while downloading, a moving stripe otherwise.
  var bar = new Rect(body.x, y, body.width, 14f);
  if (stage == Session.JoinStep.Downloading && Session.JoinTotal > 0) {
   float f = Mathf.Clamp01((float)Session.JoinGot / Session.JoinTotal);
   var track = new Rect(bar.x, bar.y, bar.width - 56f, bar.height);
   Widgets.DrawBoxSolid(track, new Color(1f, 1f, 1f, 0.07f));
   Widgets.DrawBoxSolid(new Rect(track.x, track.y, track.width * f, track.height), new Color(0.42f, 0.68f, 0.36f));
   Text.Anchor = TextAnchor.MiddleRight;
   Widgets.Label(new Rect(track.xMax, bar.y - 6f, 56f, 26f), ((int)(f * 100f)) + "%");
   Text.Anchor = TextAnchor.UpperLeft;
  } else Busy(bar);
  y += 28f;

  // The numbers, as tiles.
  var rows = new List<(string, string, Color)> {
   (T("Loading.Downloaded"), Session.JoinTotal > 0 ? Session.FormatSize(Session.JoinGot) + " / " + Session.FormatSize(Session.JoinTotal) : "—", Color.white),
   (T("Loading.Speed"), Session.JoinSpeedBps > 1 ? Session.FormatSize(Session.JoinSpeedBps) + "/s" : "—", Color.white),
   (T("Loading.Eta"), Session.JoinEtaSeconds >= 0 ? Session.FormatDuration(Session.JoinEtaSeconds) : "—", Color.white),
   (T("Loading.Elapsed"), Session.FormatDuration(Time.realtimeSinceStartup - whatSince), Color.white),
   (T("Loading.Received"), Session.FormatSize(Session.JoinReceivedAll), Color.white),
   (T("Loading.LastData"), Session.JoinSilentSeconds < 1 ? T("Loading.Now") : Session.FormatDuration(Session.JoinSilentSeconds), Session.JoinStalled ? Warn : Color.white),
  };
  float cw = (body.width - 12f) / 3f;
  for (int i = 0; i < rows.Count; i++) {
   var tile = new Rect(body.x + (i % 3) * (cw + 6f), y + (i / 3) * 58f, cw, 52f);
   CoopUi.Panel(tile);
   Text.Anchor = TextAnchor.UpperCenter;
   GUI.color = rows[i].Item3;
   Widgets.Label(new Rect(tile.x, tile.y + 6f, tile.width, 24f), rows[i].Item2.Truncate(tile.width - 6f));
   Text.Font = GameFont.Tiny; GUI.color = Subtle;
   Widgets.Label(new Rect(tile.x, tile.y + 31f, tile.width, 18f), rows[i].Item1.Truncate(tile.width - 6f));
   Text.Font = GameFont.Small; Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white;
  }
  y += 2 * 58f + 8f;

  GUI.color = Session.JoinStalled ? Warn : Subtle;
  Text.Anchor = TextAnchor.UpperCenter;
  Widgets.Label(new Rect(body.x, y, body.width, body.yMax - ButtonH - 6f - y), Session.JoinStalled ? T("Loading.StalledHint") : T("Loading.Hint"));
  Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white;
  Buttons(body, what, T("Loading.Hide"), false);
 }
}
}
