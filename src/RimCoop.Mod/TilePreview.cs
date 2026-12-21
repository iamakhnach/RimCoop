using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// A picture of the map a world tile will get, for a given reroll number (<see cref="MapReroll"/>), made by
/// running the game's own terrain generation steps with the same seeds on a throwaway map.
///
/// What runs: the generation steps of the settlement map generator plus the tile's mutators and biome, sorted
/// and seeded exactly as MapGenerator.GenerateContentsIntoMap does it (seed = HashCombineInt(map seed,
/// SeedPart + earlier steps with the same SeedPart)), of which only the terrain ones are executed:
/// elevation and fertility, the mutators' post-elevation step (coast, lake, caves, river...), terrain and the
/// mutators' post-terrain step. Mountains are the cells where GenStep_RocksFromGrid would put rock (elevation
/// above 0.7 and no cave); no thing is spawned. The picture therefore shows land, water, soil types,
/// mountains and caves, not ruins, plants or animals; nor the glaciers of glacial plains (their own step
/// places ice as things). The kind of stone in a mountain is the game's own answer for the cell
/// (GenStep_RocksFromGrid.RockDefAt). Pollution comes from the game's pollution step: how much of the map is
/// polluted is exact, where the spots lie is not (they depend on the number the map gets when it is made, on the
/// colonists' starting place and on ruins), so the window calls them approximate.
///
/// Isolation, because this runs in a co-op game: the map is never added to the game; Verse.Rand is pushed
/// and popped around everything; every counter of the UniqueIDsManager is restored afterwards; the
/// generator's static working data and rock noises are cleared afterwards; the program state is
/// MapInitializing during the build, as in the game's own generation, and restored; only the game's own map components are
/// constructed (other mods' MapComponents are not created for a preview map). It runs from a window update,
/// outside any input event, so none of RimCoop's input captures treat it as a player's action.
/// </summary>
internal static class TilePreview {
 internal static bool Generating;

 // The geyser step runs too, on a map without a single thing: these stand in for the rock it would find
 // there (RocksFromGrid: rock above elevation 0.7 outside caves, a roof from 0.728) and for what it does
 // to it (GeyserPatches).
 internal static Result? Running;
 internal static readonly HashSet<IntVec3> Cleared = new HashSet<IntVec3>();
 internal static bool RockAt(IntVec3 c) => !Cleared.Contains(c) && (MapGenerator.Elevation?[c] ?? 0f) > 0.7f && (MapGenerator.Caves?[c] ?? 0f) <= 0f;
 internal static bool RoofAt(IntVec3 c) => (MapGenerator.Elevation?[c] ?? 0f) > 0.728f;
 static readonly FieldInfo usedSpots = AccessTools.Field(typeof(GenStep_Scatterer), "usedSpots");

