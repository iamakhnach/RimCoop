#if RIMCOOP_QA
using System;
using System.Linq;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// RimCoop's developer tools in the game.
/// -rimcoopqadevcheck (single player, with -quicktest): every tool once, through DevTools as the window does
/// (without a session the commands run at once): god mode (a wall placed with the build designator appears
/// finished), spawning steel and a muffalo, wounding and healing a colonist, teleport, kill, destroy, research,
/// an event. Lines "[RimCoop QA DEV] name PASS|FAIL ..." and "[RimCoop QA DEV DONE] PASS|FAIL".
/// Co-op: the guest scenario (LockstepCommandProbe) calls <see cref="GuestUse"/> and <see cref="GuestCheck"/>.
/// -rimcoopqadeveveryone on the host lets every player use the tools; -rimcoopqadevexpect on the guest
/// says the host allowed it (otherwise the host must refuse).
/// </summary>
static class DevCheck {
 static bool done;
 static int frames;
 static bool ok = true;

 static void Check(string name, bool pass, string detail) {
  ok &= pass;
  Log.Message("[RimCoop QA DEV] " + name + " " + (pass ? "PASS" : "FAIL") + " " + detail);
 }

 internal static void Update() {
  if (GenCommandLine.CommandLineArgPassed("rimcoopqadeveveryone") && Session.Hosting) RimCoopSettings.Current.devTools = DevTools.Everyone;
  if (!GenCommandLine.CommandLineArgPassed("rimcoopqadevcheck")) return;
  if (done) { Shot(); return; }
  if (Current.ProgramState != ProgramState.Playing || Find.CurrentMap == null || ++frames < 120) return;
  done = true;
  try { Run(Find.CurrentMap); } catch (Exception e) { ok = false; Log.Error("[RimCoop QA DEV] exception " + e); }
  Log.Message("[RimCoop QA DEV DONE] " + (ok ? "PASS" : "FAIL"));
  Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
  DevTools.SetGodMode(true);
  Find.WindowStack.Add(new DevToolsWindow());
 }

 static int shotFrames;
 static int shotPage;
 static readonly string[] ShotNames = { "overview", "things", "pawns", "map", "events", "research", "diagnostics", "journal" };

 static void Shot() {
  if (shotPage >= ShotNames.Length || Find.WindowStack.WindowOfType<DevToolsWindow>() is not DevToolsWindow window) return;
  if (++shotFrames == 1 && !window.QaSelectPage(shotPage)) throw new InvalidOperationException("Missing developer tools page");
  if (shotFrames < 30) return;
  var folder = System.IO.Path.Combine(GenFilePaths.SaveDataFolderPath, "dev-screenshots");
  System.IO.Directory.CreateDirectory(folder);
  var path = System.IO.Path.Combine(folder, $"{shotPage + 1:00}-{ShotNames[shotPage]}.png");
  UnityEngine.ScreenCapture.CaptureScreenshot(path);
  Log.Message("[RimCoop QA DEV] screenshot " + path);
  shotFrames = 0;
  shotPage++;
 }

 static IntVec3 FreeCell(Map map, IntVec3 near) =>
  CellFinder.TryFindRandomCellNear(near, map, 12, c => c.Standable(map) && c.GetFirstItem(map) == null && c.GetEdifice(map) == null && !c.Fogged(map), out var cell) ? cell : near;

 static Plant SpawnRice(Map map, IntVec3 near) {
  if (!CellFinder.TryFindRandomCellNear(near, map, 12,
   c => c.Standable(map) && c.GetEdifice(map) == null && c.GetPlant(map) == null && !c.Fogged(map), out var cell))
   throw new InvalidOperationException("No free cell for the rice fixture");
  var rice = (Plant)GenSpawn.Spawn(DefDatabase<ThingDef>.GetNamed("Plant_Rice"), cell, map);
  rice.Growth = 0.2f;
  return rice;
 }

