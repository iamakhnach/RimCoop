using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// Pinned cheats, as in the game's developer palette: every cheat of the window has a pin, and the pinned ones are
/// run from the small panel on the screen (<see cref="DevPanelWindow"/>). A pin is one string in this player's
/// settings ("thing|Steel|75", "tool|heal", "flag|unlimitedPower"); running it does what the window's own button does.
/// </summary>
internal sealed partial class DevToolsWindow {
 internal const int MaxPins = 30;
 const char PathSeparator = '¦';
 const float PinSize = 24f;

 /// <summary>Opened by a pin only to aim: it closes when the aiming ends.</summary>
 bool quick;

 static Texture2D? pinOn, pinOff;

 static List<string> Pins => RimCoopSettings.Current.devPins;

 internal static void Unpin(string id) {
  if (Pins.Remove(id)) RimCoopSettings.Current.Write();
 }

 internal static void MovePinUp(int index) {
  if (index <= 0 || index >= Pins.Count) return;
  (Pins[index - 1], Pins[index]) = (Pins[index], Pins[index - 1]);
  RimCoopSettings.Current.Write();
 }

 static void PinButton(Rect r, string id) {
  bool pinned = Pins.Contains(id);
  pinOn ??= ContentFinder<Texture2D>.Get("UI/Developer/Pin", false) ?? BaseContent.WhiteTex;
  pinOff ??= ContentFinder<Texture2D>.Get("UI/Developer/Pin-Outline", false) ?? BaseContent.WhiteTex;
  var icon = new Rect(r.center.x - 9f, r.center.y - 9f, 18f, 18f);
  TooltipHandler.TipRegion(r, T(pinned ? "Dev.PinRemove" : "Dev.PinAdd"));
  if (!Widgets.ButtonImage(icon, pinned ? pinOn : pinOff, pinned ? Color.white : CoopUi.Subtle)) return;
  if (pinned) { Unpin(id); return; }
  if (Pins.Count >= MaxPins) {
   Messages.Message(CoopUi.T("Dev.PinFull", MaxPins), MessageTypeDefOf.RejectInput, false);
   return;
  }
  Pins.Add(id);
  RimCoopSettings.Current.Write();
  if (!RimCoopSettings.Current.devPanel) Messages.Message(T("Dev.PinPanelOff"), MessageTypeDefOf.SilentInput, false);
 }

 /// <summary>The pin of a catalog row; null: the row cannot be pinned (a choice asked for by a running cheat).</summary>
 string? PinOf(Def def) {
  switch (def) {
   case DevEntry { Game: true } game:
    if (choosing != null || game.Kind == "choice") return null;
    return "game|" + game.Kind + "|" + string.Join(PathSeparator.ToString(), new List<string>(GamePath) { game.defName });
   case DevEntry entry when page == Page.Effects: return "effect|" + entry.Kind + "|" + entry.defName + "|" + Radii[radiusIndex];
   case DevEntry entry when page == Page.Minds: return "mind|" + entry.Kind + "|" + entry.defName;
   case ThingDef thing:
    int count = int.TryParse(countText, out int typed) ? Mathf.Clamp(typed, 1, DevTools.MaxCountFor(thing)) : 1;
    return "thing|" + thing.defName + "|" + count;
   case PawnKindDef kind: return "pawn|" + kind.defName + "|" + faction;
   case IncidentDef incident: return "event|" + incident.defName;
   case ResearchProjectDef project: return "research|" + project.defName;
   default: return null;
  }
 }

 /// <summary>The switch a pin stands for (the panel draws it as a checkbox): its state, or null for an action.</summary>
 internal static bool? PinState(string id) {
  if (id == "god") return DebugSettings.godMode;
  if (!id.StartsWith("flag|", StringComparison.Ordinal)) return null;
  int flag = Array.FindIndex(DevTools.Flags, f => f.Name == id.Substring(5));
  return flag < 0 ? (bool?)null : DevTools.FlagOn(flag);
 }