 static readonly Action clearWorkingData = AccessTools.MethodDelegate<Action>(AccessTools.Method(typeof(MapGenerator), "ClearWorkingData"));
 static readonly AccessTools.FieldRef<WorldObject, PlanetTile> objectTile = AccessTools.FieldRefAccess<WorldObject, PlanetTile>("tile");
 static readonly FieldInfo[] idCounters = typeof(UniqueIDsManager).GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).Where(f => f.FieldType == typeof(int)).ToArray();
 static readonly HashSet<Type> terrainSteps = new HashSet<Type> {
  typeof(GenStep_ElevationFertility), typeof(GenStep_MutatorPostElevationFertility), typeof(GenStep_Terrain), typeof(GenStep_MutatorPostTerrain), typeof(GenStep_ScatterGeysers),
 };
 static readonly Dictionary<TerrainDef, Color> colors = new Dictionary<TerrainDef, Color>();
 static readonly Color Mountain = new Color(0.36f, 0.34f, 0.31f), MountainHigh = new Color(0.24f, 0.23f, 0.21f);

 /// <summary>The colours of the fertility view, in the order of its legend.</summary>
 internal static readonly (string Key, Color Color)[] Soils = {
  ("SoilRich", new Color(0.55f, 0.88f, 0.30f)), ("SoilNormal", new Color(0.31f, 0.56f, 0.25f)), ("SoilPoor", new Color(0.72f, 0.61f, 0.25f)),
  ("SoilNone", new Color(0.47f, 0.40f, 0.37f)), ("Rock", new Color(0.21f, 0.21f, 0.22f)), ("Water", new Color(0.17f, 0.31f, 0.52f)),
 };

 internal sealed class Result {
  public Texture2D? Texture; public string? Error; public float Millis; public int Mountain, Water, Cells;
  /// <summary>The same map painted by how well things grow on it, and the cells of each kind of ground.</summary>
  public Texture2D? Fertility; public int Rich, Normal, Poor;
  /// <summary>Where the game will put steam geysers (their lower left cell).</summary>
  public readonly List<IntVec3> Geysers = new List<IntVec3>();
  /// <summary>The same map with the mountains painted by their stone, and the cells of each stone.</summary>
  public Texture2D? Stones; public readonly Dictionary<ThingDef, int> StoneCells = new Dictionary<ThingDef, int>();
  /// <summary>The same map with the polluted ground; made only when asked for (<see cref="HasPollution"/>).</summary>
  public Texture2D? Pollution; public bool HasPollution; public int Polluted;
  /// <summary>Per cell: the stone standing there, null on open ground.</summary>
  public ThingDef?[] Stone = Array.Empty<ThingDef?>();
  /// <summary>Per cell: whether the ground is polluted.</summary>
  public bool[] Dirty = Array.Empty<bool>();
  /// <summary>Per cell (index z * width + x): the terrain and whether rock stands there (for checks).</summary>
  public TerrainDef?[] Terrain = Array.Empty<TerrainDef?>(); public bool[] Rock = Array.Empty<bool>();
 }

 /// <summary>The settlement map generator: the map a colony founded on the tile gets.</summary>
 static MapGeneratorDef Generator => MapGeneratorDefOf.Base_Player;

 /// <summary>The size the colony's map will have. Before the game starts that is the size picked on the starting
 /// site page (GameInitData; the game copies it into the world only when the game begins), afterwards the world's. While a game runs the setup data is not asked:
 /// the "new wanderers" dialog makes one of its own, with the default size 250.</summary>
 internal static IntVec3 MapSize => Current.ProgramState != ProgramState.Playing && Find.GameInitData is GameInitData init && init.mapSize > 0
  ? new IntVec3(init.mapSize, 1, init.mapSize) : Find.World.info.initialMapSize;

 // The colours of the pollution view.
 internal static readonly Color DirtyColor = new Color(0.62f, 0.30f, 0.62f), CleanColor = new Color(0.38f, 0.47f, 0.33f), NeverDirtyColor = new Color(0.21f, 0.21f, 0.22f);
 static readonly Color StoneViewWater = new Color(0.12f, 0.19f, 0.29f);
 static List<ThingDef>? stoneDefs;

 /// <summary>The colour of a stone in the stone view. The stones' own greys can hardly be told apart, so every
 /// natural rock among the loaded defs (mods' too) gets a hue of its own, the same on every tile.</summary>
 internal static Color StoneColor(ThingDef stone) {
  stoneDefs ??= DefDatabase<ThingDef>.AllDefs.Where(d => d.building != null && d.building.isNaturalRock && !d.building.isResourceRock).OrderBy(d => d.defName, StringComparer.Ordinal).ToList();
  int i = Math.Max(0, stoneDefs.IndexOf(stone));
  return Color.HSVToRGB((0.08f + i * 0.618f) % 1f, 0.45f, i % 2 == 0 ? 0.80f : 0.62f);
 }

 static readonly AccessTools.FieldRef<PollutionGrid, BoolGrid> pollutionCells = AccessTools.FieldRefAccess<PollutionGrid, BoolGrid>("grid");
 static readonly FieldInfo playerStart = AccessTools.Field(typeof(MapGenerator), "playerStartSpotInt");
 static readonly FieldInfo nextMapId = AccessTools.Field(typeof(UniqueIDsManager), "nextMapID");

 internal static void SetPolluted(PollutionGrid grid, IntVec3 c, bool polluted) => pollutionCells(grid).Set(c, polluted);

 /// <summary>The game's pollution step. It weighs cells by the colonists' starting place, which is not known here
 /// (the middle of the map stands in), and by a noise seeded with the map's number (the next free one stands in).</summary>
 static void Pollute(GenStep step, Map map) {
  var savedStart = playerStart.GetValue(null);
  int savedId = map.uniqueID;
  try {
   playerStart.SetValue(null, map.Center);
   map.uniqueID = (int)nextMapId.GetValue(Find.UniqueIDsManager);
   step.Generate(map, default);
  } finally { map.uniqueID = savedId; playerStart.SetValue(null, savedStart); }
 }

 /// <param name="pollution">Also spread the pollution (slow on a badly polluted tile, so only for its view).</param>
 internal static Result Generate(PlanetTile tile, int reroll, bool pollution = false) {
  var result = new Result();
  if (Generating) { result.Error = "busy"; return result; }
  var watch = Stopwatch.StartNew();
  var ids = Find.UniqueIDsManager;
  var savedIds = idCounters.Select(f => f.GetValue(ids)).ToArray();
  var savedBeingGenerated = MapGenerator.mapBeingGenerated;
  var savedState = Current.ProgramState;
  var size = MapSize;   // before the program state changes below
  Generating = true;
  Running = result;
  Cleared.Clear();
  // As GenerateMap does: while a map is initializing, terrain changes skip their in-game effects
  // (water bodies, map drawing, room updates) that a map under construction does not have yet.
  Current.ProgramState = ProgramState.MapInitializing;
  Rand.PushState();
  try {
   clearWorkingData();
   var parent = new MapParent { def = WorldObjectDefOf.Settlement };
   objectTile(parent) = tile;
   var map = new Map { uniqueID = -0x52434F, generatorDef = Generator };
   map.info.Size = size;
   map.info.parent = parent;
   map.events = new MapEvents(map);
   MapGenerator.mapBeingGenerated = map;
   // As GenerateMap: the map seed is set before the components are built (some draw random numbers), and
   // the tile mutators start from the stream they leave (coast direction, river course).
   int seed = MapReroll.Mix(Gen.HashCombineInt(Find.World.info.Seed, tile.GetHashCode()), reroll);
   Rand.Seed = seed;
   map.ConstructComponents();   // other mods' MapComponents are skipped while Generating (TilePreviewComponentsPatch)
   foreach (var mutator in map.TileInfo.Mutators) {
    try { mutator.Worker?.Init(map); } catch (Exception e) { Log.Warning("[RimCoop] Map preview: mutator " + mutator.defName + " could not start: " + e); }
   }
   // As GenerateContentsIntoMap: the rock type noises from the map seed before the steps (RockDefAt reads them).
   Rand.Seed = seed;
   RockNoises.Init(map);
   var steps = StepsFor(map);
   for (int i = 0; i < steps.Count; i++) {
    var def = steps[i];
    if (def.genStep == null) continue;
    bool pollutes = def.genStep is GenStep_Pollution;
    if (pollutes ? !pollution || !ModsConfig.BiotechActive || map.TileInfo.pollution <= 0f : !terrainSteps.Contains(def.genStep.GetType())) continue;
    int part = def.genStep.SeedPart, earlier = 0;
    for (int j = 0; j < i; j++) if (steps[j].genStep?.SeedPart == part) earlier++;
    Rand.PushState(Gen.HashCombineInt(seed, part + earlier));
    try { if (pollutes) Pollute(def.genStep, map); else def.genStep.Generate(map, default); }
    catch (Exception e) { Log.Warning("[RimCoop] Map preview: step " + def.defName + " failed: " + e); }
    finally {
     Rand.PopState();
     // The step object belongs to the game: a step that failed half way must not keep its spots.
     if (def.genStep is GenStep_Scatterer) (usedSpots.GetValue(def.genStep) as System.Collections.IList)?.Clear();
    }
   }
   result.HasPollution = pollution;
   result.Texture = Draw(map, result);
  } catch (Exception e) {
   result.Error = e.Message;
   Log.Warning("[RimCoop] Map preview could not be made: " + e);
  } finally {
   RockNoises.Reset();
   clearWorkingData();
   MapGenerator.mapBeingGenerated = savedBeingGenerated;
   for (int i = 0; i < idCounters.Length; i++) idCounters[i].SetValue(ids, savedIds[i]);
   Rand.PopState();
   Current.ProgramState = savedState;
   Generating = false;
   Running = null;
   Cleared.Clear();
  }
  result.Millis = (float)watch.Elapsed.TotalMilliseconds;
  return result;
 }

 /// <summary>The generation steps of the map, as MapGenerator.GenerateMap collects and GenerateContentsIntoMap sorts them.</summary>
 static List<GenStepDef> StepsFor(Map map) {
  IEnumerable<GenStepDef> steps = Generator.genSteps.Where(g => g != GenStepDefOf.ReserveGravshipArea);
  foreach (var mutator in map.TileInfo.Mutators) if (mutator.extraGenSteps != null) steps = steps.Concat(mutator.extraGenSteps);
  var biome = map.Biome;
  if (biome?.extraGenSteps != null) steps = steps.Concat(biome.extraGenSteps);
  if (biome?.preventGenSteps != null) steps = steps.Where(g => !biome.preventGenSteps.Contains(g));
  foreach (var mutator in map.TileInfo.Mutators) if (mutator.preventGenSteps != null) { var m = mutator; steps = steps.Where(g => !m.preventGenSteps.Contains(g)); }
  var list = steps.Distinct().ToList();
  list.RemoveAll(a => list.Any(b => b.preventsGenSteps != null && b.preventsGenSteps.Contains(a)));
  return list.OrderBy(g => g.order).ThenBy(g => g.index).ToList();
 }

 // ---- the picture ----

 static Texture2D Draw(Map map, Result result) {
  var size = map.Size;
  var pixels = new Color32[size.x * size.z];
  var soil = new Color32[pixels.Length];
  var stones = new Color32[pixels.Length];
  var dirt = new Color32[result.HasPollution ? pixels.Length : 0];
  result.Terrain = new TerrainDef?[pixels.Length]; result.Rock = new bool[pixels.Length];
  result.Stone = new ThingDef?[pixels.Length]; result.Dirty = new bool[pixels.Length];
  var elevation = MapGenerator.Elevation;
  var caves = MapGenerator.Caves;
  bool waterTile = map.TileInfo.WaterCovered;
  foreach (var c in map.AllCells) {
   Color color;
   int kind;   // index in Soils
   float e = elevation?[c] ?? 0f;
   int index = c.z * size.x + c.x;
   result.Terrain[index] = map.terrainGrid.TerrainAt(c);
   if (!waterTile && !Cleared.Contains(c) && e > 0.7f && (caves?[c] ?? 0f) <= 0f) { color = Color.Lerp(Mountain, MountainHigh, Mathf.InverseLerp(0.7f, 1.2f, e)); result.Mountain++; result.Rock[index] = true; kind = 4; }
   else {
    var terrain = result.Terrain[index];
    color = terrain == null ? Color.black : ColorOf(terrain);
    float fertility = terrain?.fertility ?? 0f;
    if (terrain != null && terrain.IsWater) { result.Water++; kind = 5; }
    else if (fertility > 1.05f) { result.Rich++; kind = 0; }
    else if (fertility >= 0.95f) { result.Normal++; kind = 1; }
    else if (fertility > 0f) { result.Poor++; kind = 2; }
    else kind = 3;
   }
   pixels[index] = color;
   if (kind == 4) {
    var stone = GenStep_RocksFromGrid.RockDefAt(c);
    result.Stone[index] = stone;
    result.StoneCells.TryGetValue(stone, out int n);
    result.StoneCells[stone] = n + 1;
    stones[index] = StoneColor(stone);
   }
   else if (kind == 5) stones[index] = StoneViewWater;
   else { float grey = 0.12f + 0.30f * color.grayscale; stones[index] = new Color(grey, grey, grey); }
   if (result.HasPollution) {
    bool dirty = kind != 4 && map.pollutionGrid.IsPolluted(c);
    if (dirty) { result.Dirty[index] = true; result.Polluted++; }
    dirt[index] = dirty ? DirtyColor : kind != 4 && (result.Terrain[index]?.canBePolluted ?? false) ? CleanColor : NeverDirtyColor;
   }
   soil[index] = Soils[kind].Color;
   result.Cells++;
  }
  result.Fertility = Picture(size, soil);
  result.Stones = Picture(size, stones);
  if (result.HasPollution) result.Pollution = Picture(size, dirt);
  return Picture(size, pixels);
 }

 static Texture2D Picture(IntVec3 size, Color32[] pixels) {
  var tex = new Texture2D(size.x, size.z, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
  tex.SetPixels32(pixels);
  tex.Apply(false);
  return tex;
 }

 internal static Color ColorFor(TerrainDef? def) => def == null ? Color.black : ColorOf(def);

 /// <summary>The average colour of a terrain's texture (read back through a small render texture, cached).</summary>
 static Color ColorOf(TerrainDef def) {
  if (colors.TryGetValue(def, out var cached)) return cached;
  Color color = def.IsWater ? (def.passability == Traversability.Impassable ? new Color(0.13f, 0.25f, 0.45f) : new Color(0.24f, 0.40f, 0.58f)) : new Color(0.45f, 0.40f, 0.30f);
  if (!def.IsWater) {
   try {
    var source = def.graphic?.MatSingle?.mainTexture;
    if (source != null) {
     var rt = RenderTexture.GetTemporary(8, 8, 0, RenderTextureFormat.ARGB32);
     var previous = RenderTexture.active;
     Graphics.Blit(source, rt);
     RenderTexture.active = rt;
     var read = new Texture2D(8, 8, TextureFormat.RGBA32, false);
     read.ReadPixels(new Rect(0, 0, 8, 8), 0, 0);
     read.Apply(false);
     RenderTexture.active = previous;
     RenderTexture.ReleaseTemporary(rt);
     var px = read.GetPixels();
     UnityEngine.Object.Destroy(read);
     var sum = new Color(0, 0, 0, 0);
     foreach (var p in px) sum += p;
     sum /= px.Length;
     var tint = def.graphic.color;
     color = new Color(sum.r * tint.r, sum.g * tint.g, sum.b * tint.b, 1f);
    }
   } catch (Exception e) { Log.Warning("[RimCoop] Map preview: no colour for terrain " + def.defName + ": " + e.Message); }
  }
  color.a = 1f;
  colors[def] = color;
  return color;
 }
}

