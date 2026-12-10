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
/// places ice as things).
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

 static readonly Action clearWorkingData = AccessTools.MethodDelegate<Action>(AccessTools.Method(typeof(MapGenerator), "ClearWorkingData"));
 static readonly AccessTools.FieldRef<WorldObject, PlanetTile> objectTile = AccessTools.FieldRefAccess<WorldObject, PlanetTile>("tile");
 static readonly FieldInfo[] idCounters = typeof(UniqueIDsManager).GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).Where(f => f.FieldType == typeof(int)).ToArray();
 static readonly HashSet<Type> terrainSteps = new HashSet<Type> {
  typeof(GenStep_ElevationFertility), typeof(GenStep_MutatorPostElevationFertility), typeof(GenStep_Terrain), typeof(GenStep_MutatorPostTerrain),
 };
 static readonly Dictionary<TerrainDef, Color> colors = new Dictionary<TerrainDef, Color>();
 static readonly Color Mountain = new Color(0.36f, 0.34f, 0.31f), MountainHigh = new Color(0.24f, 0.23f, 0.21f);

 internal sealed class Result {
  public Texture2D? Texture; public string? Error; public float Millis; public int Mountain, Water, Cells;
  /// <summary>Per cell (index z * width + x): the terrain and whether rock stands there (for checks).</summary>
  public TerrainDef?[] Terrain = Array.Empty<TerrainDef?>(); public bool[] Rock = Array.Empty<bool>();
 }

 /// <summary>The settlement map generator: the map a colony founded on the tile gets.</summary>
 static MapGeneratorDef Generator => MapGeneratorDefOf.Base_Player;

 internal static Result Generate(PlanetTile tile, int reroll) {
  var result = new Result();
  if (Generating) { result.Error = "busy"; return result; }
  var watch = Stopwatch.StartNew();
  var ids = Find.UniqueIDsManager;
  var savedIds = idCounters.Select(f => f.GetValue(ids)).ToArray();
  var savedBeingGenerated = MapGenerator.mapBeingGenerated;
  var savedState = Current.ProgramState;
  Generating = true;
  // As GenerateMap does: while a map is initializing, terrain changes skip their in-game effects
  // (water bodies, map drawing, room updates) that a map under construction does not have yet.
  Current.ProgramState = ProgramState.MapInitializing;
  Rand.PushState();
  try {
   clearWorkingData();
   var size = Find.World.info.initialMapSize;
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
    if (def.genStep == null || !terrainSteps.Contains(def.genStep.GetType())) continue;
    int part = def.genStep.SeedPart, earlier = 0;
    for (int j = 0; j < i; j++) if (steps[j].genStep?.SeedPart == part) earlier++;
    Rand.PushState(Gen.HashCombineInt(seed, part + earlier));
    try { def.genStep.Generate(map, default); }
    catch (Exception e) { Log.Warning("[RimCoop] Map preview: step " + def.defName + " failed: " + e); }
    finally { Rand.PopState(); }
   }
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
  var tex = new Texture2D(size.x, size.z, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
  var pixels = new Color32[size.x * size.z];
  result.Terrain = new TerrainDef?[pixels.Length]; result.Rock = new bool[pixels.Length];
  var elevation = MapGenerator.Elevation;
  var caves = MapGenerator.Caves;
  bool waterTile = map.TileInfo.WaterCovered;
  foreach (var c in map.AllCells) {
   Color color;
   float e = elevation?[c] ?? 0f;
   int index = c.z * size.x + c.x;
   result.Terrain[index] = map.terrainGrid.TerrainAt(c);
   if (!waterTile && e > 0.7f && (caves?[c] ?? 0f) <= 0f) { color = Color.Lerp(Mountain, MountainHigh, Mathf.InverseLerp(0.7f, 1.2f, e)); result.Mountain++; result.Rock[index] = true; }
   else {
    var terrain = result.Terrain[index];
    color = terrain == null ? Color.black : ColorOf(terrain);
    if (terrain != null && terrain.IsWater) result.Water++;
   }
   pixels[index] = color;
   result.Cells++;
  }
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

/// <summary>The preview of a world tile's map: browse the variants (locally, nothing changes) and pick one for everyone.</summary>
internal sealed class TilePreviewWindow : Window {
 readonly PlanetTile tile;
 int shown;               // the variant on screen
 int generatedFor = -1;   // the variant the texture shows
 TilePreview.Result? result;

 public override Vector2 InitialSize => new Vector2(560f, Mathf.Min(780f, UI.screenHeight - 20f));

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
  if (generatedFor == shown || MapReroll.HasMap(tile)) return;
  // Outside any input event: none of RimCoop's input captures sees the generation as the player's action.
  Free();
  result = TilePreview.Generate(tile, shown);
  generatedFor = shown;
  Log.Message("[RimCoop] Map preview of tile " + tile + ", variant " + shown + ": " + result.Millis.ToString("F0") + " ms" + (result.Error != null ? ", error " + result.Error : "") + ".");
 }

 const float Header = 62f, NavHeight = 40f, StatHeight = 50f, NoteHeight = 22f, PickHeight = 42f;
 const float Footer = 8f + NavHeight + 8f + StatHeight + 4f + NoteHeight + 6f + PickHeight;

 public override void DoWindowContents(Rect inRect) {
  int chosen = RerolledMapSeeds.Get()?.Count(tile) ?? 0;
  // A guest on the copied starting site page only looks: the variant is the host's to pick.
  bool guest = SetupMirror.Active;
  bool hasMap = MapReroll.HasMap(tile);
  bool ready = !hasMap && generatedFor == shown && result != null;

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
  var info = Find.WorldGrid[tile];
  if (info != null) {
   string about = info.PrimaryBiome.LabelCap;
   if (info.hilliness != Hilliness.Undefined) about += " · " + info.hilliness.GetLabelCap();
   GUI.color = CoopUi.Subtle;
   Widgets.Label(new Rect(inRect.x, inRect.y + 32f, inRect.width, 24f), about.Truncate(inRect.width));
   GUI.color = Color.white;
  }

  // the map in a frame
  float side = Mathf.Min(inRect.width, inRect.height - Header - Footer);
  var frame = new Rect(inRect.x + (inRect.width - side) / 2f, inRect.y + Header, side, side);
  var picture = frame.ContractedBy(6f);
  CoopUi.Panel(frame);
  Widgets.DrawBoxSolid(picture, new Color(0.08f, 0.08f, 0.08f));
  if (hasMap) Centered(picture.ContractedBy(10f), CoopUi.T("MapPreview.HasMap"), CoopUi.Warn);
  else if (!ready) {
   LoadingMascot.Draw(new Rect(picture.x, picture.center.y - 60f, picture.width, 88f), LoadingMascot.Scene.Map);
   Centered(new Rect(picture.x, picture.center.y + 34f, picture.width, 26f), CoopUi.T("MapPreview.Making"), CoopUi.Subtle);
  }
  else if (result!.Texture != null) GUI.DrawTexture(picture, result.Texture, ScaleMode.ScaleToFit);
  else Centered(picture.ContractedBy(10f), CoopUi.T("MapPreview.Failed", result.Error ?? "?"), CoopUi.Bad);

  // browsing: previous, the variant on screen, next
  float y = frame.yMax + 8f;
  const float navWidth = 150f;
  if (CoopUi.SecondaryButton(new Rect(inRect.x, y, navWidth, NavHeight), "◀ " + CoopUi.T("MapPreview.Previous"), shown > 0)) shown--;
  Text.Font = GameFont.Medium;
  Centered(new Rect(inRect.x + navWidth, y, inRect.width - 2f * navWidth, NavHeight),
   shown == 0 ? CoopUi.T("MapPreview.Original") : CoopUi.T("MapPreview.Variant", shown), CoopUi.Accent);
  Text.Font = GameFont.Small;
  if (CoopUi.SecondaryButton(new Rect(inRect.xMax - navWidth, y, navWidth, NavHeight), CoopUi.T("MapPreview.Next") + " ▶", shown < MapReroll.MaxVariant)) shown++;
  y += NavHeight + 8f;

  // numbers of the map on screen
  bool counted = ready && result!.Texture != null && result.Cells > 0;
  float tileWidth = (inRect.width - 2f * 8f) / 3f;
  Stat(new Rect(inRect.x, y, tileWidth, StatHeight), CoopUi.T("MapPreview.Mountains"),
   counted ? Mathf.RoundToInt(100f * result!.Mountain / result.Cells) + "%" : "—");
  Stat(new Rect(inRect.x + tileWidth + 8f, y, tileWidth, StatHeight), CoopUi.T("MapPreview.Water"),
   counted ? Mathf.RoundToInt(100f * result!.Water / result.Cells) + "%" : "—");
  Stat(new Rect(inRect.x + 2f * (tileWidth + 8f), y, tileWidth, StatHeight), CoopUi.T("MapPreview.Size"),
   counted ? result!.Texture!.width + "×" + result.Texture.height : "—");
  y += StatHeight + 4f;
  Centered(new Rect(inRect.x, y, inRect.width, NoteHeight), CoopUi.T(guest ? "MapPreview.GuestPickTip" : "MapPreview.Note"), CoopUi.Subtle, GameFont.Tiny);
  y += NoteHeight + 6f;

  var pick = new Rect(inRect.x, y, inRect.width, PickHeight);
  string pickLabel = CoopUi.T(shown == chosen && !guest ? "MapPreview.PickDone" : "MapPreview.Pick");
  if (CoopUi.PrimaryButton(pick, pickLabel, shown != chosen && !hasMap && !guest)) MapReroll.Send(tile, shown);
  if (guest) TooltipHandler.TipRegion(pick, CoopUi.T("MapPreview.GuestPickTip"));
 }

 static void Stat(Rect r, string label, string value) {
  CoopUi.Panel(r);
  Centered(new Rect(r.x, r.y + 4f, r.width, 18f), label, CoopUi.Subtle, GameFont.Tiny);
  Centered(new Rect(r.x, r.y + 22f, r.width, 24f), value, Color.white);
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

 void Free() { if (result?.Texture != null) UnityEngine.Object.Destroy(result.Texture); result = null; }
}
}
