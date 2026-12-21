#if RIMCOOP_QA
using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// qa/run.sh --setup: the host opens a lobby, waits for the guest, starts a new colony and walks through
/// every setup page (scenario, storyteller, world, site, ideoligion with Ideology, pawns), randomizes a
/// pawn on the last page and stops there. The guest reports whether it shows each page as the game's
/// own window (SetupMirror) and whether its pawns are the host's, and takes a screenshot of each page:
///   [RimCoop QA SETUP HOST] page=… pawns=…
///   [RimCoop QA SETUP GUEST] page=… native=… pawns=…
///   [RimCoop QA SETUP DONE] scenario=1 storyteller=1 world=1 site=1 pawns=1 lastPawns=…
/// </summary>
static class QaSetupMirror {
 static readonly bool host = GenCommandLine.CommandLineArgPassed("rimcoopqasetuphost");
 static readonly bool guest = GenCommandLine.CommandLineArgPassed("rimcoopqasetupguest");
 /// <summary>-rimcoopqasetupstart: the host also presses Start on the pawns page; the guest reports how long the colony took to reach it.</summary>
 static readonly bool start = GenCommandLine.CommandLineArgPassed("rimcoopqasetupstart");
 static float doneAt = -1f;
 /// <summary>-rimcoopqapreview: on the site page the host opens the tile map preview and stays 60 s (a page that moves on by itself shows in the QA PAGE trace).</summary>
 static readonly bool preview = GenCommandLine.CommandLineArgPassed("rimcoopqapreview");
 static bool previewed;
 /// <summary>-rimcoopqaholdsite: the host stops on the starting site page (for clicking by hand).</summary>
 static readonly bool holdSite = GenCommandLine.CommandLineArgPassed("rimcoopqaholdsite");
 static bool started2;
 static float next, pageSince, joinedAt = -1f, started = -1f;
 static string lastPage = "";
 static int stage;
 static bool randomized, hostShot;
 static Window? peeked;
 static readonly HashSet<string> peekedPages = new HashSet<string>();

 internal static void Update() {
  if (host) Host();
  if (guest) Guest();
 }

 static Page? TopPage => Find.WindowStack?.Windows.LastOrDefault(w => w is Page) as Page;

 static string Names(IEnumerable<Pawn>? pawns) => pawns == null ? "" : string.Join("|", pawns.Select(p => p?.Name?.ToStringFull ?? "?"));