 static void Run(Map map) {
  var colonist = map.mapPawns.FreeColonistsSpawned.OrderBy(p => p.thingIDNumber).First();
  var home = colonist.Position;

  // God mode: on, then a wall with the game's build designator appears finished (not as a blueprint).
  DevTools.SetGodMode(true);
  Check("god-on", DebugSettings.godMode, "godMode=" + DebugSettings.godMode);
  var wallCell = FreeCell(map, home);
  var designator = new Designator_Build(ThingDefOf.Wall);
  designator.SetStuffDef(ThingDefOf.WoodLog);
  designator.DesignateSingleCell(wallCell);
  var edifice = wallCell.GetEdifice(map);
  Check("god-build", edifice?.def == ThingDefOf.Wall, "edifice=" + edifice?.def?.defName);
  if (edifice != null) {
   edifice.HitPoints = edifice.MaxHitPoints - 20;
   DevTools.OnTarget("repair", edifice);
   Check("repair", edifice.HitPoints == edifice.MaxHitPoints, "hp=" + edifice.HitPoints);
  }
  DevTools.SetGodMode(false);
  Check("god-off", !DebugSettings.godMode, "godMode=" + DebugSettings.godMode);

  DevToolsWindow.OpenPage(DevToolsWindow.Page.Diagnostics);
  Find.WindowStack.WindowOfType<DevToolsWindow>()?.Close(false);
  DevToolsWindow.Open();
  var reopened = Find.WindowStack.WindowOfType<DevToolsWindow>();
  Check("last-tab", reopened?.QaPage == DevToolsWindow.Page.Diagnostics, "reopened=" + reopened?.QaPage);
  reopened?.Close(false);

  // Steel: 150 = two stacks near the cell.
  var steelCell = FreeCell(map, home);
  int before = map.listerThings.ThingsOfDef(ThingDefOf.Steel).Sum(t => t.stackCount);
  DevTools.SpawnThing(ThingDefOf.Steel, 150, steelCell, map);
  int after = map.listerThings.ThingsOfDef(ThingDefOf.Steel).Sum(t => t.stackCount);
  Check("spawn-thing", after - before == 150, "steel " + before + " -> " + after);

  // A high-limit resource must reach the new cap without accepting extra items.
  int silverBefore = map.listerThings.ThingsOfDef(ThingDefOf.Silver).Sum(t => t.stackCount);
  DevTools.SpawnThing(ThingDefOf.Silver, DevTools.MaxCountFor(ThingDefOf.Silver) + 1, FreeCell(map, home), map);
  int silverPlaced = map.listerThings.ThingsOfDef(ThingDefOf.Silver).Sum(t => t.stackCount) - silverBefore;
  Check("spawn-limit", silverPlaced == DevTools.MaxCountFor(ThingDefOf.Silver), "silver placed=" + silverPlaced);

  // A muffalo of the colony, then killed.
  var muffaloKind = DefDatabase<PawnKindDef>.GetNamed("Muffalo");
  var animalsBefore = map.mapPawns.AllPawnsSpawned.Where(p => p.kindDef == muffaloKind).Select(p => p.thingIDNumber).ToList();
  DevTools.SpawnPawn(muffaloKind, DevTools.FactionColony, FreeCell(map, home), map);
  var muffalo = map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.kindDef == muffaloKind && !animalsBefore.Contains(p.thingIDNumber));
  Check("spawn-pawn", muffalo != null && muffalo.Faction == Faction.OfPlayer, "muffalo=" + muffalo + " faction=" + muffalo?.Faction);
  if (muffalo != null) {
   DevTools.OnTarget("kill", muffalo);
   Check("kill", muffalo.Dead, "dead=" + muffalo.Dead);
   if (muffalo.Corpse is Corpse corpse) DevTools.OnTarget("resurrect", corpse);
   Check("resurrect", !muffalo.Dead && muffalo.Spawned, "dead=" + muffalo.Dead + " spawned=" + muffalo.Spawned);
  }

  // A wound, then heal.
  DevTools.OnTarget("wound", colonist, 8);
  bool hurt = colonist.health.hediffSet.hediffs.Any(h => h is Hediff_Injury);
  Check("wound", hurt, "injury=" + hurt);
  bool bleeding = colonist.health.hediffSet.hediffs.Any(h => h.Bleeding);
  DevTools.OnTarget("tend", colonist);
  Check("tend", bleeding && !colonist.health.hediffSet.hediffs.Any(h => h.Bleeding), "wound bleeding controlled");
  DevTools.OnTarget("heal", colonist);
  bool healed = !colonist.health.hediffSet.hediffs.Any(h => h is Hediff_Injury);
  Check("heal", hurt && healed, "hurt=" + hurt + " healed=" + healed);

  var flu = DevTools.Diseases.Single(d => d.defName == "Flu");
  DevTools.GiveDisease(flu, colonist);
  Check("disease", colonist.health.hediffSet.HasHediff(flu), "flu applied");
  var fluHediff = colonist.health.hediffSet.GetFirstHediffOfDef(flu);
  if (fluHediff != null) colonist.health.RemoveHediff(fluHediff);

  // Fill the selected needs without changing the pawn's health.
  colonist.needs.food.CurLevelPercentage = 0.25f;
  colonist.needs.rest.CurLevelPercentage = 0.25f;
  DevTools.OnTarget("needs", colonist);
  Check("needs", colonist.needs.food.CurLevelPercentage == 1f && colonist.needs.rest.CurLevelPercentage == 1f,
   "food=" + colonist.needs.food.CurLevelPercentage + " rest=" + colonist.needs.rest.CurLevelPercentage);

