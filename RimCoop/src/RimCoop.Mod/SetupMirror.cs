using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using System.Xml;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// While the host sets up a new colony, a guest sees the game's own setup windows, drawn on the guest's
/// computer from a copy of the host's setup: the same scenario list, storyteller and difficulty, world
/// parameters, the same planet (the guest generates it from the host's recipe and checks it is the
/// same), the ideoligion pages and the starting pawns (sent as save data). The guest can hover for
/// tooltips, scroll, and move the planet camera freely; clicks and keys in these windows do nothing.
/// A small bar above them has the chat and a button to return to the lobby. For a page the guest
/// cannot rebuild, the lobby shows the current setup step and its summary.
///
/// Host: <see cref="CaptureHost"/> adds to the lobby state what the guest needs every half second (the
/// window above the page, the selected tile, a fingerprint of the planet, the factions' ids, the game
/// setup data); <see cref="HostSendBlobs"/> sends the larger pieces (scenario, planet recipe, pawns,
/// ideoligions) when they changed. The planet recipe is taken where the game generates the world.
/// </summary>
internal static class SetupMirror {
 internal static readonly bool Disabled = GenCommandLine.CommandLineArgPassed("rimcoopnosetupmirror");

 enum Need { Nothing, Game, World, Pawns }

 static readonly Dictionary<string, Need> Pages = new Dictionary<string, Need>(StringComparer.Ordinal) {
  ["RimWorld.Page_SelectScenario"] = Need.Nothing,
  ["RimWorld.Page_SelectStoryteller"] = Need.Game,
  ["RimWorld.Page_CreateWorldParams"] = Need.Game,
  ["RimWorld.Page_SelectStartingSite"] = Need.World,
  ["RimWorld.Page_ChooseIdeoPreset"] = Need.World,
  ["RimWorld.Page_ConfigureIdeo"] = Need.World,
  ["RimWorld.Page_ConfigureFluidIdeo"] = Need.World,
  ["RimWorld.Page_ConfigureStartingPawns"] = Need.Pawns,
 };

 internal static bool Supported(string type) => Pages.ContainsKey(type);

 /// <summary>Dialogs above a page that guests draw themselves (read-only).</summary>
 static readonly HashSet<string> Overlays = new HashSet<string>(StringComparer.Ordinal) { "RimWorld.Dialog_AnomalySettings", "RimWorld.Dialog_AdvancedGameConfig", "RimWorld.Dialog_ChooseMemes" };
 static Window? overlay;
 static string overlayType = "";