 /// <summary>The name of a pinned cheat. A pin of a mod that is not loaded any more keeps its raw name.</summary>
 internal static string PinLabel(string id) {
  var p = id.Split(new[] { '|' }, 3);
  string a = p.Length > 1 ? p[1] : "", b = p.Length > 2 ? p[2] : "";
  switch (p[0]) {
   case "god": return T("Dev.GodMode");
   case "flag": return T("Dev.Flag." + a);
   case "tool": return Tools.TryGetValue(a, out var key) ? T(key) : a;
   case "finish": return T(a == "all" ? "Dev.AllResearch" : "Dev.FinishResearch");
   case "thing": return Named<ThingDef>(a) + (b == "1" ? "" : " ×" + b);
   case "pawn": return Named<PawnKindDef>(a) + (int.TryParse(b, out int f) && f > 0 && f < Factions.Length ? " (" + T(Factions[f]) + ")" : "");
   case "event": return Named<IncidentDef>(a);
   case "research": return Named<ResearchProjectDef>(a);
   case "game": return string.Join(" › ", b.Split(PathSeparator).Select(CheatNames.Of));
   case "effect": {
    var rest = b.Split('|');
    var entry = DevTools.Effects.FirstOrDefault(e => e.Kind == a && e.defName == rest[0]);
    return (entry?.LabelCap.ToString() ?? rest[0]) + (rest.Length > 1 ? " · " + CoopUi.T("Dev.Radius", rest[1]) : "");
   }
   case "mind": return MindEntry(a, b)?.LabelCap.ToString() ?? b;
   default: return id;
  }
 }

 static string Named<T>(string defName) where T : Def => DefDatabase<T>.GetNamedSilentFail(defName)?.LabelCap.ToString() ?? defName;

 static DevEntry? MindEntry(string kind, string name) =>
  DevTools.MentalStates.Concat(DevTools.Inspirations).Concat(DevTools.Ideos).FirstOrDefault(e => e.Kind == kind && e.defName == name);

 /// <summary>The window's own tools that act on the map, with their names.</summary>
 static readonly Dictionary<string, string> Tools = new Dictionary<string, string> {
  { "heal", "Dev.Heal" }, { "tend", "Dev.TendBleeding" }, { "needs", "Dev.RestoreNeeds" }, { "wound", "Dev.Wound" },
  { "disease", "Dev.Disease" }, { "resurrect", "Dev.Resurrect" }, { "repair", "Dev.Repair" }, { "teleport", "Dev.Teleport" },
  { "ignite", "Dev.Ignite" }, { "extinguish", "Dev.Extinguish" }, { "grow", "Dev.GrowPlants" }, { "weather", "Dev.Weather" },
  { "area", "Dev.AreaOpen" }, { "kill", "Dev.Kill" }, { "destroy", "Dev.Destroy" },
 };

 void RunTool(string tool) {
  switch (tool) {
   case "heal": case "tend": case "needs": TargetThing(tool, true); break;
   case "repair": TargetThing(tool, false); break;
   case "kill": TargetThing(tool, true, true); break;
   case "destroy": TargetThing(tool, false, true); break;
   case "wound": ChooseWound(); break;
   case "disease": ChooseDisease(); break;
   case "resurrect": PickCorpse(); break;
   case "teleport": PickTeleport(); break;
   case "ignite": Aim(TargetingParameters.ForCell(), "Dev.PickCell", (t, map) => DevTools.Ignite(t.Cell, map)); break;
   case "extinguish": Aim(TargetingParameters.ForCell(), "Dev.PickCell", (t, map) => DevTools.Extinguish(t.Cell, map)); break;
   case "grow": Aim(TargetingParameters.ForCell(), "Dev.PickCell", (t, map) => DevTools.GrowPlants(t.Cell, map)); break;
   case "weather": if (VisibleMap is { } current) ChooseWeather(current); break;
   case "area": ChooseAreaAction(); break;
  }
 }

 /// <summary>A click on the panel: the open window does it, or a window that shows up only to aim.</summary>
 internal static void RunPinned(string id) {
  if (!CanRun) {
   Messages.Message(T("Dev.Unavailable"), MessageTypeDefOf.RejectInput, false);
   return;
  }
  var p = id.Split(new[] { '|' }, 3);
  bool anywhere = p[0] == "god" || p[0] == "flag" || p[0] == "finish" || p[0] == "research";
  if (!anywhere && VisibleMap == null) {
   Messages.Message(T("Dev.NeedVisibleMap"), MessageTypeDefOf.RejectInput, false);
   return;
  }
  var window = Find.WindowStack.WindowOfType<DevToolsWindow>() ?? new DevToolsWindow { quick = true };
  window.StopAim();
  window.RunPin(p[0], p.Length > 1 ? p[1] : "", p.Length > 2 ? p[2] : "", id);
 }