  DevTools.Ignite(wallCell, map);
  Check("ignite", wallCell.GetThingList(map).Any(t => t is Fire), "wooden wall cell ignited");
  DevTools.Extinguish(wallCell, map);

  var rice = SpawnRice(map, home);
  DevTools.GrowPlants(rice.Position, map);
  Check("grow", rice.Growth == 1f, "rice growth=" + rice.Growth);

  // A selected rectangle grows matching plants and does not affect a plant outside it.
  var secondRice = SpawnRice(map, rice.Position);
  var outsideRice = SpawnRice(map, rice.Position + new IntVec3(26, 0, 26));
  rice.Growth = 0.2f;
  bool selected = DevTools.TryArea(map, secondRice.Position, rice.Position, out var riceArea);
  int plants = DevTools.CountArea(DevTools.AreaAction.Grow, map, riceArea);
  DevTools.RunArea(DevTools.AreaAction.Grow, map, riceArea);
  Check("area-grow", selected && plants >= 2 && rice.Growth == 1f && secondRice.Growth == 1f && outsideRice.Growth == 0.2f,
   "targets=" + plants + " inside=" + rice.Growth + "," + secondRice.Growth + " outside=" + outsideRice.Growth);
  Check("area-limit", !DevTools.TryArea(map, new IntVec3(0, 0, 0), new IntVec3(30, 0, 30), out _),
   "31 x 31 exceeds the permitted area");
  var areaSuccess = DevJournal.Entries.FirstOrDefault();
  DevTools.RunArea(DevTools.AreaAction.Grow, map, new CellRect(0, 0, 31, 31));
  var areaRefusal = DevJournal.Entries.FirstOrDefault();
  Check("journal-area", areaSuccess?.Command == "dev.area" && !areaSuccess.Failed &&
   areaRefusal?.Command == "dev.area" && areaRefusal.Failed && areaSuccess.Tick == Find.TickManager.TicksGame &&
   areaSuccess.Actor == Session.PlayerName, "applied and refused entries recorded");

  var oldWeather = map.weatherManager.curWeather;
  var testWeather = DefDatabase<WeatherDef>.GetNamed(oldWeather.defName == "Rain" ? "Clear" : "Rain");
  DevTools.SetWeather(testWeather, map);
  Check("weather", map.weatherManager.curWeather == testWeather, "weather=" + map.weatherManager.curWeather.defName);
  DevTools.SetWeather(oldWeather, map);

  // Extinguish locally, leaving a fire outside the radius alone.
  var fireNear = GenSpawn.Spawn(ThingDefOf.Fire, FreeCell(map, home), map);
  var fireFar = GenSpawn.Spawn(ThingDefOf.Fire, FreeCell(map, home + new IntVec3(22, 0, 22)), map);
  DevTools.Extinguish(fireNear.Position, map);
  Check("extinguish", fireNear.Destroyed && !fireFar.Destroyed, "near=" + fireNear.Destroyed + " far=" + fireFar.Destroyed);
  fireFar.Destroy(DestroyMode.Vanish);

  // Teleport.
  var to = FreeCell(map, home + new IntVec3(6, 0, 6));
  DevTools.Teleport(colonist, to);
  Check("teleport", colonist.Position == to, "at " + colonist.Position + " wanted " + to);

  // Destroy the steel.
  var steel = steelCell.GetFirstItem(map);
  if (steel != null) { DevTools.OnTarget("destroy", steel); Check("destroy", steel.Destroyed, "destroyed=" + steel.Destroyed); }
  else Check("destroy", false, "no steel at the cell");

  // Research: pick one, finish it.
  var project = DefDatabase<ResearchProjectDef>.AllDefs.Where(d => d.CanStartNow && !d.IsFinished).OrderBy(d => d.defName).FirstOrDefault();
  if (project != null) { Find.ResearchManager.SetCurrentProject(project); DevTools.FinishResearch(false); Check("research", project.IsFinished, project.defName + " finished=" + project.IsFinished); }

  var specific = DefDatabase<ResearchProjectDef>.AllDefs.Where(d => !d.IsFinished)
   .OrderBy(d => d.defName).First();
  DevTools.FinishResearch(specific);
  Check("research-specific", specific.IsFinished, specific.defName + " finished=" + specific.IsFinished);