 /// <summary>The host's dialog above the page, as the guest's own read-only copy.</summary>
 static void SyncOverlay(LobbyState s) {
  HostPeek.Sync(mirror == null ? "" : s.Peek);
  if (!Overlays.Contains(s.Overlay) || mirror == null) { CloseOverlay(); return; }
  if (overlay == null || overlayType != s.Overlay || !Find.WindowStack.IsOpen(overlay)) {
   CloseOverlay();
   var t = GenTypes.GetTypeInAnyAssembly(s.Overlay);
   var ctor = t?.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).OrderBy(c => c.GetParameters().Length).FirstOrDefault();
   if (t == null || ctor == null) return;
   var parameters = ctor.GetParameters();
   // The editor needs its ideology before opening. Local callbacks are left unset on the guest.
   var args = parameters.Select(p => {
    if (p.ParameterType == typeof(Difficulty)) return FieldOf(mirror.GetType(), "difficultyValues")?.GetValue(mirror) ?? Find.Storyteller?.difficulty;
    if (p.ParameterType == typeof(PlanetTile)) return (object)(Find.WorldInterface?.SelectedTile ?? PlanetTile.Invalid);
    if (t == typeof(Dialog_ChooseMemes) && (p.ParameterType == typeof(Ideo) || p.ParameterType.IsEnum || p.ParameterType == typeof(bool))) {
     var field = s.OverlayFields.FirstOrDefault(f => f.Name == p.Name && f.Type == p.ParameterType.FullName);
     if (field != null && field.Value.Length > 0) return Parse(p.ParameterType, field.Value);
    }
    return p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null;
   }).ToArray();
   if (parameters.Where((p, i) => p.ParameterType == typeof(Ideo) && args[i] == null).Any()) return;
   var w = (Window)ctor.Invoke(args);
   w.doCloseX = false; w.doCloseButton = false; w.closeOnCancel = false; w.closeOnAccept = false; w.closeOnClickedOutside = false;
   overlay = w; overlayType = s.Overlay; overlayApplied = null;
   Find.WindowStack.Add(w);
  }
  if (ReferenceEquals(overlayApplied, s)) return;
  overlayApplied = s;
  ApplyFields(overlay, s.OverlayFields, false);
 }
 static LobbyState? overlayApplied;

 static void CloseOverlay() {
  var w = overlay;
  overlay = null; overlayType = "";
  if (w != null && Find.WindowStack != null && Find.WindowStack.IsOpen(w)) Find.WindowStack.TryRemove(w, false);
 }

 /// <summary>
 /// Pages where the guest may click to look around: which starting pawn is shown and whether clothes
 /// are drawn are the guest's own view. Anything else a click changes on the copy (the host's choices,
 /// the pawns themselves) is put back right after the click, and only read-only windows (info cards,
 /// genes) may open. Keys stay off everywhere (no typing into the host's names).
 /// </summary>
 static readonly Dictionary<string, string[]> InteractiveViews = new Dictionary<string, string[]>(StringComparer.Ordinal) {
  ["RimWorld.Page_ConfigureStartingPawns"] = new[] { "curPawnIndex", "renderClothes", "renderHeadgear" },
  ["RimWorld.Page_SelectScenario"] = new[] { "curScen" },
  // Clicking a storyteller's portrait shows that storyteller; difficulty stays the host's.
  ["RimWorld.Page_SelectStoryteller"] = new[] { "storyteller" },
  ["RimWorld.Page_ChooseIdeoPreset"] = new[] { "presetSelection", "selectedIdeo", "selectedStructure", "selectedStyles", "selectedStylesWithPriority", "classicIdeo" },
 };
 static readonly HashSet<string> Interactive = new HashSet<string>(InteractiveViews.Keys, StringComparer.Ordinal);
 static readonly HashSet<string> ViewFields = new HashSet<string>(InteractiveViews.Values.SelectMany(v => v), StringComparer.Ordinal);
 static bool siteStarted;

 /// <summary>Guest, every frame: whether this copy of the planet is ready, and the tile selected on the site page (for the host).</summary>
 static void SendStatus(LobbyState s) {
  string world = "";
  if (Pages.TryGetValue(s.PageType, out var need) && (need == Need.World || need == Need.Pawns))
   world = worldBad ? "bad" : worldReady && worldChecked ? "ready" : "generating";
  int tile = mirror is Page_SelectStartingSite && Find.WorldInterface != null && Find.WorldInterface.SelectedTile.Valid ? Find.WorldInterface.SelectedTile.tileId : -1;
  Session.SendLobbyStatus("world=" + world + "\ntile=" + tile);
 }

 /// <summary>The guest picked what to look at: the host's view fields are no longer copied onto the page.</summary>
 static bool ownView;
 /// <summary>While a guest's click on an interactive copy is handled.</summary>
 internal static bool InMirrorClick;
 internal static bool AllowedWhileLooking(Window w) => w is Dialog_InfoCard || w is ImmediateWindow || w.GetType().Name == "Dialog_ViewGenes" || OwnCode.Is(w.GetType().Assembly);

 // =====================================================================================
 // Host
 // =====================================================================================

 internal static string PawnRef(Pawn? p) {
  var list = Current.Game?.InitData?.startingAndOptionalPawns;
  int i = p == null || list == null ? -1 : list.IndexOf(p);
  return i < 0 ? "" : "#p" + i;
 }

 static bool IgnoredOverlay(Window w) => w is ImmediateWindow || w is FloatMenu || OwnCode.Is(w.GetType().Assembly);

 /// <summary>Host, with each lobby state: what the guest's copy needs besides the page's own fields.</summary>
 internal static void CaptureHost(LobbyState s, Window? page) {
  if (page != null) {
   var top = Find.WindowStack?.Windows.LastOrDefault(w => !IgnoredOverlay(w));
   // What guests cannot rebuild they get as text; a menu counts even above a dialog they can.
   var above = Find.WindowStack?.Windows.LastOrDefault(w => !(w is ImmediateWindow) && !OwnCode.Is(w.GetType().Assembly));
   if (above != null && !ReferenceEquals(above, page) && (above is FloatMenu || !Overlays.Contains(above.GetType().FullName ?? "")))
    s.Peek = HostPeek.Capture(page);
   if (top != null && !ReferenceEquals(top, page)) {
    s.Overlay = Clip(top.GetType().FullName ?? top.GetType().Name, 250);
    if (Overlays.Contains(s.Overlay)) Session.CaptureFields(top, s.OverlayFields);
   }
  }
  var init = Current.Game?.InitData;
  if (init != null) foreach (var f in typeof(GameInitData).GetFields(BindingFlags.Instance | BindingFlags.Public)) {
   var v = SimpleValue(f.FieldType, f.GetValue(init));
   if (v != null) s.InitFields.Add(new LobbyUiField { Name = f.Name, Type = f.FieldType.FullName ?? f.FieldType.Name, Value = v });
  }
  // A colony that is already loaded has no setup page: the world interface or the faction list may not exist yet.
  if (Current.Game?.World != null && Find.World != null) {
   var tile = Find.WorldInterface != null ? Find.WorldInterface.SelectedTile : PlanetTile.Invalid;
   s.SelectedTile = tile.Valid ? tile.tileId : -1;
   s.WorldSignature = Signature();
   var factions = Find.FactionManager?.AllFactionsListForReading;
   if (factions != null) s.FactionIds = Clip(string.Join(";", factions.Select(f => (f.def?.defName ?? "") + ":" + f.loadID)), 8000);
  }
 }

 static string Clip(string s, int max) => s.Length > max ? s.Substring(0, max) : s;

 static string? SimpleValue(Type t, object? v) {
  if (v == null) return t.IsValueType ? null : "";
  if (t == typeof(int) || t == typeof(bool) || t.IsEnum) return Convert.ToString(v, CultureInfo.InvariantCulture);
  if (t == typeof(float)) return ((float)v).ToString("R", CultureInfo.InvariantCulture);
  if (t == typeof(PlanetTile)) return ((PlanetTile)v).tileId.ToString(CultureInfo.InvariantCulture);
  if (typeof(Def).IsAssignableFrom(t)) return ((Def)v).defName;
  return null;
 }

 static World? signedWorld;
 static string signature = "";

 /// <summary>The planet's fingerprint: its name, seed and size, the factions and every settlement (all of them come from the generator's random numbers).</summary>
 static string Signature() {
  var world = Find.World;
  if (world == null) return "";
  if (ReferenceEquals(world, signedWorld)) return signature;
  // While a save is still loading (an older or newer game version, a world being set up) parts of the
  // world can be missing; the signature then waits for the next call instead of failing the lobby.
  if (world.info == null || world.grid == null || world.factionManager == null || world.worldObjects == null) return "";
  var sb = new StringBuilder();
  sb.Append(world.info.name).Append('|').Append(world.info.seedString).Append('|').Append(world.grid.TilesCount).Append('\n');
  var factions = world.factionManager.AllFactionsListForReading;
  foreach (var f in factions) if (f != null) sb.Append(f.def?.defName).Append(',').Append(f.Name).Append('\n');
  foreach (var settlement in world.worldObjects.Settlements) if (settlement != null) sb.Append(settlement.Tile.tileId).Append(',').Append(factions.IndexOf(settlement.Faction)).Append(',').Append(settlement.Name).Append('\n');
  signedWorld = world;
  return signature = SyncDigest.Combine(sb.ToString()).Substring(0, 32);
 }

 // ---- the planet recipe (taken where the game generates the world) ----

 static volatile string recipe = "";
 static Game? recipeGame;

 internal static void RecordRecipe(float coverage, string seed, OverallRainfall rainfall, OverallTemperature temperature, OverallPopulation population, LandmarkDensity landmarks, List<FactionDef> factions, float pollution) {
  if (!Session.Hosting || !Session.LobbyActive || Current.ProgramState != ProgramState.Entry || Current.Game == null) return;
  var inv = CultureInfo.InvariantCulture;
  var parts = new List<string> {
   coverage.ToString("R", inv), seed ?? "", ((int)rainfall).ToString(inv), ((int)temperature).ToString(inv), ((int)population).ToString(inv), ((int)landmarks).ToString(inv), pollution.ToString("R", inv),
   string.Join(",", (factions ?? new List<FactionDef>()).Select(f => f?.defName ?? "")),
   Ints(Current.Game.uniqueIDsManager),
   Current.Game.storyteller?.def?.defName ?? "", Current.Game.storyteller?.difficultyDef?.defName ?? "", Values(Current.Game.storyteller?.difficulty),
  };
  recipeGame = Current.Game;
  recipe = string.Join("\u001e", parts.Select(p => p.Replace("\u001e", "")));
 }

 /// <summary>The id counters ("name=value,…"): the guest generates the planet from the same ones, so every faction and pawn gets the same id.</summary>
 static string Ints(object? o) {
  if (o == null) return "";
  return string.Join(",", o.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Where(f => f.FieldType == typeof(int)).Select(f => f.Name + "=" + ((int)f.GetValue(o)).ToString(CultureInfo.InvariantCulture)));
 }

 static string Values(object? o) {
  if (o == null) return "";
  return string.Join(",", o.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public).Where(f => f.FieldType == typeof(float) || f.FieldType == typeof(bool) || f.FieldType == typeof(int))
   .Select(f => f.Name + "=" + Convert.ToString(f.GetValue(o), CultureInfo.InvariantCulture)));
 }

 static void SetInts(object o, string text, bool all) {
  foreach (var pair in text.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)) {
   int eq = pair.IndexOf('='); if (eq <= 0) continue;
   var f = o.GetType().GetField(pair.Substring(0, eq), BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
   if (f == null || f.IsInitOnly || (!all && !f.IsPublic)) continue;
   string v = pair.Substring(eq + 1);
   try {
    if (f.FieldType == typeof(int)) f.SetValue(o, int.Parse(v, CultureInfo.InvariantCulture));
    else if (f.FieldType == typeof(float)) f.SetValue(o, float.Parse(v, CultureInfo.InvariantCulture));
    else if (f.FieldType == typeof(bool)) f.SetValue(o, bool.Parse(v));
   } catch { }
  }
 }

 // ---- larger pieces, sent when they change ----

 static readonly Dictionary<string, (string hash, byte[] data)> hostBlobs = new Dictionary<string, (string, byte[])>(StringComparer.Ordinal);
 static readonly Dictionary<Peer, Dictionary<string, string>> sent = new Dictionary<Peer, Dictionary<string, string>>();
 internal static void ForgetPeers() => sent.Clear();
 static Game? blobGame, scenarioGame;
 static string pawnPrint = "", ideoPrint = "";
 static float pawnsAt = -100f, ideosAt = -100f;

 internal static void HostSendBlobs(List<Peer> guests) {
  if (!Session.Hosting || Disabled) return;
  foreach (var gone in sent.Keys.Where(p => !guests.Contains(p)).ToList()) sent.Remove(gone);
  if (guests.Count == 0) return;
  // A new game setup (the host went back to the main menu and started again): everything is new.
  if (!ReferenceEquals(blobGame, Current.Game)) { blobGame = Current.Game; hostBlobs.Clear(); pawnPrint = ideoPrint = ""; scenarioGame = null; }
  if (Current.ProgramState != ProgramState.Entry) return;
  float now = Time.realtimeSinceStartup;
  var page = Find.WindowStack?.Windows.LastOrDefault(w => w is Page);

  // The scenario: the one the host is looking at on the scenario page; once the game is set up, its scenario as it
  // was then (saved once per game: later saves may differ in details, and the guest would rebuild the planet).
  if (page is Page_SelectScenario) { if (AccessTools.Field(typeof(Page_SelectScenario), "curScen").GetValue(page) is Scenario looked) Put("scenario", Save(looked)); scenarioGame = null; }
  else if (Current.Game?.Scenario != null && !ReferenceEquals(scenarioGame, Current.Game)) { scenarioGame = Current.Game; Put("scenario", Save(Current.Game.Scenario)); }

  if (recipe.Length > 0 && ReferenceEquals(recipeGame, Current.Game)) Put("recipe", recipe);

  var init = Current.Game?.InitData;
  if (Current.Game?.World != null && init != null && init.startingAndOptionalPawns.Count > 0) {
   string print = PawnPrint(init);
   if (print != pawnPrint || now - pawnsAt > 6f) {
    pawnPrint = print; pawnsAt = now;
    var doc = new SetupPawns { pawns = init.startingAndOptionalPawns.ToList(), count = init.startingPawnCount, possessions = Possessions(init), ideos = PlayerIdeos(page) };
    var seen = new HashSet<Pawn>(doc.pawns);
    foreach (var p in doc.pawns) foreach (var r in p.relations?.DirectRelations ?? new List<DirectPawnRelation>())
     if (r.otherPawn != null && seen.Add(r.otherPawn) && doc.relatives.Count < 40) doc.relatives.Add(r.otherPawn);
    Put("pawns", Save(doc));
   }
  }
  if (ModsConfig.IdeologyActive && Current.Game?.World != null) {
   bool ideoPage = page is Page_ChooseIdeoPreset || page is Page_ConfigureIdeo;
   if (now - ideosAt > (ideoPage ? 1f : 6f)) {
    ideosAt = now;
    var doc = new SetupIdeos { ideos = PlayerIdeos(page), primary = Find.FactionManager.OfPlayer?.ideos?.PrimaryIdeo?.id ?? -1 };
    string print = doc.primary + ":" + string.Join(",", doc.ideos.Select(i => i.id));
    if (doc.ideos.Count > 0 || print != ideoPrint) { ideoPrint = print; Put("ideos", Save(doc)); }
   }
  }

  foreach (var peer in guests) {
   if (!peer.Connected) continue;
   if (!sent.TryGetValue(peer, out var hashes)) sent[peer] = hashes = new Dictionary<string, string>(StringComparer.Ordinal);
   foreach (var b in hostBlobs) {
    if (hashes.TryGetValue(b.Key, out var h) && h == b.Value.hash) continue;
    if (peer.OutgoingCount > 24) break;
    hashes[b.Key] = b.Value.hash;
    peer.Send(Kind.LobbyBlob, LobbyBlobWire.Encode(new LobbyBlob { Key = b.Key, Hash = b.Value.hash, Data = b.Value.data }));
   }
  }
 }

 static void Put(string key, string? text) {
  if (string.IsNullOrEmpty(text)) return;
  string hash = SyncDigest.Combine(text).Substring(0, 32);
  if (hostBlobs.TryGetValue(key, out var old) && old.hash == hash) return;
  var data = Zip(text!);
  if (data.Length > LobbyBlobWire.MaxData) { Log.ErrorOnce("[RimCoop] The setup piece " + key + " is too large to send (" + data.Length / 1024 + " KB).", key.GetHashCode() ^ 0x52435352); return; }
  hostBlobs[key] = (hash, data);
 }

 static string? Save(IExposable o) {
  if (Scribe.mode != LoadSaveMode.Inactive) return null;
  try { return Scribe.saver.DebugOutputFor(o); } catch (Exception e) { Log.ErrorOnce("[RimCoop] Could not save " + o.GetType().Name + " for guests: " + e.Message, o.GetType().GetHashCode() ^ 0x52435353); return null; }
 }

 /// <summary>The player's ideoligions and the ones the setup page shows (a preset being looked at).</summary>
 static List<Ideo> PlayerIdeos(Window? page) {
  var list = new List<Ideo>();
  if (!ModsConfig.IdeologyActive) return list;
  try {
   var player = Find.FactionManager?.OfPlayer;
   if (player?.ideos != null) list.AddRange(player.ideos.AllIdeos);
   AddIdeos(page, list);
   var top = Find.WindowStack?.Windows.LastOrDefault(w => !IgnoredOverlay(w));
   if (top is Dialog_ChooseMemes) AddIdeos(top, list);
  } catch { }
  return list;
 }

 static void AddIdeos(Window? window, List<Ideo> list) {
  for (var type = window?.GetType(); type != null && type != typeof(Window); type = type.BaseType) {
   foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
    if (typeof(Ideo).IsAssignableFrom(field.FieldType) && field.GetValue(window) is Ideo ideo && !list.Contains(ideo)) list.Add(ideo);
  }
 }

 /// <summary>A quick fingerprint of the starting pawns: what the setup page lets the host change.</summary>
 static string PawnPrint(GameInitData init) {
  var sb = new StringBuilder();
  sb.Append(init.startingPawnCount).Append('|').Append(init.startingPossessions?.Sum(kv => kv.Value?.Count ?? 0) ?? 0).Append('\n');
  foreach (var p in init.startingAndOptionalPawns) {
   try {
    sb.Append(p.thingIDNumber).Append(p.Name?.ToStringFull).Append(p.gender).Append(p.ageTracker?.AgeBiologicalTicks).Append(p.ageTracker?.AgeChronologicalTicks);
    var st = p.story;
    if (st != null) sb.Append(st.Childhood?.defName).Append(st.Adulthood?.defName).Append(st.hairDef?.defName).Append(st.headType?.defName).Append(st.bodyType?.defName).Append(st.favoriteColor?.defName);
    if (st?.traits != null) foreach (var t in st.traits.allTraits) sb.Append(t.def.defName).Append(t.Degree);
    if (p.skills != null) foreach (var s in p.skills.skills) sb.Append(s.Level).Append((int)s.passion);
    if (p.apparel != null) foreach (var a in p.apparel.WornApparel) sb.Append(a.thingIDNumber);
    if (p.equipment != null) foreach (var e in p.equipment.AllEquipmentListForReading) sb.Append(e.thingIDNumber);
    if (p.genes != null) sb.Append(p.genes.GenesListForReading.Count).Append(p.genes.XenotypeLabel);
    sb.Append(p.health?.hediffSet?.hediffs.Count).Append(p.ideo?.Ideo?.id).Append('\n');
   } catch { sb.Append('?'); }
  }
  return sb.ToString();
 }

 static string Possessions(GameInitData init) {
  if (init.startingPossessions == null) return "";
  var parts = new List<string>();
  foreach (var kv in init.startingPossessions) {
   int i = init.startingAndOptionalPawns.IndexOf(kv.Key);
   if (i < 0 || kv.Value == null) continue;
   parts.Add(i + ":" + string.Join(",", kv.Value.Where(c => c.ThingDef != null).Select(c => c.ThingDef.defName + "*" + c.Count)));
  }
  return string.Join(";", parts);
 }

 static byte[] Zip(string text) {
  using var ms = new MemoryStream();
  using (var gz = new GZipStream(ms, System.IO.Compression.CompressionLevel.Fastest, true)) { var b = Encoding.UTF8.GetBytes(text); gz.Write(b, 0, b.Length); }
  return ms.ToArray();
 }

 static string Unzip(byte[] data) {
  using var ms = new MemoryStream(data);
  using var gz = new GZipStream(ms, CompressionMode.Decompress);
  using var reader = new StreamReader(gz, Encoding.UTF8);
  var sb = new StringBuilder();
  var buffer = new char[8192];
  int n;
  while ((n = reader.Read(buffer, 0, buffer.Length)) > 0) { sb.Append(buffer, 0, n); if (sb.Length > 64 * 1024 * 1024) throw new InvalidDataException("Setup piece too large"); }
  return sb.ToString();
 }

 // =====================================================================================
 // Guest
 // =====================================================================================

 static readonly Dictionary<string, (string hash, byte[] data)> blobs = new Dictionary<string, (string, byte[])>(StringComparer.Ordinal);
 internal static void ReceiveBlob(LobbyBlob b) { if (!Session.Hosting) blobs[b.Key] = (b.Hash, b.Data); }
 static string Hash(string key) => blobs.TryGetValue(key, out var b) ? b.hash : "";
 static string? Text(string key) { if (!blobs.TryGetValue(key, out var b)) return null; try { return Unzip(b.data); } catch (Exception e) { Log.Warning("[RimCoop] Bad setup piece " + key + ": " + e.Message); return null; } }

 static Game? game;
 static string gameScenario = "", worldRecipe = "", pawnsLoaded = "", ideosLoaded = "", lastHostPage = "";
 static bool building, worldReady, worldBad, worldChecked, suspended, lobbyHidden, pawnsBad;
 static LobbyState? applied;
 static string localSignature = "";
 static Scenario? loadedScenario;
 static readonly Dictionary<int, Ideo> ideos = new Dictionary<int, Ideo>();
 static readonly HashSet<string> failed = new HashSet<string>(StringComparer.Ordinal);
 static Page? mirror;
 static string mirrorType = "";
 static Window_SetupBar? bar;

 internal static bool IsMirror(Window w) => mirror != null && (ReferenceEquals(w, mirror) || ReferenceEquals(w, overlay));
 internal static bool Active => mirror != null;
 internal static Window? MirrorPage => mirror;
 internal static string MirrorType => mirrorType;
 internal static string StatusNote = "";

 /// <summary>The lobby's button: the guest may open the copy (after "Lobby", or once a page failed and was cleared).</summary>
 internal static bool CanShow(LobbyState state) => !Disabled && !Session.Hosting && mirror == null && Supported(state.PageType);
 internal static void Resume() { suspended = false; failed.Remove(Session.Lobby?.PageType ?? ""); }
 internal static void Suspend() { suspended = true; CloseMirror(); ShowLobby(); }

 /// <summary>Every frame (Root.Update).</summary>
 internal static void Update() {
  if (Session.Hosting) return;
  var s = Session.Lobby;
  if (s == null || !Session.Connected || Current.ProgramState != ProgramState.Entry) { if (mirror != null) CloseMirror(); return; }
  if (building || LongEventHandler.AnyEventNowOrWaiting) return;
  string page = s.PageType;
  if (page != lastHostPage) { lastHostPage = page; suspended = false; }
  try { SendStatus(s); } catch (Exception e) { Log.ErrorOnce("[RimCoop] Could not send the setup status: " + e.Message, 0x52435353); }
  bool native = false;
  if (!Disabled && !suspended && page.Length > 0 && Supported(page) && !failed.Contains(page)) {
   try { native = Prepare(s, page); }
   catch (Exception e) { Fail(page, "preparing", e); native = false; }
  }
  if (native) {
   try { Open(page); Apply(s); KeepHostPawns(); SyncOverlay(s); } catch (Exception e) { Fail(page, "opening", e); native = false; }
  }
  // The host is back in the main menu: the copy of its game is not needed any more.
  if (page.Length == 0 && game != null && !building) ReleaseGame();
  if (!native && mirror != null) CloseMirror();
  if (mirror == null && lobbyHidden) ShowLobby();
 }

 static void Fail(string page, string what, Exception e) {
  if (failed.Add(page)) Log.Warning("[RimCoop] The copy of the host's " + page + " is not available here (" + what + "): " + e.GetBaseException().Message + "\n" + e.StackTrace + "\nReturning to the lobby.");
  CloseMirror();
 }

 // ---- the guest's copy of the setup ----

 static bool Prepare(LobbyState s, string page) {
  var need = Pages[page];
  if (need == Need.Nothing) return true;
  StatusNote = "";
  string scenario = Hash("scenario");
  if (scenario.Length == 0) { StatusNote = "waiting"; return false; }
  // A new scenario, or the copy's game replaced from outside: build it (again). A scenario that could
  // not be read is not retried every frame; the next one from the host is.
  if (gameScenario != scenario || (game != null && !ReferenceEquals(Current.Game, game))) BuildGame(scenario);
  if (game == null) return false;
  if (need == Need.Game) return true;

  string recipeHash = Hash("recipe");
  if (recipeHash.Length == 0) { StatusNote = "waiting"; return false; }
  if (recipeHash != worldRecipe) { StartWorld(recipeHash); return false; }
  if (!worldReady || worldBad) return false;
  if (!worldChecked && s.WorldSignature.Length > 0) {
   worldChecked = true;
   if (s.WorldSignature != localSignature) {
    worldBad = true;
    Log.Warning("[RimCoop] The planet generated here differs from the host's (" + localSignature + " vs " + s.WorldSignature + "): a mod's world generation is not repeatable. The guest will see setup status in the lobby for planet-dependent pages.");
    return false;
   }
  }
  if (!worldChecked) return false;

  string ideoHash = Hash("ideos");
  if (ideoHash.Length > 0 && ideoHash != ideosLoaded) {
   ideosLoaded = ideoHash;
   LoadIdeos();
   applied = overlayApplied = null;
  }
  if (need == Need.Pawns) {
   string pawnsHash = Hash("pawns");
   if (pawnsHash.Length == 0) return false;
   if (pawnsHash != pawnsLoaded) { pawnsLoaded = pawnsHash; pawnsBad = !LoadPawns(); applied = null; }
   if (pawnsBad) return false;
  }
  return true;
 }

 static void BuildGame(string scenarioHash) {
  ReleaseGame();
  gameScenario = scenarioHash;
  var xml = Text("scenario");
  Scenario? scenario = xml == null ? null : Load<Scenario>(xml, Enumerable.Empty<ILoadReferenceable>());
  if (scenario == null) { Log.Warning("[RimCoop] The host's scenario could not be read here."); return; }
  loadedScenario = scenario;
  Game.ClearCaches();
  var g = new Game();
  Current.Game = g;
  g.InitData = new GameInitData();
  g.Scenario = scenario;
  scenario.PreConfigure();
  g.InitData.startedFromEntry = true;
  game = g;
 }

 static void StartWorld(string recipeHash) {
  worldRecipe = recipeHash; worldReady = false; worldBad = false; worldChecked = false; localSignature = "";
  var text = Text("recipe");
  var g = game;
  if (text == null || g == null) { worldBad = true; return; }
  var p = text.Split('\u001e');
  if (p.Length < 12) { worldBad = true; return; }
  var inv = CultureInfo.InvariantCulture;
  float coverage = float.Parse(p[0], inv), pollution = float.Parse(p[6], inv);
  string seed = p[1];
  var rainfall = (OverallRainfall)int.Parse(p[2], inv); var temperature = (OverallTemperature)int.Parse(p[3], inv);
  var population = (OverallPopulation)int.Parse(p[4], inv); var landmarks = (LandmarkDensity)int.Parse(p[5], inv);
  var factions = p[7].Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(n => DefDatabase<FactionDef>.GetNamedSilentFail(n)).ToList();
  if (factions.Any(f => f == null)) { Log.Warning("[RimCoop] The host's planet uses factions this game does not have."); worldBad = true; return; }
  SetInts(g.uniqueIDsManager, p[8], all: true);
  var story = DefDatabase<StorytellerDef>.GetNamedSilentFail(p[9]); var difficultyDef = DefDatabase<DifficultyDef>.GetNamedSilentFail(p[10]);
  if (story != null && difficultyDef != null) { var d = new Difficulty(difficultyDef); SetInts(d, p[11], all: false); g.storyteller = new Storyteller(story, difficultyDef, d); }
  building = true;
  string? error = null;
  LongEventHandler.QueueLongEvent(() => {
   try {
    g.InitData.ResetWorldRelatedMapInitData();
    g.World = WorldGenerator.GenerateWorld(coverage, seed, rainfall, temperature, population, landmarks, factions!, pollution);
   } catch (Exception e) { error = e.GetBaseException().Message; }
   LongEventHandler.ExecuteWhenFinished(() => {
    building = false;
    if (!ReferenceEquals(g, game)) { Discard(g); return; }
    if (g.World == null || error != null) { worldBad = true; Log.Warning("[RimCoop] Could not generate the host's planet here: " + error); return; }
    try {
     g.World.renderer.RegenerateAllLayersNow();
     AlignFactions(Session.Lobby?.FactionIds ?? "");
     signedWorld = null;
     localSignature = Signature();
     worldReady = true;
    } catch (Exception e) { worldBad = true; Log.Warning("[RimCoop] The host's planet could not be prepared here: " + e.Message); }
   });
  }, "GeneratingWorld", true, null);
 }

 /// <summary>Gives the guest's factions the host's ids (the pawns and ideoligions the host sends refer to them).</summary>
 static void AlignFactions(string ids) {
  var mine = Find.FactionManager.AllFactionsListForReading;
  var theirs = ids.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split(':')).Where(x => x.Length == 2).ToList();
  if (theirs.Count != mine.Count) return;
  for (int i = 0; i < mine.Count; i++)
   if (mine[i].def?.defName == theirs[i][0] && int.TryParse(theirs[i][1], out int id)) mine[i].loadID = id;
 }

 static void LoadIdeos() {
  var xml = Text("ideos");
  if (xml == null) return;
  var doc = Load<SetupIdeos>(xml, Factions());
  if (doc == null) return;
  foreach (var ideo in doc.ideos) Adopt(ideo);
  // The host's player ideoligion (made on the ideoligion pages, so with an id this copy never had) becomes this copy's too.
  var primary = doc.ideos.FirstOrDefault(i => i.id == doc.primary);
  var tracker = Find.FactionManager.OfPlayer?.ideos;
  if (primary == null || tracker == null) return;
  try {
   var old = primaryIdeo(tracker);
   if (ReferenceEquals(old, primary)) return;
   var list = Find.IdeoManager.IdeosListForReading;
   int at = old == null ? -1 : list.IndexOf(old);
   if (!list.Contains(primary)) { if (at >= 0) list[at] = primary; else list.Add(primary); }
   primaryIdeo(tracker) = primary;
  } catch { }
 }

 /// <summary>A loaded ideoligion of the host takes the place of the guest's one with the same id (in the list the pages draw).</summary>
 static readonly AccessTools.FieldRef<FactionIdeosTracker, Ideo> primaryIdeo = AccessTools.FieldRefAccess<FactionIdeosTracker, Ideo>("primaryIdeo");
 static void Adopt(Ideo ideo) {
  ideos[ideo.id] = ideo;
  try {
   var list = Find.IdeoManager.IdeosListForReading;
   int i = list.FindIndex(x => x.id == ideo.id);
   if (i >= 0) list[i] = ideo;
   var tracker = Find.FactionManager.OfPlayer?.ideos;
   if (tracker != null && primaryIdeo(tracker)?.id == ideo.id) primaryIdeo(tracker) = ideo;
  } catch { }
 }

 static bool LoadPawns() {
  var xml = Text("pawns");
  if (xml == null) return false;
  var doc = Load<SetupPawns>(xml, Factions());
  if (doc == null || doc.pawns.Count == 0) { Log.Warning("[RimCoop] The host's starting pawns could not be read here."); return false; }
  foreach (var ideo in doc.ideos) if (!ideos.ContainsKey(ideo.id)) Adopt(ideo);
  var init = game!.InitData;
  var before = init.startingAndOptionalPawns.ToList();
  init.startingAndOptionalPawns = doc.pawns;
  ModHooks.StartingPawnsReplaced?.Invoke(before, doc.pawns);
  init.startingPawnCount = doc.count;
  var possessions = new Dictionary<Pawn, List<ThingDefCount>>();
  foreach (var part in (doc.possessions ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)) {
   int c = part.IndexOf(':');
   if (c < 0 || !int.TryParse(part.Substring(0, c), out int i) || i < 0 || i >= doc.pawns.Count) continue;
   var items = new List<ThingDefCount>();
   foreach (var item in part.Substring(c + 1).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)) {
    int star = item.LastIndexOf('*');
    var def = star > 0 ? DefDatabase<ThingDef>.GetNamedSilentFail(item.Substring(0, star)) : null;
    if (def != null && int.TryParse(item.Substring(star + 1), out int count) && count > 0) items.Add(new ThingDefCount(def, count));
   }
   possessions[doc.pawns[i]] = items;
  }
  init.startingPossessions = possessions;
  loadedPrint = PawnPrint(init);
  return true;
 }

 static string loadedPrint = "";
 static float pawnsCheckedAt;

 /// <summary>Twice a second on an interactive copy: pawns changed here outside a click (a drag that reorders them ends after the page draws) are read again.</summary>
 static void KeepHostPawns() {
  if (!Interactive.Contains(mirrorType) || pawnsBad || Time.realtimeSinceStartup - pawnsCheckedAt < 0.5f) return;
  pawnsCheckedAt = Time.realtimeSinceStartup;
  var init = Current.Game?.InitData;
  if (init == null || loadedPrint.Length == 0 || PawnPrint(init) == loadedPrint) return;
  pawnsBad = !LoadPawns();
  applied = null;
 }

 static IEnumerable<ILoadReferenceable> Factions() => Find.FactionManager?.AllFactionsListForReading.Cast<ILoadReferenceable>() ?? Enumerable.Empty<ILoadReferenceable>();

 // ---- loading save data (references to things the guest does not have stay empty, quietly) ----

 internal static int Silent;
 static int silenced;
 static readonly AccessTools.FieldRef<CrossRefHandler, LoadedObjectDirectory> directory = AccessTools.FieldRefAccess<CrossRefHandler, LoadedObjectDirectory>("loadedObjectDirectory");

 static T? Load<T>(string xml, IEnumerable<ILoadReferenceable> supply) where T : class, IExposable {
  if (Scribe.mode != LoadSaveMode.Inactive) return null;
  var doc = new XmlDocument();
  doc.LoadXml("<root>" + xml + "</root>");
  ScribeSync.Check(doc);
  T? result = null;
  string? error = null;
  Silent++; silenced = 0;
  try {
   Scribe.loader.curXmlParent = doc.DocumentElement;
   Scribe.loader.curParent = null;
   Scribe.loader.curPathRelToParent = null;
   Scribe.mode = LoadSaveMode.LoadingVars;
   Scribe_Deep.Look(ref result, "saveable");
   var dir = directory(Scribe.loader.crossRefs);
   foreach (var r in supply) { try { dir.RegisterLoaded(r); } catch { } }
   Scribe.loader.crossRefs.ResolveAllCrossReferences();
   Scribe.loader.initer.DoAllPostLoadInits();
  } catch (Exception e) {
   error = e.GetBaseException().Message;
   result = null;
  } finally {
   Scribe.loader.crossRefs.Clear(false);
   Scribe.loader.initer.Clear();
   Scribe.loader.curXmlParent = null;
   Scribe.loader.curParent = null;
   Scribe.loader.curPathRelToParent = null;
   Scribe.mode = LoadSaveMode.Inactive;
   Silent--;
  }
  if (error != null) Log.Warning("[RimCoop] Could not read the host's " + typeof(T).Name + ": " + error);
  if (silenced > 0) Log.Message("[RimCoop] Read the host's " + typeof(T).Name + " (" + silenced + " references to things only the host has were left empty).");
  return result;
 }

 internal static bool Quiet() { if (Silent <= 0) return false; silenced++; return true; }

 // ---- the window ----

 static void Open(string type) {
  if (mirror != null && mirrorType == type && Find.WindowStack.IsOpen(mirror)) return;
  CloseMirror();
  var t = GenTypes.GetTypeInAnyAssembly(type);
  if (t == null || !typeof(Page).IsAssignableFrom(t)) throw new InvalidOperationException("Unknown page " + type);
  var page = (Page)Activator.CreateInstance(t);
  page.closeOnCancel = false; page.closeOnAccept = false; page.doCloseX = false; page.doCloseButton = false;
  mirror = page; mirrorType = type; applied = null; ownView = false; siteStarted = false;
  Find.WindowStack.Add(page);
  HideLobby();
  if (bar == null || !Find.WindowStack.IsOpen(bar)) { bar = new Window_SetupBar(); Find.WindowStack.Add(bar); }
 }

 static void CloseMirror() {
  CloseOverlay();
  HostPeek.Close();
  var m = mirror;
  mirror = null; mirrorType = "";
  if (m != null && Find.WindowStack != null && Find.WindowStack.IsOpen(m)) Find.WindowStack.TryRemove(m, false);
  if (bar != null && Find.WindowStack != null && Find.WindowStack.IsOpen(bar)) Find.WindowStack.TryRemove(bar, false);
  bar = null;
 }

 static void HideLobby() {
  if (Find.WindowStack.IsOpen<CoopMenuWindow>()) { Find.WindowStack.TryRemove(typeof(CoopMenuWindow), false); lobbyHidden = true; }
 }

 static void ShowLobby() {
  lobbyHidden = false;
  if (Session.Lobby != null && Current.ProgramState == ProgramState.Entry && !Find.WindowStack.IsOpen<CoopMenuWindow>()) Find.WindowStack.Add(new CoopMenuWindow());
 }

 /// <summary>The host's choices on the copy, every frame.</summary>
 static void Apply(LobbyState s) {
  var page = mirror;
  if (page == null) return;
  // The site page: the guest starts on the host's tile, then selects tiles freely (the host sees them as marks).
  if (page is Page_SelectStartingSite && !siteStarted && s.SelectedTile >= 0 && Find.World != null && s.SelectedTile < Find.WorldGrid.TilesCount) {
   siteStarted = true;
   PlanetTile selected = s.SelectedTile;
   if (Find.WorldInterface.SelectedTile != selected) Find.WorldInterface.SelectedTile = selected;
  }
  // The rest only when a new state has come (twice a second) or the page is new.
  if (ReferenceEquals(applied, s)) return;
  applied = s;
  var init = Current.Game?.InitData;
  if (init != null && ReferenceEquals(Current.Game, game)) foreach (var f in s.InitFields) {
   if (f.Name == "startingAndOptionalPawns" || f.Name == "startingPossessions" || f.Name == "playerFaction" || f.Name == "startedFromEntry" || f.Name == "gameToLoad") continue;
   var field = typeof(GameInitData).GetField(f.Name, BindingFlags.Instance | BindingFlags.Public);
   if (field == null || (field.FieldType.FullName ?? field.FieldType.Name) != f.Type) continue;
   try { var v = Parse(field.FieldType, f.Value); if (v != null || !field.FieldType.IsValueType) field.SetValue(init, v); } catch { }
  }
  ApplyFields(page, s.UiFields, true);
  if (page is Page_ConfigureIdeo)
   IdeoUIUtility.SetSelected(FieldOf(page.GetType(), "ideo")?.GetValue(page) as Ideo);
 }

 /// <summary>Puts the host's field values onto the guest's copy of a window ("a.b" reaches into nested objects).</summary>
 static void ApplyFields(object root, List<LobbyUiField> fields, bool skipView) {
  foreach (var data in fields) {
   if (skipView && ownView && ViewFields.Contains(data.Name)) continue;
   try {
    var names = data.Name.Split('.');
    object? target = root;
    FieldInfo? field = null;
    for (int i = 0; i < names.Length; i++) {
     field = FieldOf(target!.GetType(), names[i]);
     if (field == null) break;
     if (i < names.Length - 1) {
      var next = field.GetValue(target);
      // A nested object the host has and the copy does not yet (custom difficulty values): made empty, then filled.
      if (next == null && !field.FieldType.IsAbstract && field.FieldType.GetConstructor(Type.EmptyTypes) != null) { next = Activator.CreateInstance(field.FieldType); field.SetValue(target, next); }
      target = next;
      if (target == null) { field = null; break; }
     }
    }
    if (field == null || (field.FieldType.FullName ?? field.FieldType.Name) != data.Type) continue;
    var value = Parse(field.FieldType, data.Value);
    if (value == null && field.FieldType.IsValueType) continue;
    field.SetValue(target, value);
   } catch { }
  }
 }

 static readonly Dictionary<(Type, string), FieldInfo?> fieldInfos = new Dictionary<(Type, string), FieldInfo?>();
 static FieldInfo? FieldOf(Type type, string name) {
  if (fieldInfos.TryGetValue((type, name), out var f)) return f;
  for (var t = type; t != null && f == null; t = t.BaseType) f = t.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
  return fieldInfos[(type, name)] = f;
 }

 static object? Parse(Type type, string value) {
  var inv = CultureInfo.InvariantCulture;
  if (type == typeof(string)) return value;
  if (type == typeof(bool)) return bool.Parse(value);
  if (type == typeof(int)) return int.Parse(value, inv);
  if (type == typeof(float)) return float.Parse(value, inv);
  if (type == typeof(double)) return double.Parse(value, inv);
  if (type.IsEnum) return Enum.Parse(type, value);
  if (type == typeof(PlanetTile)) { PlanetTile t = int.Parse(value, inv); return t; }
  if (type == typeof(Vector2)) { var xy = value.Split(','); return new Vector2(float.Parse(xy[0], inv), float.Parse(xy[1], inv)); }
  if (typeof(Def).IsAssignableFrom(type)) return value.Length == 0 ? null : GenDefDatabase.GetDefSilentFail(type, value, false);
  if (typeof(Pawn).IsAssignableFrom(type)) {
   var list = Current.Game?.InitData?.startingAndOptionalPawns;
   return value.StartsWith("#p", StringComparison.Ordinal) && list != null && int.TryParse(value.Substring(2), out int i) && i >= 0 && i < list.Count ? list[i] : null;
  }
  if (typeof(Ideo).IsAssignableFrom(type)) {
   if (!value.StartsWith("#i", StringComparison.Ordinal) || !int.TryParse(value.Substring(2), out int id)) return null;
   return ideos.TryGetValue(id, out var ideo) ? ideo : Find.World != null ? Find.IdeoManager.IdeosListForReading.FirstOrDefault(x => x.id == id) : null;
  }
  if (type == typeof(Scenario)) {
   var parts = value.Split('\t');
   foreach (var sc in ScenarioLister.AllScenarios()) if (sc.name == parts[0] && (parts.Length < 2 || (sc.fileName ?? "") == parts[1])) return sc;
   return loadedScenario != null && loadedScenario.name == parts[0] ? loadedScenario : null;
  }
  if (type.IsGenericType && typeof(IList).IsAssignableFrom(type) && typeof(Def).IsAssignableFrom(type.GetGenericArguments()[0])) {
   var list = (IList)Activator.CreateInstance(type);
   foreach (var name in value.Split('\n')) { var def = name.Length == 0 ? null : GenDefDatabase.GetDefSilentFail(type.GetGenericArguments()[0], name, false); if (def != null) list.Add(def); }
   return list;
  }
  throw new NotSupportedException();
 }

 static bool IsInput(EventType t) => t == EventType.MouseDown || t == EventType.MouseUp || t == EventType.MouseDrag || t == EventType.KeyDown || t == EventType.KeyUp;

 /// <summary>Draws the copy (instead of DoWindowContents): hover and the scroll wheel work, clicks and keys do not.</summary>
 /// <summary>While the guest's copy draws: its edit buttons, page buttons and drag handles are left out.</summary>
 internal static bool DrawingMirror;

 internal static void Contents(Window window, Rect rect) {
  DrawingMirror = true;
  try { ContentsInner(window, rect); } finally { DrawingMirror = false; }
 }

 static void ContentsInner(Window window, Rect rect) {
  var ev = Event.current;
  bool look = ev != null && !ReferenceEquals(window, overlay) && Interactive.Contains(mirrorType) && (ev.type == EventType.MouseDown || ev.type == EventType.MouseUp || ev.type == EventType.MouseDrag);
  if (look) { LookAround(window, rect); return; }
  ContentsSwallowed(window, rect, ev);
 }

 static void ContentsSwallowed(Window window, Rect rect, Event? ev) {
  bool swallow = ev != null && IsInput(ev.type);
  var original = ev?.type ?? EventType.Ignore;
  if (swallow) ev!.type = EventType.Ignore;
  try { window.DoWindowContents(rect); }
  catch (Exception e) { Fail(mirrorType, "drawing", e); }
  finally { if (swallow && Event.current != null) Event.current.type = PassToPlanet(original) ? original : EventType.Used; }
 }

 /// <summary>A guest's mouse click on an interactive copy: the page handles it, then everything but the view is put back.</summary>
 static void LookAround(Window window, Rect rect) {
  var init = Current.Game?.InitData;
  string pawnsBefore = init == null ? "" : PawnPrint(init);
  var view = InteractiveViews[mirrorType].ToDictionary(n => n, n => Snapshot(FieldOf(window.GetType(), n)?.GetValue(window)));
  InMirrorClick = true;
  try { window.DoWindowContents(rect); }
  catch (Exception e) { Fail(mirrorType, "drawing", e); return; }
  finally { InMirrorClick = false; }
  if (!ReferenceEquals(window, mirror)) return;
  foreach (var e in view) if (!Equals(Snapshot(FieldOf(window.GetType(), e.Key)?.GetValue(window)), e.Value)) ownView = true;
  // The pawns are the host's: a click that changed them (randomize, reorder, an edit) is undone by reading them again.
  init = Current.Game?.InitData;
  if (init != null && PawnPrint(init) != pawnsBefore) {
   pawnsBad = !LoadPawns();
   if (pawnsBad) { Fail(mirrorType, "restoring the pawns", new InvalidOperationException("The host's pawns could not be read again")); return; }
  }
  // The host's choices on the page come back at once (the view fields stay the guest's).
  applied = null;
  if (Session.Lobby != null) Apply(Session.Lobby);
  var list = Current.Game?.InitData?.startingAndOptionalPawns;
  var index = FieldOf(window.GetType(), "curPawnIndex");
  if (index != null && list != null && list.Count > 0 && index.GetValue(window) is int i && (i < 0 || i >= list.Count)) index.SetValue(window, 0);
 }

 /// <summary>A comparable copy of a view field's value (lists are compared by their items).</summary>
 static object? Snapshot(object? v) => v is IEnumerable e && !(v is string) ? string.Join("\n", e.Cast<object?>().Select(x => x is Def d ? d.defName : x?.ToString() ?? "")) : v;

 static string HostField(string name) => Session.Lobby?.UiFields.FirstOrDefault(f => f.Name == name)?.Value ?? "";

 internal static string BannerText() {
  switch (mirrorType) {
   case "RimWorld.Page_ConfigureStartingPawns": return CoopUi.T("SetupHostChoosesLook");
   case "RimWorld.Page_SelectScenario": {
    string chosen = HostField("curScen").Split('\t')[0];
    return CoopUi.T("SetupHostChoosesScenario", chosen.Length > 0 ? chosen : "—");
   }
   case "RimWorld.Page_ChooseIdeoPreset": return CoopUi.T("SetupHostChoosesIdeo");
   case "RimWorld.Page_SelectStoryteller": {
    string chosen = HostField("storyteller");
    var def = chosen.Length > 0 ? DefDatabase<StorytellerDef>.GetNamedSilentFail(chosen) : null;
    return CoopUi.T("SetupHostChoosesStoryteller", def != null ? def.LabelCap.ToString() : chosen.Length > 0 ? chosen : "—");
   }
   default: return CoopUi.T("SetupHostChooses");
  }
 }

 const float BannerHeight = 28f;
 const float BannerGap = 8f;
 const float BackWidth = 184f;

 static Rect BannerArea(Rect page) {
  float y = page.yMin - BannerGap - BannerHeight;
  if (y < BannerGap) y = page.yMax + BannerGap;
  if (y + BannerHeight + BannerGap > UI.screenHeight) return Rect.zero;
  var area = new Rect(BannerGap, y, UI.screenWidth - 2f * BannerGap, BannerHeight);
  if (bar != null && area.Overlaps(bar.windowRect)) {
   var chat = bar.windowRect;
   if (chat.xMin - area.xMin >= area.xMax - chat.xMax) area.xMax = chat.xMin - BannerGap;
   else area.xMin = chat.xMax + BannerGap;
  }
  return area.width >= 260f + (ownView ? BackWidth + BannerGap : 0f) ? area : Rect.zero;
 }

 internal static bool BannerInBar => mirror != null && BannerArea(BannerAnchor(mirror)).width == 0f;
 internal static bool CanReturnToHostView => ownView;

 internal static void ReturnToHostView() {
  ownView = false;
  applied = null;
  if (Session.Lobby != null) Apply(Session.Lobby);
 }

 static Rect BannerRect(Rect page, Rect area) {
  var font = Verse.Text.Font; Verse.Text.Font = GameFont.Small;
  float buttonSpace = ownView ? BackWidth + BannerGap : 0f;
  float width = Math.Min(area.width - buttonSpace, Verse.Text.CalcSize(BannerText()).x + 32f);
  Verse.Text.Font = font;
  float x = Mathf.Clamp(page.center.x - (width + buttonSpace) / 2f, area.xMin, area.xMax - width - buttonSpace);
  return new Rect(x, area.y, width, BannerHeight);
 }

 /// <summary>
 /// The page the banner sits next to. The starting site page has no size of its own (its rect is a point in the
 /// middle of the screen), so there the banner goes at the top, just under the page title, off the planet.
 /// </summary>
 static Rect BannerAnchor(Window window) =>
  window is Page_SelectStartingSite
   ? new Rect(0f, 0f, UI.screenWidth, SiteTitleHeight)
   : window.windowRect;

 /// <summary>The starting site page draws its title (medium font) from y = 5.</summary>
 const float SiteTitleHeight = 38f;

 static Rect BackRect(Rect banner) => new Rect(banner.xMax + BannerGap, banner.y, BackWidth, BannerHeight);

 /// <summary>On the guest's copy only: every choice on these pages is the host's.</summary>
 static void HostOnlyBanner(Rect rect) {
  var font = Verse.Text.Font; var anchor = Verse.Text.Anchor; var color = GUI.color;
  Verse.Text.Font = GameFont.Small;
  string text = BannerText();
  var r = rect;
  Widgets.DrawBoxSolid(r, new Color(0.08f, 0.08f, 0.08f, 0.9f));
  GUI.color = CoopUi.Warn;
  Widgets.DrawBox(r);
  Verse.Text.Anchor = TextAnchor.MiddleCenter;
  Widgets.Label(r, text.Truncate(r.width - 8f));
  if (ownView) {
   var b = BackRect(r);
   Widgets.DrawBoxSolid(b, new Color(0.12f, 0.12f, 0.12f, 0.95f));
   GUI.color = CoopUi.Accent; Widgets.DrawBox(b);
   Widgets.Label(b, CoopUi.T("SetupBackToHost"));
  }
  Verse.Text.Font = font; Verse.Text.Anchor = anchor; GUI.color = color;
 }

 /// <summary>The same for a page's ExtraOnGUI (the starting site page draws its buttons there).</summary>
 internal static void ExtraOnGUI(Window window) {
  if (!IsMirror(window)) { window.ExtraOnGUI(); return; }
  var ev = Event.current;
  if (ReferenceEquals(window, mirror) && overlay == null && ev != null) {
   var page = BannerAnchor(window);
   var area = BannerArea(page);
   if (area.width > 0f) {
    var banner = BannerRect(page, area);
    if (ev.type == EventType.Repaint) HostOnlyBanner(banner);
    if (ownView && ev.type == EventType.MouseDown && ev.button == 0 && BackRect(banner).Contains(ev.mousePosition)) {
     ReturnToHostView();
     CoopUi.Click();
     ev.Use();
     return;
    }
   }
  }
  bool swallow = ev != null && IsInput(ev.type);
  var original = ev?.type ?? EventType.Ignore;
  if (swallow) ev!.type = EventType.Ignore;
  try { window.ExtraOnGUI(); }
  catch (Exception e) { Fail(mirrorType, "drawing", e); }
  finally { if (swallow && Event.current != null) Event.current.type = PassToPlanet(original) ? original : EventType.Used; }
 }

 internal static void JumpToHostTile() {
  var s = Session.Lobby;
  if (s != null && s.SelectedTile >= 0 && Find.World != null) Find.WorldCameraDriver.JumpTo((PlanetTile)s.SelectedTile);
 }

 internal static bool OnSitePage => mirror is Page_SelectStartingSite;

 /// <summary>
 /// The starting site page is drawn over the planet: a guest's mouse click that the page itself did not take
 /// goes on to the planet, so the guest selects tiles to look at (their own view; the host sees them as marks).
 /// The page's own buttons are not drawn on the copy, and keys stay off.
 /// </summary>
 static bool PassToPlanet(EventType original) =>
  OnSitePage && Event.current.type == EventType.Ignore
  && (original == EventType.MouseDown || original == EventType.MouseUp || original == EventType.MouseDrag);

 // ---- ending ----

 internal static void Clear() {
  CloseMirror();
  if (building) { var stale = game; game = null; pendingDiscard = stale; }
  else ReleaseGame();
  blobs.Clear(); failed.Clear(); ideos.Clear();
  gameScenario = worldRecipe = pawnsLoaded = ideosLoaded = lastHostPage = localSignature = "";
  worldReady = worldBad = worldChecked = suspended = pawnsBad = false;
  applied = null;
  loadedScenario = null;
  lobbyHidden = false;
 }

 static Game? pendingDiscard;

 static void ReleaseGame() {
  var g = game;
  game = null; gameScenario = worldRecipe = pawnsLoaded = ideosLoaded = localSignature = ""; worldReady = worldBad = worldChecked = pawnsBad = false; ideos.Clear(); applied = null;
  if (g != null) Discard(g);
 }

 static void Discard(Game g) {
  if (ReferenceEquals(pendingDiscard, g)) pendingDiscard = null;
  if (ReferenceEquals(Current.Game, g)) Current.Game = null;
  try { g.Dispose(); } catch { }
 }
}