 void RunPin(string kind, string a, string b, string id) {
  switch (kind) {
   case "god": DevTools.SetGodMode(!DebugSettings.godMode); return;
   case "flag":
    int flag = Array.FindIndex(DevTools.Flags, f => f.Name == a);
    if (flag >= 0) { DevTools.SetFlag(flag, !DevTools.FlagOn(flag)); return; }
    break;
   case "tool": RunTool(a); return;
   case "finish":
    if (a == "all") Confirm(T("Dev.AllResearch"), () => DevTools.FinishResearch(true));
    else if (Find.ResearchManager.GetProject() is { } project) DevTools.FinishResearch(project);
    else Messages.Message(T("Dev.NoResearch"), MessageTypeDefOf.RejectInput, false);
    return;
   case "thing":
    if (DefDatabase<ThingDef>.GetNamedSilentFail(a) is { } thing && int.TryParse(b, out int count)) {
     Aim(TargetingParameters.ForCell(), "Dev.PickCell", (t, map) => DevTools.SpawnThing(thing, count, t.Cell, map));
     return;
    }
    break;
   case "pawn":
    if (DefDatabase<PawnKindDef>.GetNamedSilentFail(a) is { } pawnKind && int.TryParse(b, out int side)) {
     Aim(TargetingParameters.ForCell(), "Dev.PickCell", (t, map) => DevTools.SpawnPawn(pawnKind, side, t.Cell, map));
     return;
    }
    break;
   case "event":
    if (DefDatabase<IncidentDef>.GetNamedSilentFail(a) is { } incident && VisibleMap is { } eventMap) {
     Confirm(incident.LabelCap, () => DevTools.RunIncident(incident, eventMap));
     return;
    }
    break;
   case "research":
    if (DefDatabase<ResearchProjectDef>.GetNamedSilentFail(a) is { } research) {
     if (research.IsFinished) Messages.Message(T("Dev.AlreadyFinished"), MessageTypeDefOf.RejectInput, false);
     else Confirm(research.LabelCap, () => DevTools.FinishResearch(research));
     return;
    }
    break;
   case "effect": {
    var rest = b.Split('|');
    if (rest.Length == 2 && int.TryParse(rest[1], out int radius)) {
     Aim(TargetingParameters.ForCell(), "Dev.PickCell", (t, map) => DevTools.Effect(a, rest[0], t.Cell, map, radius));
     return;
    }
    break;
   }
   case "mind":
    if (MindEntry(a, b) is { } mind) { PickMind(mind); return; }
    break;
   case "game": {
    var path = b.Split(PathSeparator).ToList();
    if (a == "menu") { OpenGameList(path); return; }
    RunGame(path, a, CheatNames.Of(path[path.Count - 1]));
    return;
   }
  }
  Messages.Message(CoopUi.T("Dev.PinMissing", PinLabel(id)), MessageTypeDefOf.RejectInput, false);
 }

 /// <summary>A pinned list of the game: the window opens inside it.</summary>
 void OpenGameList(List<string> path) {
  quick = false;
  if (!Find.WindowStack.Windows.Contains(this)) Find.WindowStack.Add(this);
  RefreshGame();
  gamePaths[page] = path;
  ShowGameLevel();
 }

 /// <summary>Stops a running aim and gives the window its size back.</summary>
 void StopAim() {
  if (!expanded.HasValue) return;
  rearm = null;
  Find.Targeter.StopTargeting();
  windowRect = expanded.Value;
  expanded = null;
  closeOnCancel = true;
 }

 /// <summary>A shared cheat asked this player for more while no window is open: show one to take the question.</summary>
 internal static void ShowQuestion() {
  if (DevTools.Question is not { } question || Find.WindowStack.WindowOfType<DevToolsWindow>() != null) return;
  Find.WindowStack.Add(new DevToolsWindow { quick = question.Kind != "list" });
 }
}
}