  // An event.
  var incident = DefDatabase<IncidentDef>.GetNamedSilentFail("ResourcePodCrash");
  int letters = Find.LetterStack.LettersListForReading.Count;
  if (incident != null) { DevTools.RunIncident(incident, map); Check("incident", Find.LetterStack.LettersListForReading.Count > letters, "letters " + letters + " -> " + Find.LetterStack.LettersListForReading.Count); }
 }

 // ---- co-op: the guest uses the tools ----

 static IntVec3 guestSteelCell = IntVec3.Invalid;
 static int guestSteelBefore;
 static IntVec3 guestWallCell = IntVec3.Invalid;
 static ResearchProjectDef? guestResearch;
 static WeatherDef? weatherBefore;
 static WeatherDef? guestWeather;
 static Plant? guestPlant;

 internal static void GuestBuild(Pawn actor, Map map) {
  var wall = new Designator_Build(ThingDefOf.Wall);
  wall.SetStuffDef(ThingDefOf.WoodLog);
  guestWallCell = GenRadial.RadialCellsAround(actor.Position, 12f, true).First(c =>
   c.InBounds(map) && !c.Fogged(map) && c.GetThingList(map).Count == 0 && wall.CanDesignateCell(c).Accepted);
  using (NativeInputEvent.Simulate()) wall.DesignateSingleCell(guestWallCell);
 }

 /// <summary>Guest: enable god mode, spawn steel, complete a project and change the weather.</summary>
 internal static void GuestUse(Pawn actor, Map map) {
  guestSteelCell = FreeCell(map, actor.Position);
  guestSteelBefore = map.listerThings.ThingsOfDef(ThingDefOf.Steel).Sum(t => t.stackCount);
  DevTools.SetGodMode(true);
  DevTools.SpawnThing(ThingDefOf.Steel, 75, guestSteelCell, map);
  guestResearch = DefDatabase<ResearchProjectDef>.AllDefs.Where(d => !d.IsFinished && d != Find.ResearchManager.GetProject())
   .OrderBy(d => d.defName).First();
  DevTools.FinishResearch(guestResearch);
  weatherBefore = map.weatherManager.curWeather;
  guestWeather = DefDatabase<WeatherDef>.GetNamed(weatherBefore.defName == "Rain" ? "Clear" : "Rain");
  DevTools.SetWeather(guestWeather, map);
  guestPlant = map.listerThings.ThingsInGroup(ThingRequestGroup.Plant).OfType<Plant>()
   .FirstOrDefault(plant => plant.Growth < 0.5f);
  if (guestPlant != null && DevTools.TryArea(map, guestPlant.Position, guestPlant.Position, out var plantArea))
   DevTools.RunArea(DevTools.AreaAction.Grow, map, plantArea);
  Log.Message("[RimCoop QA CMD] dev tools: god mode on, 75 steel at " + guestSteelCell + " at tick " + Find.TickManager.TicksGame);
 }

 /// <summary>Guest, a while later: with the host's permission the commands took effect, otherwise they were refused.</summary>
 internal static (bool pass, string detail) GuestCheck(Map map) {
  bool expect = GenCommandLine.CommandLineArgPassed("rimcoopqadevexpect");
  int steel = map.listerThings.ThingsOfDef(ThingDefOf.Steel).Sum(t => t.stackCount) - guestSteelBefore;
  bool god = DebugSettings.godMode;
  bool refused = Session.NoticesShown.Any(n => n.Contains("Host has not allowed"));
  bool built = guestWallCell.IsValid && guestWallCell.GetEdifice(map)?.def == ThingDefOf.Wall;
  bool researchFinished = guestResearch?.IsFinished == true;
  bool weatherChanged = map.weatherManager.curWeather == guestWeather;
  bool grewPlant = guestPlant?.Growth >= 1f;
  bool areaJournal = DevJournal.Entries.Any(entry => entry.Command == "dev.area" && entry.Failed == !expect &&
   entry.Actor == Session.PlayerName && entry.Tick >= 0);
  // Allowed: god mode is on for this guest only (the shared list holds just its scope). Refused: the host
  // did not allow guests cheats, so the tools are closed here and nothing was sent.
  bool onlyMine = DevTools.GodScopesText == Session.LocalScope;
  bool closed = !DevTools.CanUse;
  bool pass = guestPlant != null && (expect ? areaJournal && god && onlyMine && steel == 75 && built && researchFinished && weatherChanged && grewPlant
   : closed && !god && steel == 0 && !researchFinished && !weatherChanged && !grewPlant);
  if (weatherChanged && weatherBefore != null) DevTools.SetWeather(weatherBefore, map);
  if (god) DevTools.SetGodMode(false);
  return (pass, "expected " + (expect ? "allowed" : "refused") + ": god=" + god + " steel+" + steel + " finishedWall=" + built + " research=" + researchFinished + " weather=" + weatherChanged + " areaGrowth=" + grewPlant + " areaJournal=" + areaJournal + " refusedNotice=" + refused + " godOnlyMine=" + onlyMine + " toolsClosed=" + closed + " godScopes=" + DevTools.GodScopesText.Length / 32);
 }
}
}
#endif
