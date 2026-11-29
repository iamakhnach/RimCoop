using System;
using System.Collections.Generic;
using System.Linq;
using RimCoop.Core;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// Developer tools that work in a co-op game: a chosen set of the game's debug actions, each one a shared
/// command ("dev.*", a ModSupport command) that every player runs at the same tick, so the worlds stay
/// the same. The game's own debug menu stays off in co-op (its actions change one copy of the world).
///
/// Who may use them is the host's choice (<see cref="RimCoopSettings.devTools"/>): off, the host only
/// (default) or every player. The host refuses guests' dev commands unless "every player" is chosen
/// (<see cref="GuestMay"/>, checked where guest commands arrive). Without a session the tools work in
/// single player too.
///
/// God mode (<see cref="DebugSettings.godMode"/>) is one flag for the whole game: it is switched by a
/// command (everyone at the same tick) and is off at the start of every session.
/// </summary>
internal static class DevTools {
 internal const int Off = 0, HostOnly = 1, Everyone = 2;
 const string Prefix = "dev.";

 internal static void Register() {
  ModSupport.Register(Prefix + "god", c => { DebugSettings.godMode = c.Z == 1; Tell(c, c.Z == 1 ? "Dev.GodOn" : "Dev.GodOff"); return null; });
  ModSupport.Register(Prefix + "research", ApplyResearch);
  ModSupport.Register(Prefix + "thing", ApplySpawnThing);
  ModSupport.Register(Prefix + "pawn", ApplySpawnPawn);
  ModSupport.Register(Prefix + "target", ApplyTarget);
  ModSupport.Register(Prefix + "teleport", ApplyTeleport);
  ModSupport.Register(Prefix + "incident", ApplyIncident);
 }

 /// <summary>Host: may this guest command run? Only dev commands are limited, and only by the host's setting.</summary>
 internal static bool GuestMay(Intent c) =>
  c.Action != ActionKind.Dialog || c.Value != (int)DialogSync.Op.Mod || !c.Def.StartsWith(Prefix, StringComparison.Ordinal) || RimCoopSettings.Current.devTools == Everyone;

 /// <summary>May this player open the tools? Host and single player: the host's setting is not "off". Guests
 /// may always open them; the host refuses the commands unless it allows everyone.</summary>
 internal static bool CanUse => Session.LockstepIsGuest || RimCoopSettings.Current.devTools != Off;

 /// <summary>The access setting as the player reads it.</summary>
 internal static string AccessLabel(int value) => CoopUi.T(value == Off ? "Dev.AccessOff" : value == Everyone ? "Dev.AccessEveryone" : "Dev.AccessHost");

 /// <summary>At the start of a session (host or guest): god mode off for everyone, so every copy starts the same.</summary>
 internal static void ResetForSession() => DebugSettings.godMode = false;

 // ---- sending ----

 static void Send(string kind, Map? map, string option, int target = 0, int z = 0) {
  if (Current.ProgramState != ProgramState.Playing) return;
  if (!Session.LockstepInputActive) {
   // Single player: run at once, as the same command would.
   var intent = new Intent { Scope = "", Action = ActionKind.Dialog, Value = (int)DialogSync.Op.Mod, Def = Prefix + kind, Option = option, Target = target, Z = z, Map = map?.uniqueID.ToString() ?? "" };
   var error = ModSupport.RunHere(intent);
   if (error != null) Messages.Message(error, MessageTypeDefOf.RejectInput, false);
   return;
  }
  ModSupport.Submit(Prefix + kind, map, option, target: target, z: z);
 }