 static void Host() {
  float now = Time.realtimeSinceStartup;
  if (Current.ProgramState != ProgramState.Entry || LongEventHandler.AnyEventNowOrWaiting) return;
  if (!Session.Hosting) { Session.Host("127.0.0.1", QaLockstepSmoke.Port, "654321"); Log.Message("[RimCoop QA] autohost listening on " + QaLockstepSmoke.Port + " (setup)"); return; }
  if (Session.Players.Count < 2) return;
  if (joinedAt < 0) { joinedAt = now; return; }
  if (stage == 0) { if (now - joinedAt < 8f) return; Session.CreateNewLobbyGame(); stage = 1; pageSince = now; return; }
  var page = TopPage;
  string type = page?.GetType().FullName ?? "";
  if (type != lastPage) { lastPage = type; pageSince = now; Log.Message("[RimCoop QA SETUP HOST] page=" + type); }
  if (now < next) return;
  next = now + 2f;
  if (page == null) return;
  if (page is Page_ConfigureStartingPawns) {
   // -rimcoopqashot on the host: one screenshot of the pawns page with the co-op lobby panel.
   if (!hostShot && now - pageSince > 20f && GenCommandLine.TryGetCommandLineArg("rimcoopqashot", out string shotFile)) { hostShot = true; ScreenCapture.CaptureScreenshot(shotFile); Log.Message("[RimCoop QA SETUP HOST] screenshot " + shotFile); }
   var pawns = Find.GameInitData.startingAndOptionalPawns;
   if (!randomized && now - pageSince > 12f) { randomized = true; StartingPawnUtility.RandomizePawn(0); Log.Message("[RimCoop QA SETUP HOST] randomized pawn 0"); }
   if (start && randomized && !started2 && now - pageSince > 45f) {
    started2 = true;
    Log.Message("[RimCoop QA SETUP HOST] starting the colony");
    try { AccessTools.Method(typeof(Page), "DoNext").Invoke(page, null); } catch (Exception e) { Log.Error("[RimCoop QA SETUP HOST] could not start: " + e.GetBaseException()); }
   }
   Log.Message("[RimCoop QA SETUP HOST] page=" + type + " pawns=" + Names(pawns));
   return;
  }
  if (holdSite && page is Page_SelectStartingSite) { if (!Find.WorldInterface.SelectedTile.Valid) Find.WorldInterface.SelectedTile = TileFinder.RandomStartingTile(); return; }
  if (preview && page is Page_SelectStartingSite) {
   if (!Find.WorldInterface.SelectedTile.Valid) { Find.WorldInterface.SelectedTile = TileFinder.RandomStartingTile(); return; }
   if (!previewed && now - pageSince > 6f) { previewed = true; Log.Message("[RimCoop QA SETUP HOST] opening the tile preview at " + now.ToString("F1")); MapReroll.OpenPreview(Find.WorldInterface.SelectedTile); }
   if (now - pageSince < 60f) return;
  }
  // A drop-down menu and a window the guest cannot rebuild: it must receive them as text.
  if ((page is Page_SelectStoryteller || page is Page_CreateWorldParams) && now - pageSince > 4f && peekedPages.Add(type)) {
   peeked = page is Page_SelectStoryteller
    ? new FloatMenu(new List<FloatMenuOption> { new FloatMenuOption("QA menu one", null), new FloatMenuOption("QA menu two", null) }) { vanishIfMouseDistant = false }
    : (Window)new Dialog_MessageBox("QA window text");
   Find.WindowStack.Add(peeked);
  }
  if (peeked != null && now - pageSince > 11f) { Find.WindowStack.TryRemove(peeked, false); peeked = null; }
  // Each page stays 14 s so the guest can look at it, then the host moves on.
  if (now - pageSince < 14f) return;
  if (page is Page_SelectStartingSite && !Find.WorldInterface.SelectedTile.Valid) { Find.WorldInterface.SelectedTile = TileFinder.RandomStartingTile(); return; }
  if (page is Page_SelectScenario && AccessTools.Field(typeof(Page_SelectScenario), "curScen").GetValue(page) == null) return;
  // The storyteller page needs a difficulty before Next works: the default one (as a player would pick).
  if (page is Page_SelectStoryteller && AccessTools.Field(typeof(Page_SelectStoryteller), "difficulty").GetValue(page) == null) {
   var def = DefDatabase<DifficultyDef>.AllDefsListForReading.FirstOrDefault(d => d.defName == "Rough") ?? DefDatabase<DifficultyDef>.AllDefsListForReading.First(d => !d.isCustom);
   AccessTools.Field(typeof(Page_SelectStoryteller), "difficulty").SetValue(page, def);
   AccessTools.Field(typeof(Page_SelectStoryteller), "difficultyValues").SetValue(page, new Difficulty(def));
   Log.Message("[RimCoop QA SETUP HOST] difficulty " + def.defName);
  }
  if (page is Page_SelectStoryteller && !Find.GameInitData.permadeathChosen) {
   Find.GameInitData.permadeath = false;
   Find.GameInitData.permadeathChosen = true;
  }
  try {
   if ((bool)AccessTools.Method(typeof(Page), "CanDoNext").Invoke(page, null)) AccessTools.Method(typeof(Page), "DoNext").Invoke(page, null);
   pageSince = now;
  } catch (Exception e) { Log.Error("[RimCoop QA SETUP HOST] could not go on from " + type + ": " + e.GetBaseException()); pageSince = now + 30f; }
 }

 static readonly Dictionary<string, bool> seen = new Dictionary<string, bool>();
 static readonly HashSet<string> shot = new HashSet<string>();
 static string lastPawns = "";
 static float pawnsSince = -1f;