/// <summary>While a preview map is built, only the game's own map components are created: other mods'
/// MapComponents may register themselves somewhere in their constructors, and a preview must not change the game.</summary>
[HarmonyPatch(typeof(Map), "FillComponents")]
static class TilePreviewComponentsPatch {
 static bool Prefix(Map __instance) {
  if (!TilePreview.Generating) return true;
  var custom = __instance.generatorDef?.customMapComponents ?? new List<Type>();
  foreach (var type in typeof(MapComponent).AllSubclassesNonAbstract().Concat(custom).Where(t => t.Assembly == typeof(Map).Assembly).Distinct()) {
   if (__instance.GetComponent(type) != null) continue;
   try { __instance.components.Add((MapComponent)Activator.CreateInstance(type, __instance)); }
   catch (Exception e) { Log.Warning("[RimCoop] Map preview: map component " + type.Name + " could not be made: " + e.GetBaseException().Message); }
  }
  // As the game's FillComponents ends: the river and lake mutators read these.
  __instance.roadInfo = __instance.GetComponent<RoadInfo>();
  __instance.waterInfo = __instance.GetComponent<WaterInfo>();
  return false;
 }
}

/// <summary>The game's geyser step on a preview map: it takes the same random numbers and the same spots, but
/// places nothing, only writes down where each geyser goes.</summary>
[HarmonyPatch(typeof(GenStep_ScatterThings))]
static class GeyserPatches {
 delegate bool Rotation(GenStep_ScatterThings step, IntVec3 loc, Map map, out Rot4 rot);
 static readonly Rotation rotation = AccessTools.MethodDelegate<Rotation>(AccessTools.Method(typeof(GenStep_ScatterThings), "TryGetRandomValidRotation"));