/// <summary>The starting pawns as the host sends them: the pawns with their relatives and the ideoligions they follow, so references between them resolve.</summary>
public sealed class SetupPawns : IExposable {
 public List<Ideo> ideos = new List<Ideo>();
 public List<Pawn> pawns = new List<Pawn>();
 public List<Pawn> relatives = new List<Pawn>();
 public string possessions = "";
 public int count;
 public void ExposeData() {
  Scribe_Collections.Look(ref ideos, "ideos", LookMode.Deep);
  Scribe_Collections.Look(ref pawns, "pawns", LookMode.Deep);
  Scribe_Collections.Look(ref relatives, "relatives", LookMode.Deep);
  Scribe_Values.Look(ref possessions, "possessions", "");
  Scribe_Values.Look(ref count, "count", 0);
  if (Scribe.mode == LoadSaveMode.PostLoadInit) {
   ideos ??= new List<Ideo>(); pawns ??= new List<Pawn>(); relatives ??= new List<Pawn>();
   ideos.RemoveAll(i => i == null); pawns.RemoveAll(p => p == null); relatives.RemoveAll(p => p == null);
  }
 }
}

public sealed class SetupIdeos : IExposable {
 public List<Ideo> ideos = new List<Ideo>();
 public int primary = -1;
 public void ExposeData() {
  Scribe_Collections.Look(ref ideos, "ideos", LookMode.Deep);
  Scribe_Values.Look(ref primary, "primary", -1);
  if (Scribe.mode == LoadSaveMode.PostLoadInit) { ideos ??= new List<Ideo>(); ideos.RemoveAll(i => i == null); }
 }
}

