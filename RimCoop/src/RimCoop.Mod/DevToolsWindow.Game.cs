using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// The game's own cheat actions inside the window's pages, each where it belongs (DevTools.GameSpots). Opening
/// one with a list of its own shows that list over the page, with a way back.
/// </summary>
internal sealed partial class DevToolsWindow {
 readonly Dictionary<Page, List<string>> gamePaths = new Dictionary<Page, List<string>>();
 readonly Dictionary<string, List<Def>> gameLists = new Dictionary<string, List<Def>>();
 readonly int[] sections = new int[Pages.Length];
 List<DevEntry>? gameRoot;
 List<Def>? gameLevel;
 Page gameShown;
 Map? gameMap;
 DevTools.CheatQuestion? choosing;

 List<string> GamePath {
  get {
   if (!gamePaths.TryGetValue(page, out var path)) gamePaths[page] = path = new List<string>();
   return path;
  }
 }

 /// <summary>The lists are read anew when the page or the map changes: the game's actions depend on both.</summary>
 void RefreshGame() {
  var map = VisibleMap;
  if (gameShown == page && gameMap == map) return;
  gameShown = page;
  gameMap = map;
  gameRoot = null;
  gameLevel = null;
  choosing = null;
  gameLists.Clear();
 }

 /// <summary>The game's actions of one spot, followed or preceded by the page's own entries.</summary>
 List<Def> GameList(string spot, IEnumerable<Def>? own = null, bool gameFirst = true) {
  if (gameLists.TryGetValue(spot, out var list)) return list;
  gameRoot ??= gameMap == null ? new List<DevEntry>() : DevTools.GameEntries(new List<string>());
  var game = gameRoot.Where(e => e.Spot == spot).Cast<Def>();
  var others = own ?? Enumerable.Empty<Def>();
  return gameLists[spot] = (gameFirst ? game.Concat(others) : others.Concat(game)).ToList();
 }

 /// <summary>A catalog that may hold the game's actions among the page's own entries.</summary>
 void GameCatalog(Rect r, IEnumerable<Def> source, Action<Def>? own = null, Func<Def, string>? ownAction = null, bool? enabled = null,
  Func<Def, bool>? available = null) =>
  Catalog(r, source,
   def => { if (def is DevEntry { Game: true } game) PickGame(game); else own?.Invoke(def); },
   def => def is DevEntry { Game: true } game ? T(game.Kind == "menu" ? "Dev.GameOpen" : "Dev.Apply") : ownAction?.Invoke(def) ?? "",
   enabled ?? (VisibleMap != null && CanRun),
   available: available == null ? null : def => def is DevEntry { Game: true } || available(def));

 int SectionBar(Rect r, string key, int count) {
  int index = (int)page;
  int next = Segments(r, sections[index], count, i => T(key + "." + i));
  if (next != sections[index]) scroll = Vector2.zero;
  return sections[index] = next;
 }

 /// <summary>Inside an action's own list: the way back, where we are, and the list.</summary>
 bool GameOverlay(Rect r) {
  var path = GamePath;
  if (choosing == null && path.Count == 0) return false;
  var names = (choosing != null ? choosing.Run.Path : path).Select(CheatNames.Of);
  if (Button(new Rect(r.x, r.y, 110f, 30f), "‹ " + T("Dev.GameBack"))) {
   if (choosing == null) path.RemoveAt(path.Count - 1);
   ShowGameLevel();
   return true;
  }
  Label(new Rect(r.x + 122f, r.y, r.width - 122f, 30f), string.Join("  ›  ", names), Color.white);
  gameLevel ??= gameMap == null ? new List<Def>() : DevTools.GameEntries(path).Cast<Def>().ToList();
  GameCatalog(Below(r, 39f), gameLevel);
  return true;
 }

 void ShowGameLevel() {
  choosing = null;
  gameLevel = null;
  queries[(int)page] = "";
  scroll = Vector2.zero;
 }