 [HarmonyPatch("CanScatterAt"), HarmonyPrefix]
 static bool CanScatter(GenStep_ScatterThings __instance, IntVec3 loc, ref bool __result) {
  if (!TilePreview.Generating || !(__instance is GenStep_ScatterGeysers)) return true;
  bool free = !TilePreview.RoofAt(loc);
  foreach (var c in GenAdj.OccupiedRect(loc, __instance.thingDef.defaultPlacingRot, __instance.thingDef.size)) free &= c.x < MapGenerator.mapBeingGenerated.Size.x && c.z < MapGenerator.mapBeingGenerated.Size.z && !TilePreview.RockAt(c);
  if (free) return true;
  __result = false;
  return false;
 }

 [HarmonyPatch("ScatterAt"), HarmonyPrefix]
 static bool Scatter(GenStep_ScatterThings __instance, IntVec3 loc, Map map) {
  if (!TilePreview.Generating || !(__instance is GenStep_ScatterGeysers)) return true;
  if (!rotation(__instance, loc, map, out _)) return false;
  if (__instance.clearSpaceSize > 0) foreach (var c in GridShapeMaker.IrregularLump(loc, map, __instance.clearSpaceSize)) TilePreview.Cleared.Add(c);
  TilePreview.Running?.Geysers.Add(loc);
  return false;
 }
}

/// <summary>The pollution step on a preview map: the mountains are not there as things, and polluting a cell must
/// only mark it (the game also redraws the map and tells the water bodies).</summary>
[HarmonyPatch(typeof(PollutionGrid))]
static class PreviewPollutionPatches {
 [HarmonyPatch(nameof(PollutionGrid.EverPollutable)), HarmonyPrefix]
 static bool EverPollutable(IntVec3 cell, ref bool __result) {
  if (!TilePreview.Generating || !cell.InBounds(MapGenerator.mapBeingGenerated) || !TilePreview.RockAt(cell)) return true;
  __result = false;
  return false;
 }

 [HarmonyPatch(nameof(PollutionGrid.SetPolluted)), HarmonyPrefix]
 static bool SetPolluted(PollutionGrid __instance, IntVec3 cell, bool isPolluted) {
  if (!TilePreview.Generating) return true;
  if (cell.InBounds(MapGenerator.mapBeingGenerated)) TilePreview.SetPolluted(__instance, cell, isPolluted);
  return false;
 }
}