/// <summary>The guest's bar above the copied setup page: who is setting up, the chat and a return to the lobby.</summary>
internal sealed class Window_SetupBar : Window {
 string input = "";
 readonly LobbyChatView chat = new LobbyChatView("RimCoopSetupChat");
 public Window_SetupBar() {
  layer = WindowLayer.Super; absorbInputAroundWindow = false; closeOnClickedOutside = false; closeOnCancel = false; closeOnAccept = false;
  doCloseX = false; doCloseButton = false; preventCameraMotion = false; draggable = true; drawShadow = false; forcePause = false;
 }
 public override Vector2 InitialSize => new Vector2(380f, 258f);
 protected override float Margin => 8f;
 /// <summary>The extra row under the chat (the tile preview, the return to the host's choice) makes the bar taller.</summary>
 static bool ExtraRow => SetupMirror.OnSitePage || (SetupMirror.BannerInBar && SetupMirror.CanReturnToHostView);
 public override void WindowUpdate() {
  base.WindowUpdate();
  float h = InitialSize.y + (ExtraRow ? 30f : 0f);
  if (windowRect.height != h) windowRect.height = h;
 }
 protected override void SetInitialSizeAndPosition() => windowRect = new Rect(UI.screenWidth - InitialSize.x - 8f, 8f, InitialSize.x, InitialSize.y);