 internal static void SetGodMode(bool on) => Send("god", Find.CurrentMap, "", z: on ? 1 : 0);
 internal static void FinishResearch(bool all) => Send("research", Find.CurrentMap, all ? "all" : "current");
 internal static void SpawnThing(ThingDef def, int count, IntVec3 cell, Map map) => Send("thing", map, def.defName + "|" + cell.x + "|" + cell.z, z: count);
 internal static void SpawnPawn(PawnKindDef kind, int faction, IntVec3 cell, Map map) => Send("pawn", map, kind.defName + "|" + cell.x + "|" + cell.z, z: faction);
 internal static void OnTarget(string action, Thing thing) => Send("target", thing.MapHeld, action, target: thing.thingIDNumber);
 internal static void Teleport(Pawn pawn, IntVec3 cell) => Send("teleport", pawn.MapHeld, cell.x + "|" + cell.z, target: pawn.thingIDNumber);
 internal static void RunIncident(IncidentDef def, Map map) => Send("incident", map, def.defName);

 // ---- applying (every peer, same tick) ----

 static Map? MapOf(Intent c) => Find.Maps.FirstOrDefault(m => m.uniqueID.ToString() == c.Map);

 static void Tell(Intent c, string key, NamedArgument arg = default) {
  if (c.Scope.Length > 0 && !Session.IsLocalScope(c.Scope)) return;
  Messages.Message(arg.arg == null ? CoopUi.T(key) : CoopUi.T(key, arg), MessageTypeDefOf.SilentInput, false);
 }

 static bool TryCell(string x, string z, Map map, out IntVec3 cell) {
  cell = IntVec3.Invalid;
  if (!int.TryParse(x, out int cx) || !int.TryParse(z, out int cz)) return false;
  cell = new IntVec3(cx, 0, cz);
  return cell.InBounds(map);
 }

 static string? ApplyResearch(Intent c) {
  var manager = Find.ResearchManager;
  if (c.Option == "all") { manager.DebugSetAllProjectsFinished(); Tell(c, "Dev.ResearchAll"); return null; }
  var project = manager.GetProject();
  if (project == null) return "No research project is selected";
  manager.FinishProject(project, false, null, false);
  Tell(c, "Dev.ResearchDone", project.LabelCap);
  return null;
 }

 static string? ApplySpawnThing(Intent c) {
  var p = c.Option.Split('|');
  var map = MapOf(c);
  if (p.Length != 3 || map == null || !TryCell(p[1], p[2], map, out var cell)) return "Invalid command";
  var def = DefDatabase<ThingDef>.GetNamedSilentFail(p[0]);
  if (def == null || !Spawnable(def)) return "Unknown thing";
  if (def.category == ThingCategory.Item) {
   int left = Math.Max(1, Math.Min(c.Z, 10000));
   while (left > 0) {
    var thing = ThingMaker.MakeThing(def, GenStuff.DefaultStuffFor(def));
    thing.stackCount = Math.Min(left, Math.Max(1, def.stackLimit));
    left -= thing.stackCount;
    GenPlace.TryPlaceThing(thing, cell, map, ThingPlaceMode.Near);
   }
  } else {
   var thing = ThingMaker.MakeThing(def, GenStuff.DefaultStuffFor(def));
   if (thing.def.CanHaveFaction) thing.SetFaction(Faction.OfPlayer);
   GenSpawn.Spawn(thing, cell, map, Rot4.North, WipeMode.Vanish);
  }
  Tell(c, "Dev.Spawned", def.LabelCap);
  return null;
 }

 internal const int FactionColony = 0, FactionHostile = 1, FactionNone = 2;