/// <summary>The preview of a world tile's map: browse the variants (locally, nothing changes) and pick one for everyone.</summary>
internal sealed class TilePreviewWindow : Window {
 readonly PlanetTile tile;
 int shown;               // the variant on screen
 int generatedFor = -1;   // the variant the texture shows
 IntVec3 generatedSize;   // the map size it was made for
 TilePreview.Result? result;
 enum View { Terrain, Soil, Stone, Pollution }
 View painted;            // what the picture is painted by
 Vector2 sideScroll;
 float sideHeight;
 List<(string Header, List<(string Name, string Value)> Lines)>? about;
 float aboutAt;           // when the tile's description was last read
 static bool showGeysers;          // kept while the game runs: the player's own view, nothing shared

 const float Header = 62f, TabHeight = 30f, ToggleHeight = 28f, LegendHeight = 22f, NavHeight = 40f, PickHeight = 42f, SideWidth = 300f, Between = 14f;
 const float Around = Header + TabHeight + 6f + ToggleHeight + 6f + 6f + LegendHeight + 4f + NavHeight;   // everything above and below the map

 public override Vector2 InitialSize {
  get {
   float height = Mathf.Min(754f, UI.screenHeight - 20f);
   return new Vector2(height - 2f * Margin - Around + Between + SideWidth + 2f * Margin, height);
  }
 }

 internal TilePreviewWindow(PlanetTile tile) {
  this.tile = tile;
  shown = RerolledMapSeeds.Get()?.Count(tile) ?? 0;
  doCloseX = true; closeOnClickedOutside = false; absorbInputAroundWindow = false; forcePause = false; preventCameraMotion = false; draggable = true;
 }

 public override void WindowUpdate() {
  base.WindowUpdate();
  // Opened on the starting site page: it goes when the setup moves on. Left open, the next page opened
  // above it, and a click where its buttons had been pressed that page's Next.
  if (Current.ProgramState == ProgramState.Entry && !(Find.WindowStack.Windows.LastOrDefault(w => w is Page) is Page_SelectStartingSite)) { Close(false); return; }
  bool pollution = painted == View.Pollution;
  if ((generatedFor == shown && generatedSize == TilePreview.MapSize && (!pollution || result == null || result.HasPollution || result.Error != null)) || MapReroll.HasMap(tile)) return;
  // Outside any input event: none of RimCoop's input captures sees the generation as the player's action.
  Free();
  result = TilePreview.Generate(tile, shown, pollution);
  generatedFor = shown;
  generatedSize = TilePreview.MapSize;
  Log.Message("[RimCoop] Map preview of tile " + tile + ", variant " + shown + ": " + result.Millis.ToString("F0") + " ms" + (result.Error != null ? ", error " + result.Error : "") + ".");
 }