 public override void DoWindowContents(Rect rect) {
  var state = Session.Lobby;
  if (state == null) return;
  string host = Session.Players.FirstOrDefault(p => p.Host)?.Name ?? CoopUi.T("RoleHost");
  Text.Font = GameFont.Small;
  GUI.color = CoopUi.Accent;
  Widgets.DrawBoxSolid(new Rect(rect.x, rect.y, rect.width, 40f), new Color(0f, 0f, 0f, 0.22f));
  Widgets.DrawBoxSolid(new Rect(rect.x, rect.y, 3f, 40f), CoopUi.Accent);
  Widgets.Label(new Rect(rect.x + 9f, rect.y, rect.width - 12f, 22f), CoopUi.T("SetupBarTitle", host, state.Page).Truncate(rect.width - 12f));
  GUI.color = CoopUi.Subtle;
  Text.Font = GameFont.Tiny;
  bool bannerInBar = SetupMirror.BannerInBar;
  string notice = bannerInBar ? SetupMirror.BannerText() : CoopUi.T("SetupBarReadOnly");
  var noticeRect = new Rect(rect.x + 9f, rect.y + 21f, rect.width - 12f, 18f);
  Widgets.Label(noticeRect, notice.Truncate(rect.width - 12f));
  if (bannerInBar) TooltipHandler.TipRegion(noticeRect, notice);
  Text.Font = GameFont.Small;
  GUI.color = Color.white;
  float y = rect.yMax - 60f - (ExtraRow ? 30f : 0f);
  chat.Draw(new Rect(rect.x, rect.y + 46f, rect.width, y - rect.y - 50f), new Rect(rect.x, y, rect.width, 26f), state.Chat, ref input);
  y += 30f;
  float w = (rect.width - 4f) / 2f;
  if (Widgets.ButtonText(new Rect(rect.x, y, w, 26f), CoopUi.T("SetupBarLobby"))) SetupMirror.Suspend();
  if (SetupMirror.OnSitePage && Widgets.ButtonText(new Rect(rect.x + w + 4f, y, w, 26f), CoopUi.T("SetupBarJump"))) SetupMirror.JumpToHostTile();
  // The extra row (the bar is taller while it is there): the return to the host's choice and, on the
  // starting site page, the map preview of the tile this guest selected (made on this computer only).
  bool back = bannerInBar && SetupMirror.CanReturnToHostView;
  float px = rect.x, pw = rect.width;
  if (back) {
   if (Widgets.ButtonText(new Rect(rect.x, y + 30f, SetupMirror.OnSitePage ? w : rect.width, 26f), CoopUi.T("SetupBackToHost"))) SetupMirror.ReturnToHostView();
   px = rect.x + w + 4f; pw = w;
  }
  if (SetupMirror.OnSitePage) {
   var tile = Find.WorldInterface?.SelectedTile ?? PlanetTile.Invalid;
   var r = new Rect(px, y + 30f, pw, 26f);
   if (Widgets.ButtonText(r, CoopUi.T("SetupTilePreview"), active: tile.Valid) && tile.Valid) MapReroll.OpenPreview(tile);
   TooltipHandler.TipRegion(r, CoopUi.T(tile.Valid ? "SetupTilePreviewGuestTip" : "SetupTilePreviewNoTile"));
  }
 }
}

