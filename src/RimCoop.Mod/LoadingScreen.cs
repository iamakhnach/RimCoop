using System;
using System.Globalization;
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

 /// <summary>Host, with each lobby state: what the game is busy with ("" nothing).</summary>
 internal static string HostBusy(string selectedSave) {
  if (!LongEventHandler.AnyEventNowOrWaiting) return "";
  string key = "";
  try {
   var ev = currentEvent?.GetValue(null);
   if (ev != null) key = AccessTools.Field(ev.GetType(), "eventTextKey")?.GetValue(ev) as string ?? "";
  } catch { key = ""; }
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

 public override void DoWindowContents(Rect rect) {
  windowRect = new Rect(0f, 0f, UI.screenWidth, UI.screenHeight);
  string what = LoadingScreen.Waiting(out string title, out string detail);
  if (what != lastWhat) { lastWhat = what; whatSince = Time.realtimeSinceStartup; }
  if (what.Length == 0) return;
  Widgets.DrawBoxSolid(rect, new Color(0.05f, 0.05f, 0.06f, 0.94f));

  float w = Math.Min(720f, rect.width - 80f);
  float x = (rect.width - w) / 2f, y = rect.height * 0.32f;
  int dots = (int)(Time.realtimeSinceStartup * 2f) % 4;
  Text.Font = GameFont.Medium; Text.Anchor = TextAnchor.UpperCenter;
  GUI.color = Accent;
  Widgets.Label(new Rect(x, y, w, 40f), title + new string('.', dots));
  GUI.color = Color.white;
  y += 48f;
  Text.Font = GameFont.Small;
  if (Session.JoinFraction >= 0f) { Widgets.FillableBar(new Rect(x + 40f, y, w - 80f, 16f), Session.JoinFraction); y += 26f; }
  if (detail.Length > 0) {
   GUI.color = Session.JoinStalled ? Warn : Subtle;
   float h = Text.CalcHeight(detail, w);
   Widgets.Label(new Rect(x, y, w, h), detail);
   GUI.color = Color.white;
   y += h + 10f;
  }
  GUI.color = Subtle;
  Widgets.Label(new Rect(x, y, w, 24f), T("Loading.Elapsed", Session.FormatDuration(Time.realtimeSinceStartup - whatSince)));
  y += 26f;
  float hh = Text.CalcHeight(T("Loading.Hint"), w);
  Widgets.Label(new Rect(x, y, w, hh), T("Loading.Hint"));
  GUI.color = Color.white;
  Text.Anchor = TextAnchor.UpperLeft;
  y += hh + 16f;
  if (Widgets.ButtonText(new Rect(rect.width / 2f - 186f, y, 180f, 32f), T("Loading.Hide"))) LoadingScreen.Hide(what);
  if (Widgets.ButtonText(new Rect(rect.width / 2f + 6f, y, 180f, 32f), T("Loading.Leave")))
   Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(T("Loading.LeaveConfirm"), Session.Stop, true));
 }
}
}