 public override void DoWindowContents(Rect inRect) {
  int chosen = RerolledMapSeeds.Get()?.Count(tile) ?? 0;
  // A guest on the copied starting site page only looks: the variant is the host's to pick.
  bool guest = SetupMirror.Active;
  bool hasMap = MapReroll.HasMap(tile);
  bool ready = !hasMap && generatedFor == shown && result != null;
  var info = Find.WorldGrid[tile];

  // header: title, what kind of tile it is, and whether the variant on screen is the picked one
  var (badge, color) = guest ? (CoopUi.T("MapPreview.GuestBadge"), CoopUi.Warn)
   : shown == chosen ? (CoopUi.T("MapPreview.Chosen").CapitalizeFirst(), CoopUi.Good)
   : (CoopUi.T("MapPreview.NotChosen").CapitalizeFirst(), CoopUi.Subtle);
  float badgeWidth = Text.CalcSize(badge).x + 24f;
  var badgeRect = new Rect(inRect.xMax - 34f - badgeWidth, inRect.y + 2f, badgeWidth, 28f);
  Text.Font = GameFont.Medium;
  Widgets.Label(new Rect(inRect.x, inRect.y, badgeRect.x - inRect.x - 8f, 32f), CoopUi.T("MapPreview.Title"));
  Text.Font = GameFont.Small;
  Widgets.DrawBoxSolid(badgeRect, new Color(color.r, color.g, color.b, 0.16f));
  GUI.color = new Color(color.r, color.g, color.b, 0.7f);
  Widgets.DrawBox(badgeRect);
  Centered(badgeRect, badge, color);
  if (info != null) {
   string about = info.PrimaryBiome.LabelCap;
   if (info.hilliness != Hilliness.Undefined) about += " · " + info.hilliness.GetLabelCap();
   GUI.color = CoopUi.Subtle;
   Widgets.Label(new Rect(inRect.x, inRect.y + 32f, inRect.width, 24f), about.Truncate(inRect.width));
   GUI.color = Color.white;
  }

  // left: the view switch, the map, its legend, browsing
  float side = inRect.width - SideWidth - Between;
  float y = inRect.y + Header;
  var labels = new List<string> { CoopUi.T("MapPreview.ViewTerrain"), CoopUi.T("MapPreview.ViewSoil"), CoopUi.T("MapPreview.ViewStone") };
  if (ModsConfig.BiotechActive) labels.Add(CoopUi.T("MapPreview.ViewPollution"));
  int tab = CoopUi.Tabs(new Rect(inRect.x, y, side, TabHeight), labels.ToArray(), (int)painted);
  if (tab >= 0) painted = (View)tab;
  y += TabHeight + 6f;
  float toggleWidth = (side - 6f) / 2f;
  if (CoopUi.SecondaryButton(new Rect(inRect.x, y, toggleWidth, ToggleHeight), CoopUi.T(showGeysers ? "MapPreview.HideGeysers" : "MapPreview.ShowGeysers"))) showGeysers = !showGeysers;
  y += ToggleHeight + 6f;
  var frame = new Rect(inRect.x, y, side, side);
  var picture = frame.ContractedBy(6f);
  CoopUi.Panel(frame);
  Widgets.DrawBoxSolid(picture, new Color(0.08f, 0.08f, 0.08f));
  if (hasMap) Centered(picture.ContractedBy(10f), CoopUi.T("MapPreview.HasMap"), CoopUi.Warn);
  else if (!ready) {
   LoadingMascot.Draw(new Rect(picture.x, picture.center.y - 60f, picture.width, 88f), LoadingMascot.Scene.Map);
   Centered(new Rect(picture.x, picture.center.y + 34f, picture.width, 26f), CoopUi.T("MapPreview.Making"), CoopUi.Subtle);
  }
  else if (result!.Texture != null) {
   GUI.DrawTexture(picture, Painted(result), ScaleMode.ScaleToFit);
   if (showGeysers) Geysers(picture, result);
   UnderCursor(picture, result, painted);
  }
  else Centered(picture.ContractedBy(10f), CoopUi.T("MapPreview.Failed", result.Error ?? "?"), CoopUi.Bad);
  y = frame.yMax + 6f;
  var legend = new Rect(inRect.x, y, side, LegendHeight);
  if (painted != View.Terrain) Legend(legend, LegendOf(painted, ready ? result : null));
  else Centered(legend, CoopUi.T(showGeysers ? "MapPreview.Hover" : "MapPreview.HoverPlain"), CoopUi.Subtle, GameFont.Tiny);
  y += LegendHeight + 4f;
  const float navWidth = 140f;
  if (CoopUi.SecondaryButton(new Rect(inRect.x, y, navWidth, NavHeight), "◀ " + CoopUi.T("MapPreview.Previous"), shown > 0)) shown--;
  Text.Font = GameFont.Medium;
  Centered(new Rect(inRect.x + navWidth, y, side - 2f * navWidth, NavHeight),
   shown == 0 ? CoopUi.T("MapPreview.Original") : CoopUi.T("MapPreview.Variant", shown), CoopUi.Accent);
  Text.Font = GameFont.Small;
  if (CoopUi.SecondaryButton(new Rect(inRect.x + side - navWidth, y, navWidth, NavHeight), CoopUi.T("MapPreview.Next") + " ▶", shown < MapReroll.MaxVariant)) shown++;

  // right: what is on this map, the tile's climate, its stone and features
  float x = inRect.x + side + Between;
  bool counted = ready && result!.Texture != null && result.Cells > 0;
  string Share(int cells) => counted ? (100f * cells / result!.Cells).ToString("0") + "%" : "—";
  var list = new Rect(x, inRect.y + Header, SideWidth, inRect.height - Header - PickHeight - 48f);
  bool scrolls = sideHeight > list.height;
  float width = SideWidth - (scrolls ? 18f : 0f);
  var view = new Rect(0f, 0f, width, sideHeight);
  Widgets.BeginScrollView(list, ref sideScroll, view);
  y = Card(0f, width, CoopUi.T("MapPreview.CardMap"), new List<(string, string)> {
   (CoopUi.T("MapPreview.SoilRich"), Share(result?.Rich ?? 0)),
   (CoopUi.T("MapPreview.SoilNormal"), Share(result?.Normal ?? 0)),
   (CoopUi.T("MapPreview.SoilPoor"), Share(result?.Poor ?? 0)),
   (CoopUi.T("MapPreview.Mountains"), Share(result?.Mountain ?? 0)),
   (CoopUi.T("MapPreview.Water"), Share(result?.Water ?? 0)),
   (CoopUi.T("MapPreview.Geysers"), counted ? result!.Geysers.Count.ToString() : "—"),
   (CoopUi.T("MapPreview.Size"), counted ? result!.Texture!.width + "×" + result.Texture.height : "—"),
  }, 0f);
  if (info != null) {
   // Some values follow the game's date (grazing, winter travel); once a second is enough.
   if (about == null || Time.realtimeSinceStartup - aboutAt > 1f) { about = About(tile, info); aboutAt = Time.realtimeSinceStartup; }
   foreach (var (header, lines) in about) y = Card(0f, width, header, lines, y + 8f);
  }
  sideHeight = y;
  Widgets.EndScrollView();

  var pick = new Rect(x, inRect.yMax - PickHeight, SideWidth, PickHeight);
  Centered(new Rect(x, pick.y - 40f, SideWidth, 36f), CoopUi.T(guest ? "MapPreview.GuestPickTip" : "MapPreview.Note"), CoopUi.Subtle, GameFont.Tiny);
  string pickLabel = CoopUi.T(shown == chosen && !guest ? "MapPreview.PickDone" : "MapPreview.Pick");
  if (CoopUi.PrimaryButton(pick, pickLabel, shown != chosen && !hasMap && !guest)) MapReroll.Send(tile, shown);
  if (guest) TooltipHandler.TipRegion(pick, CoopUi.T("MapPreview.GuestPickTip"));
 }