/// <summary>Host: the planet recipe, taken where the game generates the world.</summary>
[HarmonyPatch(typeof(WorldGenerator), nameof(WorldGenerator.GenerateWorld))]
static class SetupWorldRecipePatch {
 static void Prefix(float planetCoverage, string seedString, OverallRainfall overallRainfall, OverallTemperature overallTemperature, OverallPopulation population, LandmarkDensity landmarkDensity, List<FactionDef> factions, float pollution) {
  try { SetupMirror.RecordRecipe(planetCoverage, seedString, overallRainfall, overallTemperature, population, landmarkDensity, factions, pollution); }
  catch (Exception e) { Log.Warning("[RimCoop] Could not record the planet recipe for guests: " + e.Message); }
 }
}

/// <summary>WindowStack draws each window's ExtraOnGUI: the guest's copy gets it without clicks.</summary>
[HarmonyPatch(typeof(WindowStack), nameof(WindowStack.WindowStackOnGUI))]
static class SetupMirrorExtraPatch {
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
  IlSwap.Replace(instructions, AccessTools.Method(typeof(Window), nameof(Window.ExtraOnGUI)), AccessTools.Method(typeof(SetupMirror), nameof(SetupMirror.ExtraOnGUI)), "WindowStack.WindowStackOnGUI");
}