 static string? ApplySpawnPawn(Intent c) {
  var p = c.Option.Split('|');
  var map = MapOf(c);
  if (p.Length != 3 || map == null || !TryCell(p[1], p[2], map, out var cell)) return "Invalid command";
  var kind = DefDatabase<PawnKindDef>.GetNamedSilentFail(p[0]);
  if (kind == null) return "Unknown pawn kind";
  Faction? faction = c.Z == FactionColony ? Faction.OfPlayer
   : c.Z == FactionHostile ? Find.FactionManager.AllFactionsListForReading.Where(f => f.HostileTo(Faction.OfPlayer) && !f.def.hidden && !f.defeated).OrderBy(f => f.loadID).FirstOrDefault()
   : null;
  if (faction == null && kind.RaceProps.Humanlike) faction = Find.FactionManager.AllFactionsListForReading.Where(f => !f.IsPlayer && !f.def.hidden && !f.HostileTo(Faction.OfPlayer)).OrderBy(f => f.loadID).FirstOrDefault();
  var pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, faction));
  GenSpawn.Spawn(pawn, CellFinder.StandableCellNear(cell, map, 5) is IntVec3 near && near.IsValid ? near : cell, map);
  Tell(c, "Dev.Spawned", pawn.LabelCap);
  return null;
 }

 static string? ApplyTarget(Intent c) {
  var thing = EditAddress.FindThing(c.Target);
  if (thing == null || thing.Destroyed) return "The target no longer exists";
  string label = thing.LabelCap;
  switch (c.Option) {
   case "destroy": thing.Destroy(DestroyMode.Vanish); break;
   case "kill":
    if (!(thing is Pawn victim) || victim.Dead) return "Not a living pawn";
    victim.Kill(null);
    break;
   case "heal":
    if (!(thing is Pawn patient) || patient.Dead) return "Not a living pawn";
    for (int i = 0; i < 200 && HealthUtility.TryGetWorstHealthCondition(patient, out _, out _); i++) HealthUtility.FixWorstHealthCondition(patient);
    break;
   default: return "Invalid command";
  }
  Tell(c, "Dev.Done", label);
  return null;
 }

 static string? ApplyTeleport(Intent c) {
  var p = c.Option.Split('|');
  if (!(EditAddress.FindThing(c.Target) is Pawn pawn) || !pawn.Spawned) return "The target no longer exists";
  if (p.Length != 2 || !TryCell(p[0], p[1], pawn.Map, out var cell) || !cell.Standable(pawn.Map)) return "Invalid cell";
  pawn.Position = cell;
  pawn.Notify_Teleported();
  Tell(c, "Dev.Done", pawn.LabelCap);
  return null;
 }

 static string? ApplyIncident(Intent c) {
  var map = MapOf(c);
  var def = DefDatabase<IncidentDef>.GetNamedSilentFail(c.Option);
  if (map == null || def == null) return "Invalid command";
  var parms = StorytellerUtility.DefaultParmsNow(def.category, map);
  parms.forced = true;
  bool ok;
  // Some events only work in the situation they were made for and throw anywhere else (the same way on every
  // computer): the player is told it did not happen instead of the order being refused with an error.
  try { ok = def.Worker.TryExecute(parms); }
  catch (Exception e) { ok = false; Log.Warning("[RimCoop] Developer event " + def.defName + " failed: " + e.GetBaseException().Message); }
  Tell(c, ok ? "Dev.IncidentDone" : "Dev.IncidentFailed", def.LabelCap);
  return null;
 }

 /// <summary>Events that need what only the game-over screen sets up (Find.GameInitData) are not offered.</summary>
 static bool Offerable(IncidentDef d) => d.Worker != null && !(d.Worker is IncidentWorker_GameEndedWanderersJoin) && d.TargetAllowed(Find.CurrentMap ?? Find.AnyPlayerHomeMap);

 // ---- lists ----

 internal static bool Spawnable(ThingDef d) =>
  !d.IsBlueprint && !d.IsFrame && !d.isUnfinishedThing && d.category != ThingCategory.Pawn && d.category != ThingCategory.Ethereal && d.category != ThingCategory.Mote
  && d.category != ThingCategory.Projectile && d.category != ThingCategory.Filth && d.category != ThingCategory.Gas && d.category != ThingCategory.Attachment
  && (d.category == ThingCategory.Item || d.category == ThingCategory.Building || d.category == ThingCategory.Plant);

 static List<ThingDef>? things;
 static List<PawnKindDef>? kinds;
 static List<IncidentDef>? incidents;
 internal static List<ThingDef> Things => things ??= DefDatabase<ThingDef>.AllDefs.Where(Spawnable).OrderBy(d => d.label ?? d.defName).ToList();
 internal static List<PawnKindDef> Kinds => kinds ??= DefDatabase<PawnKindDef>.AllDefs.Where(k => k.race != null).OrderBy(k => k.label ?? k.defName).ToList();
 internal static List<IncidentDef> Incidents => incidents ??= DefDatabase<IncidentDef>.AllDefs.Where(Offerable).OrderBy(i => i.label ?? i.defName).ToList();
}