 /// <summary>A card of "name: value" lines; a value too long for its line goes under the name, a line
 /// without a name is a paragraph. Returns its bottom.</summary>
 static float Card(float x, float cardWidth, string header, List<(string Name, string Value)> lines, float y) {
  float width = cardWidth - 2f * CoopUi.CardPad;
  bool Beside((string Name, string Value) l) => l.Name.Length > 0 && Text.CalcSize(l.Name).x + Text.CalcSize(l.Value).x + 12f <= width;
  var heights = lines.Select(l => Beside(l) ? 22f
   : (l.Name.Length > 0 ? Text.CalcHeight(l.Name, width) : 0f) + Text.CalcHeight(l.Value, width) + 2f).ToArray();
  var card = new Rect(x, y, cardWidth, CoopUi.CardHead + 4f + heights.Sum() + 6f);
  CoopUi.Panel(card);
  CoopUi.CardTitle(card, header);
  float line = y + CoopUi.CardHead + 4f;
  for (int i = 0; i < lines.Count; i++) {
   var (name, value) = lines[i];
   var r = new Rect(x + CoopUi.CardPad, line, width, heights[i]);
   float nameHeight = Beside(lines[i]) ? 22f : name.Length > 0 ? Text.CalcHeight(name, width) : 0f;
   GUI.color = CoopUi.Subtle;
   if (name.Length > 0) Widgets.Label(new Rect(r.x, r.y, width, nameHeight), name);
   GUI.color = Color.white;
   if (Beside(lines[i])) {
    Text.Anchor = TextAnchor.UpperRight;
    Widgets.Label(r, value);
    Text.Anchor = TextAnchor.UpperLeft;
   }
   else Widgets.Label(new Rect(r.x, r.y + nameHeight, width, r.height - nameHeight), value);
   line += heights[i];
  }
  return card.yMax;
 }

 /// <summary>Everything the game's own tile tab says about the tile, in the game's words, with the
 /// descriptions of its features and biome.</summary>
 static List<(string, List<(string, string)>)> About(PlanetTile tile, Tile info) {
  var biome = info.PrimaryBiome;
  var climate = new List<(string, string)> {
   ("AvgTemp".Translate(), GenTemperature.GetAverageTemperatureLabel(tile)),
   ("OutdoorGrowingPeriod".Translate(), GrowingPeriod(tile)),
   ("Rainfall".Translate(), info.rainfall.ToString("F0") + " mm"),
   ("AnimalsCanGrazeNow".Translate(), VirtualPlantsUtility.EnvironmentAllowsEatingVirtualPlantsNowAt(tile) ? "Yes".Translate() : "No".Translate()),
  };
  var ground = new List<(string, string)>();
  if (info.hilliness != Hilliness.Undefined) ground.Add(("Terrain".Translate(), info.HillinessLabel.GetLabelCap()));
  if (info is SurfaceTile surface) {
   if (surface.Rivers != null && surface.Rivers.Count > 0) ground.Add(("River".Translate(), surface.Rivers.OrderByDescending(r => r.river.degradeThreshold).First().river.LabelCap));
   if (surface.Roads != null && surface.Roads.Count > 0) ground.Add(("Road".Translate(), surface.Roads.Select(r => r.road.label).Distinct().ToCommaList().CapitalizeFirst()));
  }
  if (!Find.World.Impassable(tile)) {
   var travel = (WorldPathGrid.CalculatedMovementDifficultyAt(tile, false) * Find.WorldGrid.GetRoadMovementDifficultyMultiplier(tile, PlanetTile.Invalid)).ToString("0.#");
   if (WorldPathGrid.WillWinterEverAffectMovementDifficulty(tile) && WorldPathGrid.GetCurrentWinterMovementDifficultyOffset(tile) < 2f)
    travel += " (" + "MovementDifficultyOffsetInWinter".Translate("+" + 2f.ToString("0.#")) + ")";
   ground.Add(("MovementDifficulty".Translate(), travel));
  }
  if (biome.canBuildBase) ground.Add(("StoneTypesHere".Translate(), Find.World.NaturalRockTypesIn(tile).Select(d => d.label).ToCommaList().CapitalizeFirst()));
  ground.Add(("Elevation".Translate(), info.Layer.Def.elevationString.Formatted(info.elevation.ToString("F0"))));
  ground.Add(("Forageability".Translate(), biome.foragedFood != null && biome.forageability > 0f
   ? biome.forageability.ToStringPercent() + " (" + biome.foragedFood.label + ")" : "0%"));
  ground.Add(("AverageDiseaseFrequency".Translate(), (60f / biome.diseaseMtbDays).ToString("F1") + " " + "PerYear".Translate()));
  if (ModsConfig.BiotechActive) {
   ground.Add(("TilePollution".Translate(), info.pollution.ToStringPercent()));
   ground.Add(("TilePollutionNearby".Translate(), WorldPollutionUtility.CalculateNearbyPollutionScore(tile).ToStringByStyle(ToStringStyle.FloatTwo)));
  }
  ground.Add(("TimeZone".Translate(), GenDate.TimeZoneAt(Find.WorldGrid.LongLatOf(tile).x).ToStringWithSign()));

  var cards = new List<(string, List<(string, string)>)> { (CoopUi.T("MapPreview.CardClimate"), climate), (CoopUi.T("MapPreview.CardTile"), ground) };
  var features = new List<(string, string)>();
  if (ModsConfig.OdysseyActive && info.Landmark != null) features.Add((info.Landmark.name, info.Landmark.def.description ?? ""));
  foreach (var mutator in info.Mutators) features.Add((mutator.LabelCap, mutator.description ?? ""));
  if (features.Count > 0) cards.Add((CoopUi.T("MapPreview.CardFeatures"), features));
  if (!biome.description.NullOrEmpty()) cards.Add((biome.LabelCap, new List<(string, string)> { ("", biome.description) }));
  return cards;
 }

 /// <summary>The game's text without the brackets it comes in when it names dates.</summary>
 static string GrowingPeriod(PlanetTile tile) {
  string text = Zone_Growing.GrowingQuadrumsDescription(tile).Trim();
  return text.StartsWith("(") && text.EndsWith(")") ? text.Substring(1, text.Length - 2) : text;
 }

 /// <summary>The picture of the chosen view; the plain terrain until the pollution has been spread.</summary>
 Texture2D Painted(TilePreview.Result map) => (painted switch {
  View.Soil => map.Fertility, View.Stone => map.Stones, View.Pollution => map.Pollution, _ => map.Texture,
 }) ?? map.Texture!;