/// <summary>A guest's click on the copy opens only read-only windows (info card, genes); a menu or editor would change the host's choices.</summary>
[HarmonyPatch(typeof(WindowStack), nameof(WindowStack.Add))]
static class SetupMirrorWindowFilterPatch {
 [HarmonyPriority(Priority.First)]
 static bool Prefix(Window window) {
  if (!SetupMirror.InMirrorClick || window == null || SetupMirror.AllowedWhileLooking(window)) return true;
  Messages.Message(CoopUi.T("SetupHostChooses"), MessageTypeDefOf.RejectInput, false);
  return false;
 }
}

/// <summary>Guest's copy: no Back / Next / scenario editor buttons at the bottom of the page.</summary>
[HarmonyPatch(typeof(Page), "DoBottomButtons")]
static class SetupMirrorBottomButtonsPatch {
 static bool Prefix(Page __instance) => !SetupMirror.IsMirror(__instance);
}

/// <summary>Guest's copy of the starting site page: no Back / Next / random site / advanced buttons.</summary>
[HarmonyPatch(typeof(Page_SelectStartingSite), "DoCustomBottomButtons")]
static class SetupMirrorSiteButtonsPatch {
 static bool Prefix(Page_SelectStartingSite __instance) => !SetupMirror.IsMirror(__instance);
}

