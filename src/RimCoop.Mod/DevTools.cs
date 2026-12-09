using System;
using System.Collections.Generic;
using System.Linq;
using RimCoop.Core;
using RimWorld;
using RimWorld.Planet;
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
/// God mode is each player's own: the "god" command (everyone at the same tick) adds or removes its sender
/// in the shared list of players with god mode on (<see cref="godScopes"/>). The shared simulation runs each
/// command with the god mode of the player who sent it and the ticks without it; outside the simulation
/// <see cref="DebugSettings.godMode"/> is this player's own value (building menu, DEV buttons, toolbar).
/// Everyone starts a session with it off.
/// </summary>
internal static partial class DevTools {
 internal const int Off = 0, HostOnly = 1, Everyone = 2;
 internal const int MaxStacksPerSpawn = 100;

 /// <summary>How many fit in one stack: the number the quantity buttons are built from (buildings and plants: 1).</summary>
 internal static int StackSize(ThingDef def) => def.category == ThingCategory.Item ? Math.Max(1, def.stackLimit) : 1;

 /// <summary>The most one command may place: <see cref="MaxStacksPerSpawn"/> full stacks (placing thousands of stacks in one tick stalls every player).</summary>
 internal static int MaxCountFor(ThingDef def) => (int)Math.Min(1000000L, (long)StackSize(def) * (def.category == ThingCategory.Item ? MaxStacksPerSpawn : 1));

 /// <summary>Quantity buttons for an item: one, a stack, a few stacks (stackable items) or 1, 5, 10, 25 (single items).</summary>
 internal static int[] CountPresets(ThingDef def) {
  int stack = StackSize(def), max = MaxCountFor(def);
  if (max <= 1) return new[] { 1 };
  if (stack == 1) return new[] { 1, 5, 10, 25 }.Where(n => n < max).ToArray();
  return new[] { 1, stack, stack * 5 }.Where(n => n < max).Distinct().ToArray();
 }
 const string Prefix = "dev.";

 internal static void Register() {
  RegisterCommand("god", ApplyGod);
  RegisterCommand("research", ApplyResearch);
  RegisterCommand("thing", ApplySpawnThing);
  RegisterCommand("pawn", ApplySpawnPawn);
  RegisterCommand("target", ApplyTarget);
  RegisterCommand("teleport", ApplyTeleport);
  RegisterCommand("incident", ApplyIncident);
  RegisterCommand("extinguish", ApplyExtinguish);
  RegisterCommand("ignite", ApplyIgnite);
  RegisterCommand("grow", ApplyGrowth);
  RegisterCommand("disease", ApplyDisease);
  RegisterCommand("weather", ApplyWeather);
  RegisterCommand("area", ApplyArea);
  RegisterCommand("flag", ApplyFlagCommand);
  RegisterCommand("effect", ApplyEffect);
  RegisterCommand("mind", ApplyMind);
  RegisterCommand("game", ApplyGameAction);
 }

 static void RegisterCommand(string kind, Func<Intent, string?> apply) =>
  ModSupport.Register(Prefix + kind, c => DevJournal.Apply(c, apply));

 internal static bool IsDevCommand(Intent c) =>
  c.Action == ActionKind.Dialog && c.Value == (int)DialogSync.Op.Mod && c.Def.StartsWith(Prefix, StringComparison.Ordinal);

 /// <summary>Host: may this guest command run?</summary>
 internal static bool GuestMay(Intent c) => GuestAccess == Everyone || !IsDevCommand(c) && !DevGizmos.PressesDevButton(c);

 /// <summary>May this player open the tools? Own "cheat mode" on, and: host and single player, access not "off";
 /// a guest, the host has cheat mode on with access "every player" (sent with the player list).</summary>
 internal static bool CanUse => RimCoopSettings.Current.cheats && (Session.LockstepIsGuest ? Session.HostGuestCheats == Everyone : RimCoopSettings.Current.devTools != Off);

 /// <summary>Host: the access sent to guests (cheat mode off counts as "off").</summary>
 internal static int GuestAccess => RimCoopSettings.Current.cheats ? RimCoopSettings.Current.devTools : Off;

 /// <summary>
 /// The "cheats" switch of the mod settings. Turning it off while god mode is on switches god mode off first
 /// (a shared command, so every player's game changes at the same tick); a guest cannot do that, the host decides.
 /// </summary>
 internal static void SetCheats(bool on) {
  var settings = RimCoopSettings.Current;
  if (settings.cheats == on) return;
  if (!on && Current.ProgramState == ProgramState.Playing && LocalGodMode && CanUse) SetGodMode(false);
  settings.cheats = on;
  settings.Write();
 }