/// <summary>The developer tools window: a curated set of debug actions, each a shared command.</summary>
internal sealed class DevToolsWindow : Window {
 enum Tab { General, Things, Pawns, Map, Events }
 Tab tab = Tab.General;
 string search = "";
 string countText = "1";
 int faction = DevTools.FactionColony;
 Vector2 scroll;

 public override Vector2 InitialSize => new Vector2(520f, 640f);

 internal DevToolsWindow() {
  doCloseX = true; draggable = true; closeOnClickedOutside = false; absorbInputAroundWindow = false; forcePause = false; preventCameraMotion = false;
 }

 public override void DoWindowContents(Rect inRect) {
  float y = inRect.y;
  Text.Font = GameFont.Medium;
  Widgets.Label(new Rect(inRect.x, y, inRect.width - 30f, 32f), CoopUi.T("Dev.Title"));
  Text.Font = GameFont.Small;
  y += 34f;
  y += CoopUi.Hint(new Rect(inRect.x, y, inRect.width, 40f), CoopUi.T(Session.LockstepIsGuest ? "Dev.SubtitleGuest" : "Dev.Subtitle")) + 6f;
  var tabs = new List<TabRecord>();
  foreach (Tab t in Enum.GetValues(typeof(Tab))) { var local = t; tabs.Add(new TabRecord(CoopUi.T("Dev.Tab." + t), () => { tab = local; search = ""; scroll = Vector2.zero; }, tab == t)); }
  var body = new Rect(inRect.x, y + 32f, inRect.width, inRect.yMax - y - 32f);
  Widgets.DrawMenuSection(body);
  TabDrawer.DrawTabs(body, tabs);
  body = body.ContractedBy(10f);
  switch (tab) {
   case Tab.General: General(body); break;
   case Tab.Things: List(body, DevTools.Things, d => d.LabelCap, d => d.defName, ThingRow, true); break;
   case Tab.Pawns: Pawns(body); break;
   case Tab.Map: MapTools(body); break;
   case Tab.Events: List(body, DevTools.Incidents, d => d.LabelCap, d => d.defName, d => { if (Find.CurrentMap != null) DevTools.RunIncident(d, Find.CurrentMap); }, false); break;
  }
 }

 void General(Rect r) {
  var l = new Listing_Standard();
  l.Begin(r);
  bool god = DebugSettings.godMode;
  bool want = god;
  l.CheckboxLabeled(CoopUi.T("Dev.GodMode"), ref want, CoopUi.T("Dev.GodModeTip"));
  if (want != god) DevTools.SetGodMode(want);
  l.Gap();
  if (l.ButtonText(CoopUi.T("Dev.FinishResearch"))) DevTools.FinishResearch(false);
  if (l.ButtonText(CoopUi.T("Dev.AllResearch"))) DevTools.FinishResearch(true);
  l.Gap();
  l.Label(CoopUi.T("Dev.GeneralHint").Colorize(CoopUi.Subtle));
  l.End();
 }

 void ThingRow(ThingDef def) {
  if (!int.TryParse(countText, out int count) || count < 1) count = 1;
  Target(TargetingParameters.ForCell(), t => { if (t.Cell.IsValid && Find.CurrentMap != null) DevTools.SpawnThing(def, count, t.Cell, Find.CurrentMap); });
 }