/// <summary>Guest's copy of the ideoligion presets: looking at a preset is fine, but "play without", "create" and "load" change the copy's factions or open editors.</summary>
[HarmonyPatch]
static class SetupMirrorIdeoActionsPatch {
 static IEnumerable<MethodBase> TargetMethods() {
  foreach (var name in new[] { "DoClassic", "DoCustomize", "DoLoad", "DoPreset" }) { var m = AccessTools.DeclaredMethod(typeof(Page_ChooseIdeoPreset), name); if (m != null) yield return m; }
 }
 static bool Prefix(Page_ChooseIdeoPreset __instance) => !SetupMirror.IsMirror(__instance);
}

/// <summary>Guest's copy of the starting pawns: no xenotype editor button.</summary>
[HarmonyPatch(typeof(Page_ConfigureStartingPawns), "DrawXenotypeEditorButton")]
static class SetupMirrorXenotypeButtonPatch {
 static bool Prefix(Page_ConfigureStartingPawns __instance) => !SetupMirror.IsMirror(__instance);
}

/// <summary>Guest's copy: the pawn card is drawn as a card to read (no randomize, age, xenotype or name editing).</summary>
[HarmonyPatch(typeof(CharacterCardUtility), nameof(CharacterCardUtility.DrawCharacterCard))]
static class SetupMirrorCharacterCardPatch {
 /// <summary>While the guest's copy draws the card: its image buttons (the edit button on the portrait) are left out.</summary>
 internal static bool InCard;
 static void Prefix(ref Action __2) { if (SetupMirror.DrawingMirror) { __2 = null!; InCard = true; } }
 static void Finalizer() { InCard = false; }
}

/// <summary>Guest's copy of the starting pawns: no image buttons on the character card (they edit the host's pawn).</summary>
[HarmonyPatch]
static class SetupMirrorCardImageButtonsPatch {
 static IEnumerable<MethodBase> TargetMethods() =>
  typeof(Widgets).GetMethods(BindingFlags.Public | BindingFlags.Static).Where(m => m.Name == nameof(Widgets.ButtonImage) && m.ReturnType == typeof(bool));
 static bool Prefix(ref bool __result) {
  if (!SetupMirrorCharacterCardPatch.InCard || !SetupMirror.DrawingMirror) return true;
  __result = false;
  return false;
 }
}

/// <summary>Guest's copy of the starting pawns: no "show apparel / show headgear" switches (the host's page decides).</summary>
[HarmonyPatch(typeof(Page_ConfigureStartingPawns), "DrawApparelOptions")]
static class SetupMirrorApparelOptionsPatch {
 static bool Prefix(Page_ConfigureStartingPawns __instance) => !SetupMirror.IsMirror(__instance);
}

/// <summary>Guest's copy of the starting pawns: no "Drag to reorder" hint (a guest cannot reorder).</summary>
[HarmonyPatch(typeof(Page_ConfigureStartingPawns), "DrawPawnList")]
static class SetupMirrorReorderHintPatch {
 static void SkipLabel(Rect rect, string label) { if (!SetupMirror.DrawingMirror) Widgets.Label(rect, label); }
 static void SkipTagged(Rect rect, TaggedString label) { if (!SetupMirror.DrawingMirror) Widgets.Label(rect, label); }

 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) {
  var plain = AccessTools.Method(typeof(Widgets), nameof(Widgets.Label), new[] { typeof(Rect), typeof(string) });
  var tagged = AccessTools.Method(typeof(Widgets), nameof(Widgets.Label), new[] { typeof(Rect), typeof(TaggedString) });
  bool armed = false; int replaced = 0;
  foreach (var i in code) {
   if (i.opcode == OpCodes.Ldstr && i.operand as string == "DragToReorder") armed = true;
   else if (armed && i.Calls(plain)) { i.opcode = OpCodes.Call; i.operand = AccessTools.Method(typeof(SetupMirrorReorderHintPatch), nameof(SkipLabel)); armed = false; replaced++; }
   else if (armed && i.Calls(tagged)) { i.opcode = OpCodes.Call; i.operand = AccessTools.Method(typeof(SetupMirrorReorderHintPatch), nameof(SkipTagged)); armed = false; replaced++; }
   yield return i;
  }
  if (replaced == 0) Log.Warning("[RimCoop] The \"Drag to reorder\" hint was not found on the starting pawns page; RimWorld may have changed.");
 }
}

/// <summary>Guest's copy of the planet page: no "Reset all" / "Reset factions" buttons (they change the host's settings).</summary>
[HarmonyPatch]
static class SetupMirrorResetButtonsPatch {
 static string resetAll = "", resetFactions = "";
 static IEnumerable<MethodBase> TargetMethods() =>
  typeof(Widgets).GetMethods(BindingFlags.Public | BindingFlags.Static)
   .Where(m => m.Name == nameof(Widgets.ButtonText) && m.ReturnType == typeof(bool) && m.GetParameters().Length >= 2 && m.GetParameters()[1].ParameterType == typeof(string));
 static bool Prefix(object[] __args, ref bool __result) {
  if (!SetupMirror.DrawingMirror || !(SetupMirror.MirrorPage is Page_CreateWorldParams)) return true;
  if (resetAll.Length == 0) { resetAll = "ResetAll".Translate(); resetFactions = "ResetFactions".Translate(); }
  string label = __args[1] as string ?? "";
  if (label != resetAll && label != resetFactions) return true;
  __result = false;
  return false;
 }
}

/// <summary>Guest's copy: pawns cannot be dragged between the chosen and the left-behind lists.</summary>
[HarmonyPatch(typeof(ReorderableWidget), nameof(ReorderableWidget.Reorderable))]
static class SetupMirrorReorderPatch {
 static bool Prefix(ref bool __result) { if (!SetupMirror.DrawingMirror) return true; __result = false; return false; }
}

/// <summary>The copy never moves to another page or starts a game.</summary>
static class SetupMirrorGuardTargets {
 internal static IEnumerable<MethodBase> Methods(params string[] names) {
  foreach (var name in names)
   foreach (var type in typeof(Page).Assembly.GetTypes().Where(t => typeof(Page).IsAssignableFrom(t) && SetupMirror.Supported(t.FullName ?? "")).Append(typeof(Page))) {
    var m = AccessTools.DeclaredMethod(type, name);
    if (m != null && !m.IsAbstract) yield return m;
   }
 }
}

[HarmonyPatch]
static class SetupMirrorCanNextGuard {
 static IEnumerable<MethodBase> TargetMethods() => SetupMirrorGuardTargets.Methods("CanDoNext").Where(m => m is MethodInfo mi && mi.ReturnType == typeof(bool));
 static bool Prefix(Page __instance, ref bool __result) { if (!SetupMirror.IsMirror(__instance)) return true; __result = false; return false; }
}

[HarmonyPatch]
static class SetupMirrorMoveGuard {
 static IEnumerable<MethodBase> TargetMethods() => SetupMirrorGuardTargets.Methods("DoNext", "DoBack").Where(m => m is MethodInfo mi && mi.ReturnType == typeof(void));
 static bool Prefix(Page __instance) => !SetupMirror.IsMirror(__instance);
}

/// <summary>While a guest reads the host's save data, references to things only the host has would each log a warning.</summary>
[HarmonyPatch]
static class SetupMirrorQuietLog {
 static IEnumerable<MethodBase> TargetMethods() {
  yield return AccessTools.Method(typeof(Log), nameof(Log.Warning), new[] { typeof(string) });
  yield return AccessTools.Method(typeof(Log), nameof(Log.Error), new[] { typeof(string) });
  yield return AccessTools.Method(typeof(Log), nameof(Log.ErrorOnce), new[] { typeof(string), typeof(int) });
 }
 static bool Prefix() => !SetupMirror.Quiet();
}
}