 /// <summary>The access setting as the player reads it.</summary>
 internal static string AccessLabel(int value) => CoopUi.T(value == Off ? "Dev.AccessOff" : value == Everyone ? "Dev.AccessEveryone" : "Dev.AccessHost");

 /// <summary>At the start of a session (host or guest): god mode off for everyone, so every copy starts the same.</summary>
 internal static void ResetForSession() { godScopes.Clear(); DebugSettings.godMode = false; flagBits = 0; ApplyFlags(); }

 /// <summary>Shared state: the command scopes of the players with god mode on.</summary>
 static readonly SortedSet<string> godScopes = new SortedSet<string>(StringComparer.Ordinal);

 /// <summary>This player's own god mode (single player: the game's flag).</summary>
 internal static bool LocalGodMode => Session.LockstepControllingClock ? godScopes.Contains(Session.LocalScope) : DebugSettings.godMode;

 /// <summary>God mode of the player who sent a command ("" is single player).</summary>
 internal static bool GodOf(string scope) => scope.Length == 0 ? DebugSettings.godMode : godScopes.Contains(scope);

 internal static string GodScopesText => string.Join("|", FlagsToken.Length == 0 ? (IEnumerable<string>)godScopes : godScopes.Concat(new[] { FlagsToken }));

 /// <summary>A checkpoint or rand sync from the host: its list replaces ours.</summary>
 internal static void LoadGodScopes(string? text) {
  godScopes.Clear();
  flagBits = 0;
  foreach (var s in (text ?? "").Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries)) {
   if (s[0] != '#') godScopes.Add(s);
   else if (int.TryParse(s.Substring(1), System.Globalization.NumberStyles.HexNumber, null, out int bits)) flagBits = bits & ((1 << Flags.Length) - 1);
  }
  ApplyFlags();
  RestoreLocal();
 }

 /// <summary>Shared simulation, before a batch and after each command: no one's god mode (ticks run without it).</summary>
 internal static void BeginSimulation() { DebugSettings.godMode = false; if (flagsApplied) ApplyFlags(); }

 /// <summary>Shared simulation: the command runs with its sender's god mode.</summary>
 internal static void ForCommand(string scope) => DebugSettings.godMode = godScopes.Contains(scope);

 /// <summary>Outside the shared simulation: this player's own value (a local switch by the game or a mod is undone).</summary>
 internal static void RestoreLocal() {
  if (!Session.LockstepControllingClock) return;
  DebugSettings.godMode = godScopes.Contains(Session.LocalScope);
 }

 static string? ApplyGod(Intent c) {
  bool on = c.Z == 1;
  if (c.Scope.Length == 0) { DebugSettings.godMode = on; Tell(c, on ? "Dev.GodOn" : "Dev.GodOff"); return null; }   // single player
  if (c.Option == GuestsOff) {
   if (!Session.IsHostScope(c.Scope)) return CoopUi.T("Dev.Error.HostOnlyGod");
   int removed = godScopes.RemoveWhere(s => !Session.IsHostScope(s));
   if (removed > 0) DevJournal.Summary(CoopUi.T("Dev.GodGuestsOff"));
   return null;
  }
  if (on) godScopes.Add(c.Scope); else godScopes.Remove(c.Scope);
  Tell(c, on ? "Dev.GodOn" : "Dev.GodOff");
  return null;
 }

 const string GuestsOff = "guests-off";
 static double nextGuestsOff;

 /// <summary>Host, every frame: guests lost the right to cheats (cheat mode off, access not "every player") → their god mode goes off.</summary>
 internal static void HostUpdate() {
  if (!Session.Hosting || !Session.LockstepInputActive || GuestAccess == Everyone || !godScopes.Any(s => !Session.IsHostScope(s))) return;
  double now = UnityEngine.Time.realtimeSinceStartupAsDouble;
  if (now < nextGuestsOff) return;
  nextGuestsOff = now + 2;
  ModSupport.Submit(Prefix + "god", Find.CurrentMap ?? Find.AnyPlayerHomeMap, GuestsOff);
 }

 // ---- sending ----

 static void Send(string kind, Map? map, string option, int target = 0, int z = 0) {
  if (Current.ProgramState != ProgramState.Playing) return;
  if (!CanUse || (Session.LockstepControllingClock && !Session.LockstepInputActive)) {
   Messages.Message(CoopUi.T("Dev.Unavailable"), MessageTypeDefOf.RejectInput, false);
   return;
  }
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
 internal static void FinishResearch(ResearchProjectDef project) => Send("research", Find.CurrentMap, "project|" + project.defName);
 internal static void Extinguish(IntVec3 cell, Map map) => SendAtCell("extinguish", map, cell);
 internal static void Ignite(IntVec3 cell, Map map) => SendAtCell("ignite", map, cell);
 internal static void GrowPlants(IntVec3 cell, Map map) => SendAtCell("grow", map, cell);
 internal static void GiveDisease(HediffDef disease, Pawn pawn) => Send("disease", pawn.MapHeld, disease.defName, target: pawn.thingIDNumber);
 internal static void SetWeather(WeatherDef weather, Map map) => Send("weather", map, weather.defName);
 static void SendAtCell(string kind, Map map, IntVec3 cell) => Send(kind, map, cell.x + "|" + cell.z);
 internal static void SpawnThing(ThingDef def, int count, IntVec3 cell, Map map) => Send("thing", map, def.defName + "|" + cell.x + "|" + cell.z, z: count);
 internal static void SpawnPawn(PawnKindDef kind, int faction, IntVec3 cell, Map map) => Send("pawn", map, kind.defName + "|" + cell.x + "|" + cell.z, z: faction);
 internal static void OnTarget(string action, Thing thing, int amount = 0) => Send("target", thing.MapHeld, action, target: thing.thingIDNumber, z: amount);
 internal static void Teleport(Pawn pawn, IntVec3 cell) => Send("teleport", pawn.MapHeld, cell.x + "|" + cell.z, target: pawn.thingIDNumber);
 internal static void RunIncident(IncidentDef def, Map map) => Send("incident", map, def.defName);

 // ---- applying (every peer, same tick) ----

 static Map? MapOf(Intent c) => Find.Maps.FirstOrDefault(m => m.uniqueID.ToString() == c.Map);

 static void Tell(Intent c, string key, NamedArgument arg = default, NamedArgument second = default) {
  string text = second.arg != null ? CoopUi.T(key, arg, second) : arg.arg != null ? CoopUi.T(key, arg) : CoopUi.T(key);
  DevJournal.Summary(text);
  if (c.Scope.Length == 0 || Session.IsLocalScope(c.Scope)) Messages.Message(text, MessageTypeDefOf.SilentInput, false);
 }

 static bool TryCommandCell(Intent c, out Map map, out IntVec3 cell) {
  map = MapOf(c)!;
  cell = IntVec3.Invalid;
  var coordinates = c.Option.Split('|');
  return map != null && coordinates.Length == 2 && TryCell(coordinates[0], coordinates[1], map, out cell);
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
  var project = c.Option == "current" ? manager.GetProject()
   : c.Option.StartsWith("project|", StringComparison.Ordinal)
    ? DefDatabase<ResearchProjectDef>.GetNamedSilentFail(c.Option.Substring("project|".Length)) : null;
  if (project == null) return CoopUi.T("Dev.NoResearch");
  if (project.IsFinished) return CoopUi.T("Dev.AlreadyFinished");
  manager.FinishProject(project, false, null, false);
  Tell(c, "Dev.ResearchDone", project.LabelCap);
  return null;
 }

 static string? ApplySpawnThing(Intent c) {
  var p = c.Option.Split('|');
  var map = MapOf(c);
  if (p.Length != 3 || map == null || !TryCell(p[1], p[2], map, out var cell)) return CoopUi.T("Dev.Error.Command");
  var def = DefDatabase<ThingDef>.GetNamedSilentFail(p[0]);
  if (def == null || !Spawnable(def)) return CoopUi.T("Dev.Error.Thing");
  if (def.category == ThingCategory.Item) {
   int requested = Math.Max(1, Math.Min(c.Z, MaxCountFor(def)));
   int placed = 0;
   var stuff = GenStuff.DefaultStuffFor(def);
   Action<Thing, int> countPlacement = (_, count) => placed += count;
   while (placed < requested) {
    var stack = ThingMaker.MakeThing(def, stuff);
    stack.stackCount = Math.Min(requested - placed, Math.Max(1, def.stackLimit));
    if (!GenPlace.TryPlaceThing(stack, cell, map, ThingPlaceMode.Near, countPlacement)) {
     if (!stack.Destroyed && !stack.Spawned) stack.Destroy();
     break;
    }
   }
   if (placed == requested) Tell(c, "Dev.SpawnedCount", def.LabelCap, placed);
   else Tell(c, "Dev.SpawnedPartial", placed, requested);
   return null;
  }
  var thing = ThingMaker.MakeThing(def, GenStuff.DefaultStuffFor(def));
  if (thing.def.CanHaveFaction) thing.SetFaction(Faction.OfPlayer);
  GenSpawn.Spawn(thing, cell, map, Rot4.North, WipeMode.Vanish);
  Tell(c, "Dev.Spawned", def.LabelCap);
  return null;
 }

 internal const int FactionColony = 0, FactionHostile = 1, FactionNone = 2;

 static string? ApplySpawnPawn(Intent c) {
  var p = c.Option.Split('|');
  var map = MapOf(c);
  if (p.Length != 3 || map == null || !TryCell(p[1], p[2], map, out var cell)) return CoopUi.T("Dev.Error.Command");
  var kind = DefDatabase<PawnKindDef>.GetNamedSilentFail(p[0]);
  if (kind == null) return CoopUi.T("Dev.Error.PawnKind");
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
  if (thing == null || thing.Destroyed) return CoopUi.T("Dev.Error.TargetGone");
  string label = thing.LabelCap;
  switch (c.Option) {
   case "destroy": thing.Destroy(DestroyMode.Vanish); break;
   case "kill":
    if (!(thing is Pawn victim) || victim.Dead) return CoopUi.T("Dev.Error.NotAlive");
    victim.Kill(null);
    break;
   case "heal":
    if (!(thing is Pawn patient) || patient.Dead) return CoopUi.T("Dev.Error.NotAlive");
    HealPawn(patient);
    break;
   case "wound":
    if (!(thing is Pawn wounded) || wounded.Dead) return CoopUi.T("Dev.NotLivingPawn");
    wounded.TakeDamage(new DamageInfo(DamageDefOf.Cut, Math.Max(1, Math.Min(c.Z, 30))));
    break;
   case "tend":
    if (!(thing is Pawn bleeding) || bleeding.Dead) return CoopUi.T("Dev.NotLivingPawn");
    foreach (var injury in bleeding.health.hediffSet.hediffs.Where(h => h.Bleeding && h.TendableNow()).ToList())
     injury.Tended(1f, 1f);
    break;
   case "resurrect":
    if (!(thing is Corpse corpse) || corpse.InnerPawn == null || !corpse.InnerPawn.Dead)
     return CoopUi.T("Dev.NeedCorpse");
    if (!ResurrectionUtility.TryResurrect(corpse.InnerPawn)) return CoopUi.T("Dev.ResurrectFailed");
    break;
   case "repair":
    if (!thing.def.useHitPoints || thing is Pawn) return CoopUi.T("Dev.CannotRepair");
    thing.HitPoints = thing.MaxHitPoints;
    break;
   case "needs":
    if (!(thing is Pawn restored) || restored.Dead || restored.needs == null) return CoopUi.T("Dev.Error.NotAlive");
    foreach (var need in new Need?[] { restored.needs.food, restored.needs.rest, restored.needs.joy, restored.needs.comfort })
     if (need != null) need.CurLevelPercentage = 1f;
    break;
   default: return CoopUi.T("Dev.Error.Command");
  }
  Tell(c, "Dev.Done", label);
  return null;
 }

 static string? ApplyTeleport(Intent c) {
  var p = c.Option.Split('|');
  if (!(EditAddress.FindThing(c.Target) is Pawn pawn) || !pawn.Spawned) return CoopUi.T("Dev.Error.TargetGone");
  if (p.Length != 2 || !TryCell(p[0], p[1], pawn.Map, out var cell) || !cell.Standable(pawn.Map)) return CoopUi.T("Dev.Error.Cell");
  pawn.Position = cell;
  pawn.Notify_Teleported();
  Tell(c, "Dev.Done", pawn.LabelCap);
  return null;
 }

 internal const float ExtinguishRadius = 5f;

 static string? ApplyExtinguish(Intent c) {
  if (!TryCommandCell(c, out var map, out var cell)) return CoopUi.T("Dev.Error.Cell");
  var fires = map.listerThings.ThingsOfDef(ThingDefOf.Fire)
   .Where(fire => fire.PositionHeld.InHorDistOf(cell, ExtinguishRadius))
   .OrderBy(fire => fire.thingIDNumber).ToList();
  foreach (var fire in fires)
   if (!fire.Destroyed) fire.Destroy(DestroyMode.Vanish);
  Tell(c, "Dev.FiresOut", fires.Count);
  return null;
 }

 static string? ApplyIgnite(Intent c) {
  if (!TryCommandCell(c, out var map, out var cell)) return CoopUi.T("Dev.Error.Cell");
  if (!FireUtility.TryStartFireIn(cell, map, 1f, null)) return CoopUi.T("Dev.CannotIgnite");
  Tell(c, "Dev.FireStarted");
  return null;
 }

 static string? ApplyGrowth(Intent c) {
  if (!TryCommandCell(c, out var map, out var cell)) return CoopUi.T("Dev.Error.Cell");
  int grown = 0;
  foreach (var position in GenRadial.RadialCellsAround(cell, 5f, useCenter: true)) {
   if (!position.InBounds(map)) continue;
   var plant = position.GetPlant(map);
   if (plant == null || plant.Growth >= 1f) continue;
   GrowPlant(plant, map);
   grown++;
  }
  Tell(c, "Dev.PlantsGrown", grown);
  return null;
 }

 static string? ApplyDisease(Intent c) {
  if (!(EditAddress.FindThing(c.Target) is Pawn pawn) || pawn.Dead || !pawn.RaceProps.IsFlesh)
   return CoopUi.T("Dev.NeedOrganicPawn");
  var disease = DefDatabase<HediffDef>.GetNamedSilentFail(c.Option);
  if (disease == null || !Diseases.Contains(disease)) return CoopUi.T("Dev.Error.Disease");
  if (pawn.health.hediffSet.HasHediff(disease)) return CoopUi.T("Dev.AlreadySick");
  pawn.health.AddHediff(disease).PostDebugAdd();
  Tell(c, "Dev.DiseaseAdded", disease.LabelCap, pawn.LabelCap);
  return null;
 }

 static string? ApplyWeather(Intent c) {
  var map = MapOf(c);
  var weather = DefDatabase<WeatherDef>.GetNamedSilentFail(c.Option);
  if (map == null || weather == null) return CoopUi.T("Dev.Error.Command");
  map.weatherManager.TransitionTo(weather);
  Tell(c, "Dev.WeatherChanged", weather.LabelCap);
  return null;
 }

 static string? ApplyIncident(Intent c) {
  var map = MapOf(c);
  var def = DefDatabase<IncidentDef>.GetNamedSilentFail(c.Option);
  if (map == null || def == null || !Offerable(def, map)) return CoopUi.T("Dev.Error.Command");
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
 static bool Offerable(IncidentDef d, Map map) => d.Worker != null && !(d.Worker is IncidentWorker_GameEndedWanderersJoin) && d.TargetAllowed(map);

 // ---- lists ----

 internal static bool Spawnable(ThingDef d) =>
  !d.IsBlueprint && !d.IsFrame && !d.isUnfinishedThing && d.category != ThingCategory.Pawn && d.category != ThingCategory.Ethereal && d.category != ThingCategory.Mote
  && d.category != ThingCategory.Projectile && d.category != ThingCategory.Filth && d.category != ThingCategory.Gas && d.category != ThingCategory.Attachment
  && (d.category == ThingCategory.Item || d.category == ThingCategory.Building || d.category == ThingCategory.Plant);

 static List<ThingDef>? things;
 static List<PawnKindDef>? kinds;
 static List<IncidentDef>? incidents;
 static List<ResearchProjectDef>? research;
 static List<HediffDef>? diseases;
 // These core diseases are valid as whole-body hediffs and do not require a body-part picker.
 static readonly string[] DiseaseNames = {
  "Flu", "Plague", "Malaria", "SleepingSickness", "GutWorms", "MuscleParasites",
  "FibrousMechanites", "SensoryMechanites", "FoodPoisoning"
 };
 internal static IReadOnlyList<HediffDef> Diseases => diseases ??= DiseaseNames
  .Select(DefDatabase<HediffDef>.GetNamedSilentFail).OfType<HediffDef>().OrderBy(d => d.label ?? d.defName).ToList();
 internal static List<ThingDef> Things => things ??= DefDatabase<ThingDef>.AllDefs.Where(Spawnable).OrderBy(d => d.label ?? d.defName).ToList();
 internal static List<PawnKindDef> Kinds => kinds ??= DefDatabase<PawnKindDef>.AllDefs.Where(k => k.race != null).OrderBy(k => k.label ?? k.defName).ToList();
 internal static List<IncidentDef> IncidentsFor(Map map) =>
  (incidents ??= DefDatabase<IncidentDef>.AllDefs.OrderBy(i => i.label ?? i.defName).ToList()).Where(d => Offerable(d, map)).ToList();
 internal static List<ResearchProjectDef> Research => research ??= DefDatabase<ResearchProjectDef>.AllDefs.OrderBy(d => d.label ?? d.defName).ToList();
}

}