 static void Guest() {
  float now = Time.realtimeSinceStartup;
  if (started < 0) started = now;
  if (now < next) return;
  next = now + 2f;
  var state = Session.Lobby;
  string hostPage = state?.PageType ?? "";
  bool native = SetupMirror.Active && SetupMirror.MirrorType == hostPage;
  string pawns = native && hostPage == "RimWorld.Page_ConfigureStartingPawns" ? Names(Current.Game?.InitData?.startingAndOptionalPawns) : "";
  Log.Message("[RimCoop QA SETUP GUEST] page=" + hostPage + " native=" + native + " note=" + SetupMirror.StatusNote + " overlay=" + (state?.Overlay ?? "") + (pawns.Length > 0 ? " pawns=" + pawns : ""));
  if (hostPage.Length > 0) { seen.TryGetValue(hostPage, out bool was); seen[hostPage] = was || native; }
  if (native && shot.Add(hostPage) && GenCommandLine.TryGetCommandLineArg("rimcoopqashot", out string path))
   ScreenCapture.CaptureScreenshot(path.Replace(".png", "-" + hostPage.Replace("RimWorld.", "") + ".png"));
  if (preview && native && hostPage == "RimWorld.Page_SelectStartingSite") GuestPreview(now);
  // The pawns page: after the host has randomized a pawn (12 s in), the guest's names must be the host's (run.sh compares them).
  if (pawns.Length > 0) { lastPawns = pawns; if (pawnsSince < 0) pawnsSince = now; }
  bool Seen(string t) => seen.TryGetValue("RimWorld." + t, out bool v) && v;
  bool done = pawnsSince >= 0 && now - pawnsSince > 30f;
  if (done || now - started > 540f) {
   Log.Message("[RimCoop QA SETUP DONE] scenario=" + B(Seen("Page_SelectScenario")) + " storyteller=" + B(Seen("Page_SelectStoryteller")) + " world=" + B(Seen("Page_CreateWorldParams"))
    + " site=" + B(Seen("Page_SelectStartingSite")) + (ModsConfig.IdeologyActive ? " ideo=" + B(Seen("Page_ChooseIdeoPreset")) : "") + " pawns=" + B(Seen("Page_ConfigureStartingPawns")) + " lastPawns=" + lastPawns);
   next = start ? now + 2f : float.MaxValue;
   if (doneAt < 0) doneAt = now;
  }
  // -rimcoopqasetupstart: wait for the shared game after the host pressed Start.
  if (start && doneAt >= 0) {
   if (Session.CurrentStage == Session.Stage.Playing) { Log.Message("[RimCoop QA SETUP STARTED] seconds=" + (int)(now - doneAt) + " detail=" + Session.JoinDetail.Replace('\n', ' ')); next = float.MaxValue; start2Done = true; }
   else Log.Message("[RimCoop QA SETUP WAIT] stage=" + Session.CurrentStage + " busy=" + (state?.Busy ?? "") + " detail=" + Session.JoinDetail.Replace('\n', ' '));
  }
 }
 static bool start2Done;

 // -rimcoopqapreview on the guest: on the copied site page it selects a tile of its own, presses the bar's
 // "Preview the tile's map" (as a player would), and takes screenshots of the bar and of the preview window.
 static float siteSince = -1f;
 static int previewStep;
 static void GuestPreview(float now) {
  if (siteSince < 0) siteSince = now;
  string shotPath = GenCommandLine.TryGetCommandLineArg("rimcoopqashot", out string p) ? p : "";
  void Shot(string name) { if (shotPath.Length > 0) ScreenCapture.CaptureScreenshot(shotPath.Replace(".png", "-" + name + ".png")); }
  if (previewStep == 0 && now - siteSince > 6f) {
   previewStep = 1;
   // A land tile next to the host's (the guest's copy of the planet is the host's), else any settleable one.
   var grid = Find.WorldGrid;
   var near = new List<PlanetTile>();
   int hostTile = Session.Lobby?.SelectedTile ?? -1;
   if (hostTile >= 0 && hostTile < grid.TilesCount) grid.GetTileNeighbors((PlanetTile)hostTile, near);
   bool Land(PlanetTile t) => grid[t] != null && !grid[t].WaterCovered && grid[t].hilliness != Hilliness.Impassable;
   var pick = PlanetTile.Invalid;
   foreach (var t in near) if (!pick.Valid && Land(t)) pick = t;
   if (!pick.Valid) for (int i = 0; i < grid.TilesCount && !pick.Valid; i += 97) if (Land((PlanetTile)i)) pick = (PlanetTile)i;
   Find.WorldInterface.SelectedTile = pick;
   Find.WorldCameraDriver.JumpTo(Find.WorldInterface.SelectedTile);
   Log.Message("[RimCoop QA SETUP GUEST] selected tile " + Find.WorldInterface.SelectedTile + " for the preview");
  } else if (previewStep == 1 && now - siteSince > 10f) {
   previewStep = 2;
   Shot("guest-bar");
   var tile = Find.WorldInterface.SelectedTile;
   MapReroll.OpenPreview(tile);
   Log.Message("[RimCoop QA SETUP GUEST] preview opened=" + Find.WindowStack.IsOpen<TilePreviewWindow>() + " tile=" + tile);
  } else if (previewStep == 2 && now - siteSince > 20f) {
   previewStep = 3;
   Shot("guest-preview");
   Log.Message("[RimCoop QA SETUP GUEST PREVIEW] window=" + (Find.WindowStack.IsOpen<TilePreviewWindow>() ? "open" : "closed"));
  }
 }

 static string B(bool v) => v ? "1" : "0";
}
}
#endif
