#if RIMCOOP_QA
using System;
using System.Linq;
using System.Reflection;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RimCoop {
/// <summary>
/// -rimcoopqapreviewcheck (with -quicktest): the tile map preview against the real map.
/// For an empty land tile next to the colony: previews of variants 0 and 3 must leave the game unchanged
/// (Rand state, every UniqueIDsManager counter, maps, world objects) and differ from each other; then
/// variant 3 is picked, a player settlement is founded there and its map generated the game's way, and the
/// preview's rock, terrain, kinds of stone and ores are compared with the map cell by cell.
/// Log lines: "[RimCoop QA PREVIEW] ..." and "[RimCoop QA PREVIEW DONE] PASS|FAIL".
/// </summary>
static class PreviewCheck {
 static bool done;
 static int waitFrames;
 static readonly FieldInfo[] counters = typeof(UniqueIDsManager).GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).Where(f => f.FieldType == typeof(int)).ToArray();

 static int shotFrames = -1;
 static PlanetTile windowTile = PlanetTile.Invalid;

 // ---- co-op: a variant picked by the guest must give the host the same map (qa/run.sh compares the hashes) ----

 internal const int RerollVariant = 3;
 internal static bool WindowOpened;
 static bool subscribed;
 static readonly System.Collections.Generic.List<(PlanetTile tile, int n)> pendingHashes = new System.Collections.Generic.List<(PlanetTile, int)>();

 /// <summary>Guest scenario: picks variant 3 for an empty land tile next to the colony (a command, like the window's button).</summary>
 internal static PlanetTile SendReroll(Map map) {
  var grid = Find.WorldGrid;
  var l = new System.Collections.Generic.List<PlanetTile>(); grid.GetTileNeighbors(map.Tile, l);
  var tile = l.FirstOrDefault(t => !grid[t].WaterCovered && grid[t].hilliness != Hilliness.Impassable && !Find.WorldObjects.AnyWorldObjectAt(t));
  if (!tile.Valid) { Log.Message("[RimCoop QA CMD] no empty tile for the map reroll"); return tile; }
  // As a player would: select the tile, press the "Tile map" button (RimCoop's gizmo capture must press
  // a window-only button locally), the window builds the preview; then pick the variant.
  Find.WorldSelector.ClearSelection();
  Find.WorldSelector.SelectedTile = tile;
  var button = MapReroll.Gizmos().OfType<Command>().FirstOrDefault();
  if (button != null) using (NativeInputEvent.Simulate()) button.ProcessInput(new UnityEngine.Event { type = UnityEngine.EventType.MouseUp });
  WindowOpened = Find.WindowStack.IsOpen<TilePreviewWindow>();
  Log.Message("[RimCoop QA CMD] pressed the Tile map button: " + (button != null ? button.Label : "missing") + ", window " + (WindowOpened ? "open" : "not open"));
  MapReroll.Send(tile, RerollVariant);
  Log.Message("[RimCoop QA CMD] picked map variant " + RerollVariant + " for tile " + tile + " at tick " + Find.TickManager.TicksGame);
  return tile;
 }

 /// <summary>Host and guest: after a variant is applied, the preview of that variant, hashed, outside the shared simulation.</summary>
 static void ReportRerolls() {
  if (!subscribed) { subscribed = true; MapReroll.Changed += (tile, n) => pendingHashes.Add((tile, n)); }
  if (pendingHashes.Count == 0 || Session.InSimulation || LongEventHandler.AnyEventNowOrWaiting) return;
  foreach (var (tile, n) in pendingHashes.ToList()) {
   var r = TilePreview.Generate(tile, n);
   uint h = 2166136261;
   for (int i = 0; i < r.Terrain.Length; i++) { h = (h ^ (uint)(r.Terrain[i]?.shortHash ?? 0)) * 16777619; h = (h ^ (r.Rock[i] ? 1u : 0u)) * 16777619; }
   if (r.Texture != null) UnityEngine.Object.Destroy(r.Texture);
   Log.Message("[RimCoop QA REROLL " + (Session.Hosting ? "HOST" : "CLIENT") + "] tile=" + tile + " variant=" + n + " cells=" + r.Cells + " hash=" + h.ToString("x8"));
  }
  pendingHashes.Clear();
 }

 internal static void Update() {
  if (Session.Hosting || Session.Connected) ReportRerolls();
  if (!GenCommandLine.CommandLineArgPassed("rimcoopqapreviewcheck")) return;
  if (shotFrames >= 0) { Screenshot(); return; }
  if (done) return;
  if (Current.ProgramState != ProgramState.Playing || Find.CurrentMap == null || ++waitFrames < 120) return;
  done = true;
  try { Run(); } catch (Exception e) { Log.Error("[RimCoop QA PREVIEW DONE] FAIL exception " + e); }
  // The window itself: opened on another empty tile, shown on the world map, captured a few seconds later.
  var grid = Find.WorldGrid;
  var l = new System.Collections.Generic.List<PlanetTile>(); grid.GetTileNeighbors(Find.CurrentMap.Tile, l);
  windowTile = l.FirstOrDefault(t => !grid[t].WaterCovered && !Find.WorldObjects.AnyWorldObjectAt(t));
  if (windowTile.Valid) { CameraJumper.TryJump(new GlobalTargetInfo(windowTile)); Find.WorldSelector.ClearSelection(); Find.WorldSelector.SelectedTile = windowTile; shotFrames = 0; }
 }

 static float lastFrameAt, longestFrame;
 static int longestAt;

 static void Screenshot() {
  float now = UnityEngine.Time.realtimeSinceStartup;
  if (shotFrames > 0 && now - lastFrameAt > longestFrame) { longestFrame = now - lastFrameAt; longestAt = shotFrames; }
  lastFrameAt = now;
  ++shotFrames;
  if (shotFrames == 120) {
   // The tile's world map buttons, with "Tile map" among them; then the window, opened the way the button does.
   Capture("preview-button.png");
   MapReroll.OpenPreview(windowTile);
   return;
  }
  if (shotFrames != 240) return;
  Log.Message("[RimCoop QA PREVIEW] longest frame after switching to the world map and opening the window: " + (longestFrame * 1000f).ToString("F0") + " ms (frame " + longestAt + ")");
  Capture("preview-window.png");
 }

 static void Capture(string name) {
  var path = System.IO.Path.Combine(GenFilePaths.SaveDataFolderPath, name);
  Type.GetType("UnityEngine.ScreenCapture, UnityEngine.ScreenCaptureModule")?.GetMethod("CaptureScreenshot", new[] { typeof(string) })?.Invoke(null, new object[] { path });
  Log.Message("[RimCoop QA PREVIEW] screenshot " + path);
 }

 static int pictures;

 /// <summary>The preview and the real map drawn with the preview's colours, side by side in one PNG (in the save data folder).</summary>
 static void SavePictures(PlanetTile tile, TilePreview.Result preview, Map map) {
  try {
   int w = map.Size.x, h = map.Size.z;
   var both = new UnityEngine.Texture2D(w * 2 + 8, h, UnityEngine.TextureFormat.RGBA32, false);
   var left = preview.Texture!.GetPixels32();
   var real = new UnityEngine.Color32[w * h];
   foreach (var c in map.AllCells) {
    var e = c.GetEdifice(map);
    bool rock = e?.def.building?.isNaturalRock == true;
    var t = map.terrainGrid.TerrainAt(c);
    real[c.z * w + c.x] = rock ? new UnityEngine.Color(0.36f, 0.34f, 0.31f) : TilePreview.ColorFor(t);
   }
   var row = new UnityEngine.Color32[both.width * h];
   for (int z = 0; z < h; z++) for (int x = 0; x < w; x++) { row[z * both.width + x] = left[z * w + x]; row[z * both.width + w + 8 + x] = real[z * w + x]; }
   both.SetPixels32(row); both.Apply(false);
   var path = System.IO.Path.Combine(GenFilePaths.SaveDataFolderPath, "preview-" + tile.tileId + ".png");
   var encode = Type.GetType("UnityEngine.ImageConversion, UnityEngine.ImageConversionModule")?.GetMethod("EncodeToPNG", new[] { typeof(UnityEngine.Texture2D) });
   System.IO.File.WriteAllBytes(path, (byte[])encode!.Invoke(null, new object[] { both }));
   UnityEngine.Object.Destroy(both);
   Log.Message("[RimCoop QA PREVIEW]   picture (left: preview, right: real map) " + path);
  } catch (Exception e) { Log.Warning("[RimCoop QA PREVIEW] picture failed: " + e.Message); }
 }

 static string State() {
  var ids = Find.UniqueIDsManager;
  return HarmonyLib.AccessTools.Field(typeof(Rand), "seed").GetValue(null) + ":" + HarmonyLib.AccessTools.Field(typeof(Rand), "iterations").GetValue(null) + "|" + string.Join(",", counters.Select(f => f.GetValue(ids))) + "|" + Find.Maps.Count + "|" + Find.WorldObjects.AllWorldObjects.Count;
 }

 static void Run() {
  var home = Find.CurrentMap.Tile;
  var grid = Find.WorldGrid;
  // Candidate tiles: up to 12 rings around the colony, empty land; tiles with mutators and hills first.
  var seen = new System.Collections.Generic.HashSet<PlanetTile> { home };
  var ring = new System.Collections.Generic.List<PlanetTile> { home };
  var candidates = new System.Collections.Generic.List<PlanetTile>();
  for (int r = 0; r < 12; r++) {
   var next = new System.Collections.Generic.List<PlanetTile>();
   foreach (var t in ring) { var l = new System.Collections.Generic.List<PlanetTile>(); grid.GetTileNeighbors(t, l); foreach (var n in l) if (seen.Add(n)) next.Add(n); }
   candidates.AddRange(next); ring = next;
  }
  var usable = candidates.Where(t => !grid[t].WaterCovered && grid[t].hilliness != Hilliness.Impassable && !Find.WorldObjects.AnyWorldObjectAt(t)).ToList();
  var picked = new System.Collections.Generic.List<PlanetTile>();
  string[] hard = { "Lake", "LavaFlow", "LavaCaves", "Lakeshore", "River", "Coast", "Caves" };
  foreach (var t in usable.OrderByDescending(t => grid[t].Mutators.Count(m => hard.Contains(m.defName))).ThenByDescending(t => grid[t].Mutators.Count()).ThenByDescending(t => (int)grid[t].hilliness)) {
   var key = string.Join(",", grid[t].Mutators.Select(m => m.defName).OrderBy(x => x)) + "/" + grid[t].hilliness;
   if (picked.Any(p => string.Join(",", grid[p].Mutators.Select(m => m.defName).OrderBy(x => x)) + "/" + grid[p].hilliness == key)) continue;
   picked.Add(t);
   if (picked.Count == 5) break;
  }
  if (picked.Count == 0) { Log.Error("[RimCoop QA PREVIEW DONE] FAIL no empty tile near the colony"); return; }
  bool ok = true;
  foreach (var tile in picked) ok &= Check(tile, picked.IndexOf(tile) % 2 == 0 ? 3 : 0);
  Log.Message("[RimCoop QA PREVIEW DONE] " + (ok ? "PASS" : "FAIL") + " (" + picked.Count + " tiles)");
 }

 static bool Check(PlanetTile tile, int variant) {
  var grid = Find.WorldGrid;
  string what = "tile " + tile + " " + grid[tile].PrimaryBiome?.defName + " " + grid[tile].hilliness + " mutators [" + string.Join(",", grid[tile].Mutators.Select(m => m.defName)) + "] variant " + variant;
  bool ok = true;
  string before = State();
  var p0 = TilePreview.Generate(tile, 0);
  var p3 = TilePreview.Generate(tile, 3);
  string after = State();
  bool unchanged = before == after;
  ok &= unchanged && p0.Texture != null && p3.Texture != null;
  int differ = 0;
  for (int i = 0; i < Math.Min(p0.Terrain.Length, p3.Terrain.Length); i++) if (p0.Terrain[i] != p3.Terrain[i] || p0.Rock[i] != p3.Rock[i]) differ++;
  ok &= differ > 0;
  var shown = variant == 3 ? p3 : p0;
  RerolledMapSeeds.Get()!.Set(tile, variant);
  SettleUtility.AddNewHome(tile, Faction.OfPlayer);
  var map = GetOrGenerateMapUtility.GetOrGenerateMap(tile, Find.World.info.initialMapSize, null);
  int stoneSame = 0, stoneCells = 0, oreSame = 0, oreReal = 0, oreShown = 0;
  int rockSame = 0, terrainSame = 0, terrainCells = 0, cells = 0, onlyPreviewRock = 0, onlyRealRock = 0;
  var confusions = new System.Collections.Generic.Dictionary<string, int>();
  foreach (var c in map.AllCells) {
   int i = c.z * map.Size.x + c.x;
   var edifice = c.GetEdifice(map);
   // Glacial plains: the biome's Glaciers step places solid ice as natural rock; the preview does not run it.
   bool rock = edifice?.def.building?.isNaturalRock == true && edifice.def.defName != "SolidIce";
   cells++;
   if (rock == shown.Rock[i]) rockSame++; else if (rock) onlyRealRock++; else onlyPreviewRock++;
   // Ores of the cheat mode: every ore vein on the map must be named by the preview (structures may have removed some).
   bool ore = edifice != null && TilePreview.IsOre(edifice.def);
   if (ore) { oreReal++; if (edifice!.def == shown.Ore[i]) oreSame++; }
   if (shown.Ore[i] != null) oreShown++;
   // The kind of stone: every plain rock wall (ores hide theirs) must be the stone the preview names.
   if (rock && shown.Rock[i] && !edifice!.def.building.isResourceRock) { stoneCells++; if (edifice.def == shown.Stone[i]) stoneSame++; }
   if (!rock && !shown.Rock[i]) {
    terrainCells++;
    var real = map.terrainGrid.TerrainAt(c);
    if (real == shown.Terrain[i]) terrainSame++;
    else { var k = real?.defName + "->" + shown.Terrain[i]?.defName; confusions.TryGetValue(k, out int n); confusions[k] = n + 1; }
   }
  }
  Log.Message("[RimCoop QA PREVIEW]   rock only on the map " + onlyRealRock + ", only in the preview " + onlyPreviewRock + "; terrain map->preview: " + string.Join(", ", confusions.OrderByDescending(x => x.Value).Take(6).Select(x => x.Key + " " + x.Value)));
  float rockPct = 100f * rockSame / Math.Max(1, cells), terrainPct = 100f * terrainSame / Math.Max(1, terrainCells);
  float stonePct = stoneCells == 0 ? 100f : 100f * stoneSame / stoneCells;
  float orePct = oreReal == 0 ? 100f : 100f * oreSame / oreReal;
  ok &= rockPct >= 97f && terrainPct >= 90f && stonePct >= 99f && orePct >= 95f;
  // The ancient danger and the hives are only expectations: written down, not judged.
  var caskets = map.listerThings.ThingsOfDef(ThingDefOf.AncientCryptosleepCasket);
  var hives = map.listerThings.ThingsOfDef(ThingDefOf.Hive);
  Log.Message("[RimCoop QA PREVIEW]   hidden: ore cells map/preview " + oreReal + "/" + oreShown + ", same " + orePct.ToString("F1") + "%; ancient danger expected " + (shown.Danger?.ToString() ?? "none") + " +" + shown.MoreDangers
   + ", caskets on the map " + caskets.Count + ", inside the expected place " + caskets.Count(t => shown.Danger?.Contains(t.Position) == true)
   + "; hives expected up to " + shown.Hives + ", on the map " + hives.Count + ", in the marked caves " + hives.Count(t => shown.HiveArea[t.Position.z * map.Size.x + t.Position.x]));
  if (pictures++ < 2) SavePictures(tile, shown, map);
  Log.Message("[RimCoop QA PREVIEW] " + what + ": state unchanged " + unchanged + (unchanged ? "" : " (" + before + " -> " + after + ")") + ", ms " + p0.Millis.ToString("F0") + "/" + p3.Millis.ToString("F0")
   + ", variants differ in " + differ + " cells, rock matches " + rockPct.ToString("F1") + "%, terrain " + terrainPct.ToString("F1") + "%, stone " + stonePct.ToString("F1") + "% -> " + (ok ? "ok" : "BAD"));
  return ok;
 }
}
}
#endif