 static List<(Color Color, string Text)> LegendOf(View view, TilePreview.Result? map) {
  if (view == View.Soil) return TilePreview.Soils.Select(s => (s.Color, CoopUi.T("MapPreview." + s.Key + "Short"))).ToList();
  var list = new List<(Color, string)>();
  if (view == View.Stone) {
   if (map != null) foreach (var e in map.StoneCells.OrderByDescending(e => e.Value).ThenBy(e => e.Key.defName, StringComparer.Ordinal))
    list.Add((TilePreview.StoneColor(e.Key), e.Key.LabelCap + " " + (100f * e.Value / Math.Max(1, map.Mountain)).ToString("0") + "%"));
   if (list.Count == 0) list.Add((Color.clear, CoopUi.T("MapPreview.NoStone")));
   return list;
  }
  list.Add((TilePreview.DirtyColor, CoopUi.T("MapPreview.Polluted")));
  list.Add((TilePreview.CleanColor, CoopUi.T("MapPreview.Clean")));
  list.Add((TilePreview.NeverDirtyColor, CoopUi.T("MapPreview.NeverPolluted")));
  list.Add((Color.clear, CoopUi.T("MapPreview.PollutionApprox")));
  return list;
 }

 static void Legend(Rect r, List<(Color Color, string Text)> entries) {
  float width = r.width / entries.Count;
  Text.Font = GameFont.Tiny;
  for (int i = 0; i < entries.Count; i++) {
   var (color, text) = entries[i];
   float x = r.x + i * width, indent = color.a > 0f ? 14f : 0f;
   if (indent > 0f) Widgets.DrawBoxSolid(new Rect(x, r.y + 6f, 10f, 10f), color);
   var label = new Rect(x + indent, r.y + 2f, width - indent - 2f, 20f);
   Widgets.Label(label, text.Truncate(label.width));
   TooltipHandler.TipRegion(label, text);
  }
  Text.Font = GameFont.Small;
 }

 static readonly Color GeyserMark = new Color(1f, 0.32f, 0.22f);

 /// <summary>Where the picture of the map lies inside its frame, and the width of one cell there.</summary>
 static Rect Drawn(Rect picture, TilePreview.Result map, out float scale) {
  int width = map.Texture!.width, height = map.Texture.height;
  scale = Mathf.Min(picture.width / width, picture.height / height);
  return new Rect(picture.center.x - width * scale / 2f, picture.center.y - height * scale / 2f, width * scale, height * scale);
 }

 static Rect GeyserRect(Rect drawn, float scale, IntVec3 g) =>
  new Rect(drawn.x + (g.x + 1f) * scale - 7f, drawn.yMax - (g.z + 1f) * scale - 7f, 14f, 14f);

 static void Geysers(Rect picture, TilePreview.Result map) {
  var drawn = Drawn(picture, map, out float scale);
  foreach (var g in map.Geysers) {
   var mark = GeyserRect(drawn, scale, g);
   Widgets.DrawBoxSolid(mark, new Color(0f, 0f, 0f, 0.85f));
   Widgets.DrawBoxSolid(mark.ContractedBy(2f), Color.white);
   Widgets.DrawBoxSolid(mark.ContractedBy(4f), GeyserMark);
  }
 }

 /// <summary>The ground of the cell under the mouse, in a corner of the picture.</summary>
 static void UnderCursor(Rect picture, TilePreview.Result map, View view) {
  if (!Mouse.IsOver(picture)) return;
  var drawn = Drawn(picture, map, out float scale);
  int width = map.Texture!.width, height = map.Texture.height;
  var mouse = Event.current.mousePosition;
  if (!drawn.Contains(mouse)) return;
  int cx = Mathf.Clamp((int)((mouse.x - drawn.x) / scale), 0, width - 1);
  int cz = Mathf.Clamp((int)((drawn.yMax - mouse.y) / scale), 0, height - 1);
  int i = cz * width + cx;
  var terrain = map.Terrain[i];
  string text = map.Rock[i] ? map.Stone[i]?.LabelCap.ToString() ?? CoopUi.T("MapPreview.Rock")
   : view == View.Pollution && map.HasPollution ? CoopUi.T(map.Dirty[i] ? "MapPreview.Polluted" : terrain?.canBePolluted == true ? "MapPreview.Clean" : "MapPreview.NeverPolluted")
   : terrain == null ? "—"
   : CoopUi.T("MapPreview.Cell", terrain.LabelCap, terrain.fertility.ToStringPercent());
  if (showGeysers && map.Geysers.Any(g => GeyserRect(drawn, scale, g).Contains(mouse))) text = ThingDefOf.SteamGeyser.LabelCap;
  var box = new Rect(drawn.x + 6f, drawn.yMax - 32f, Mathf.Min(drawn.width - 12f, Text.CalcSize(text).x + 20f), 26f);
  Widgets.DrawBoxSolid(box, new Color(0f, 0f, 0f, 0.75f));
  Centered(box, text.Truncate(box.width - 8f), Color.white);
 }

 static void Centered(Rect r, string text, Color color, GameFont? font = null) {
  var previous = Text.Font;
  if (font != null) Text.Font = font.Value;
  Text.Anchor = TextAnchor.MiddleCenter;
  GUI.color = color;
  Widgets.Label(r, text);
  GUI.color = Color.white;
  Text.Anchor = TextAnchor.UpperLeft;
  Text.Font = previous;
 }

 public override void PostClose() { base.PostClose(); Free(); }

 void Free() {
  if (result?.Texture != null) UnityEngine.Object.Destroy(result.Texture);
  if (result?.Fertility != null) UnityEngine.Object.Destroy(result.Fertility);
  if (result?.Stones != null) UnityEngine.Object.Destroy(result.Stones);
  if (result?.Pollution != null) UnityEngine.Object.Destroy(result.Pollution);
  result = null;
 }
}
}