 /// <summary>A cheat of this player that asked for more: show its list, or aim for the point or rectangle.</summary>
 void TakeCheatQuestion() {
  if (DevTools.Question is not { } question) return;
  DevTools.Question = null;
  // The action that asked may still be aiming for its next use: stop that first.
  if (expanded.HasValue) {
   rearm = null;
   Find.Targeter.StopTargeting();
   windowRect = expanded.Value;
   expanded = null;
   closeOnCancel = true;
  }
  var run = question.Run;
  var map = VisibleMap;
  if (map == null || map.uniqueID != run.MapId) return;
  if (question.Kind == "list") {
   quick = false;
   RefreshGame();
   ShowGameLevel();
   choosing = question;
   gameLevel = question.Options.Select((option, i) => (Def)new DevEntry { Game = true, Kind = "choice", defName = i.ToString(), label = CheatNames.Of(option), Note = "" }).ToList();
  } else if (question.Kind == "rect")
   Aim(TargetingParameters.ForCell(), "Dev.AreaFirst", (t, current) => PickCorner(current, t.Cell, area => {
    run.Points = DevTools.Rectangle;
    run.First = new IntVec3(area.minX, 0, area.minZ);
    run.Second = new IntVec3(area.maxX, 0, area.maxZ);
    DevTools.SendCheat(run);
   }), repeat: false);
  else
   Aim(TargetingParameters.ForCell(), "Dev.PickCell", (t, _) => {
    run.Points = DevTools.OnePoint;
    run.First = run.Second = t.Cell;
    DevTools.SendCheat(run);
   }, repeat: false);
 }

 void PickGame(DevEntry entry) {
  var path = GamePath;
  if (choosing != null) {
   if (int.TryParse(entry.defName, out int index) && index < choosing.Options.Count) {
    var run = choosing.Run.Copy();
    run.Choices.Add((index, choosing.Options[index]));
    DevTools.SendCheat(run);
   }
   ShowGameLevel();
   return;
  }
  if (entry.Kind == "menu") {
   path.Add(entry.defName);
   ShowGameLevel();
   return;
  }
  RunGame(new List<string>(path) { entry.defName }, entry.Kind, entry.LabelCap.ToString());
 }

 /// <summary>One of the game's actions (not a list): aim or confirm as its kind asks, then send it.</summary>
 void RunGame(List<string> full, string kind, string label) {
  if (kind == "rect") Aim(TargetingParameters.ForCell(), "Dev.AreaFirst", (t, map) => PickCorner(map, t.Cell,
   area => DevTools.GameAction(full, map, new IntVec3(area.minX, 0, area.minZ), null, DevTools.Rectangle, new IntVec3(area.maxX, 0, area.maxZ))), repeat: false);
  else if (kind == "two") Aim(TargetingParameters.ForCell(), "Dev.GameFirst", (t, map) => {
   var first = t.Cell;
   Aim(TargetingParameters.ForCell(), DevTools.IsComplex(full) ? "Dev.GameSecondComplex" : "Dev.GameSecond", (second, current) => { if (current == map) DevTools.GameAction(full, map, first, null, DevTools.TwoPoints, second.Cell); }, repeat: false);
  }, repeat: false);
  else if (kind == "cell") Aim(TargetingParameters.ForCell(), "Dev.PickCell", (t, map) => DevTools.GameAction(full, map, t.Cell, null, DevTools.OnePoint));
  else if (kind == "pawn") Aim(TargetingParameters.ForPawns(), "Dev.PickPawn", (t, map) => { if (t.Thing is Pawn pawn) DevTools.GameAction(full, map, pawn.Position, pawn, DevTools.OnePoint); });
  else if (kind == "list") { if (VisibleMap is { } current) DevTools.GameAction(full, current, current.Center, null); }
  else Confirm(label, () => { if (VisibleMap is { } map) DevTools.GameAction(full, map, map.Center, null); });
 }
}
}