 void Pawns(Rect r) {
  float w = (r.width - 20f) / 3f;
  string[] labels = { "Dev.FactionColony", "Dev.FactionHostile", "Dev.FactionNone" };
  for (int i = 0; i < 3; i++) {
   var b = new Rect(r.x + i * (w + 10f), r.y, w, 28f);
   if (Widgets.ButtonText(b, (faction == i ? "• " : "") + CoopUi.T(labels[i]))) faction = i;
  }
  var rest = new Rect(r.x, r.y + 36f, r.width, r.height - 36f);
  List(rest, DevTools.Kinds, k => k.LabelCap, k => k.defName, k => {
   int f = faction;
   Target(TargetingParameters.ForCell(), t => { if (t.Cell.IsValid && Find.CurrentMap != null) DevTools.SpawnPawn(k, f, t.Cell, Find.CurrentMap); });
  }, false);
 }

 void MapTools(Rect r) {
  var l = new Listing_Standard();
  l.Begin(r);
  if (l.ButtonText(CoopUi.T("Dev.Destroy"))) Target(new TargetingParameters { canTargetPawns = true, canTargetBuildings = true, canTargetItems = true, canTargetPlants = true, mapObjectTargetsMustBeAutoAttackable = false }, t => { if (t.Thing != null) DevTools.OnTarget("destroy", t.Thing); });
  if (l.ButtonText(CoopUi.T("Dev.Kill"))) Target(TargetingParameters.ForPawns(), t => { if (t.Thing != null) DevTools.OnTarget("kill", t.Thing); });
  if (l.ButtonText(CoopUi.T("Dev.Heal"))) Target(TargetingParameters.ForPawns(), t => { if (t.Thing != null) DevTools.OnTarget("heal", t.Thing); });
  if (l.ButtonText(CoopUi.T("Dev.Teleport")))
   Target(TargetingParameters.ForPawns(), t => {
    if (!(t.Thing is Pawn pawn)) return;
    Target(TargetingParameters.ForCell(), c => { if (c.Cell.IsValid) DevTools.Teleport(pawn, c.Cell); });
   });
  l.Gap();
  l.Label(CoopUi.T("Dev.MapHint").Colorize(CoopUi.Subtle));
  l.End();
 }

 /// <summary>A map cursor (this player's own); the pick becomes the command.</summary>
 static void Target(TargetingParameters parms, Action<LocalTargetInfo> picked) {
  if (Find.CurrentMap == null || WorldRendererUtility.WorldRendered) { Messages.Message(CoopUi.T("Dev.NeedMap"), MessageTypeDefOf.RejectInput, false); return; }
  Find.Targeter.BeginTargeting(parms, picked);
 }

 void List<T>(Rect r, List<T> items, Func<T, string> label, Func<T, string> key, Action<T> pick, bool count) {
  float top = r.y;
  search = Widgets.TextField(new Rect(r.x, top, count ? r.width - 130f : r.width, 28f), search);
  if (search.Length == 0) Widgets.Label(new Rect(r.x + 6f, top + 4f, 200f, 24f), CoopUi.T("Dev.Search").Colorize(CoopUi.Subtle));
  if (count) {
   Widgets.Label(new Rect(r.xMax - 122f, top + 4f, 60f, 24f), CoopUi.T("Dev.Count"));
   countText = Widgets.TextField(new Rect(r.xMax - 60f, top, 60f, 28f), countText);
  }
  top += 34f;
  var shown = search.Length == 0 ? items : items.Where(i => label(i).IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0 || key(i).IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
  var outer = new Rect(r.x, top, r.width, r.yMax - top);
  var view = new Rect(0f, 0f, outer.width - 16f, shown.Count * 28f);
  Widgets.BeginScrollView(outer, ref scroll, view);
  int first = Mathf.Max(0, (int)(scroll.y / 28f)), last = Mathf.Min(shown.Count, first + (int)(outer.height / 28f) + 2);
  for (int i = first; i < last; i++) {
   var row = new Rect(0f, i * 28f, view.width, 26f);
   if (i % 2 == 0) Widgets.DrawLightHighlight(row);
   Widgets.DrawHighlightIfMouseover(row);
   Widgets.Label(row.ContractedBy(4f, 2f), label(shown[i]));
   TooltipHandler.TipRegion(row, key(shown[i]));
   if (Widgets.ButtonInvisible(row)) pick(shown[i]);
  }
  Widgets.EndScrollView();
 }
}
}
