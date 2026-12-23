using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// Character Editor in a running shared colony: the editor is given a copy of the pawn, so the game runs on
/// and nothing reaches the real pawn, not even for the editing player, until "Done". The copy is built by
/// the editor's own pawn text (PresetPawn), never spawned, and takes no IDs or random numbers from the shared
/// game. Whatever would change more than the drafted pawn is switched off while a draft is edited.
/// </summary>
internal static class CharacterEditorDraft {
 sealed class Draft {
  public int PawnId; public string Label = "", Before = "", After = "";
  public Pawn? Copy;
  /// <summary>The text on its way to the host, and when it went; an unanswered one may be sent again.</summary>
  public string? Sent; public float SentAt;
  public bool Waiting => Sent != null && Time.realtimeSinceStartup - SentAt < 30f;
  public bool Changed => Before != After;
 }

 static readonly Dictionary<int, Draft> drafts = new Dictionary<int, Draft>();
 static Game? game;
 static string file = "", written = "";
 static float nextSave;
 /// <summary>Building a copy: the editor's own blocks are off and the pawn generator makes a lone new pawn.</summary>
 internal static bool Building;
 static bool rawSet;
 /// <summary>A copy's text is being written: the editor's notes about it are not shown.</summary>
 internal static bool Writing;

 static readonly Type? ceType = AccessTools.TypeByName("CharacterEditor.CEditor");
 static readonly Type? presetType = AccessTools.TypeByName("CharacterEditor.PresetPawn");
 static object? Api => AccessTools.Property(ceType, "API")?.GetValue(null);
 static PropertyInfo PawnProperty => AccessTools.Property(ceType, "Pawn");
 static Pawn? Shown => Api is object api ? PawnProperty.GetValue(api) as Pawn : null;

 static bool Available => CharacterEditorSupport.Present && Session.DraftsActive;

 // ---- the editor's windows ----

 static readonly ConditionalWeakTable<Window, object> children = new ConditionalWeakTable<Window, object>();
 static bool IsEditorWindow(Window w) => w.GetType().FullName?.StartsWith("CharacterEditor.", StringComparison.Ordinal) == true;
 internal static bool Draws(Window window) => Available && (IsEditorWindow(window) || children.TryGetValue(window, out _));
 /// <summary>A menu or a question opened from a draft window belongs to the draft too.</summary>
 internal static void OnAdd(Window window) {
  if (Session.DraftDepth > 0 && !(window is ImmediateWindow) && !children.TryGetValue(window, out _)) children.Add(window, window);
 }

 internal static void Enter() { Session.DraftDepth++; Rand.PushState(Gen.HashCombineInt(Environment.TickCount, Time.frameCount)); }
 internal static void Exit() { Rand.PopState(); Session.DraftDepth--; }

 internal static void Contents(Window window, Rect rect) {
  bool editor = CharacterEditorSupport.IsEditor(window);
  Refresh();
  // Opened before the colony became shared, or set past the property: the real pawn is never drawn.
  if (editor && Shown is Pawn shown && !IsCopy(shown)) {
   PawnProperty.SetValue(Api, shown);
   if (Shown is Pawn still && !IsCopy(still)) { window.Close(false); return; }
  }
  Enter();
  try { window.DoWindowContents(rect); }
  finally { Exit(); }
  if (editor) Panel(window);
 }

 // ---- drafts ----

 /// <summary>A loaded game replaced every object: the copies are gone, their texts stay.</summary>
 static void Refresh() {
  if (ReferenceEquals(game, Current.Game)) return;
  game = Current.Game;
  foreach (var d in drafts.Values) d.Copy = null;
  string path = Current.Game == null || Find.World == null ? "" : Path.Combine(GenFilePaths.ConfigFolderPath, "RimCoop_drafts_" + Find.World.info.persistentRandomValue + ".txt");
  if (path == file) return;
  file = path; written = ""; drafts.Clear(); Load();
 }

 static bool IsCopy(Pawn pawn) => drafts.Values.Any(d => ReferenceEquals(d.Copy, pawn));
 static Draft? DraftOfShown => Shown is Pawn p ? drafts.Values.FirstOrDefault(d => ReferenceEquals(d.Copy, p)) : null;

 /// <summary>The copy the editor gets instead of a real pawn.</summary>
 internal static Pawn CopyOf(Pawn real) {
  Refresh();
  if (!drafts.TryGetValue(real.thingIDNumber, out var d)) {
   d = new Draft { PawnId = real.thingIDNumber, Label = real.LabelShortCap };
   d.Copy = Build(PawnText(real));
   // Compared with the copy's own text, not the pawn's: what the copy cannot hold is then no change.
   d.Before = d.After = PawnText(d.Copy);
   drafts[d.PawnId] = d;
  }
  return d.Copy ??= Build(d.After);
 }

 static string PawnText(Pawn pawn) {
  var preset = Activator.CreateInstance(presetType, true);
  Writing = true;
  Enter();
  try { return Inward((string)AccessTools.Method(presetType, "SavePawn", new[] { typeof(Pawn), typeof(int) }).Invoke(preset, new object[] { pawn, -1 })); }
  finally { Exit(); Writing = false; }
 }

 // Parameters of the editor's pawn text that would reach past the copy: relations, culture, ideoligion, used
 // mods. They are blank in every text of a copy, so a copy's random ideoligion is never taken for an edit.
 static readonly int[] Outward = { 33, 42, 43, 44 };
 static string Inward(string text) {
  var parameters = PawnPatch.Parameters(text);
  foreach (int i in Outward) if (i < parameters.Length) parameters[i] = "";
  return string.Join("*", parameters);
 }

 static Pawn Build(string text) {
  var preset = Activator.CreateInstance(presetType, true);
  var ids = IdCounters.Take();
  bool building = Building;
  Building = true;
  Enter();
  try {
   if (!(bool)AccessTools.Method(presetType, "LoadString").Invoke(preset, new object[] { Inward(text) })) throw new InvalidDataException("Character Editor cannot read the pawn");
   AccessTools.Method(presetType, "GeneratePawn").Invoke(preset, new object[] { true, true });
   return AccessTools.Field(presetType, "pawn").GetValue(preset) as Pawn ?? throw new InvalidDataException("Character Editor made no copy of the pawn");
  }
  finally { Exit(); Building = building; IdCounters.Restore(ids); }
 }

 /// <summary>The API's pawn is about to be set: a real pawn becomes its copy. False leaves the editor as it is.</summary>
 internal static bool Redirect(ref Pawn? value, out Pawn? real) {
  real = null;
  if (value == null || rawSet || Building || !Available) return true;
  Refresh();
  if (IsCopy(value)) return true;
  try {
   var copy = CopyOf(value);
   real = value;
   if (ReferenceEquals(copy, Shown)) return false;
   value = copy;
   return true;
  } catch (Exception e) {
   Log.Warning("[RimCoop] Character Editor: no draft of " + value.LabelShort + ": " + e.GetBaseException());
   Session.Notify(CoopUi.T("Edit.NoDraft", value.LabelShortCap));
   return false;
  }
 }

 /// <summary>The editor steps through its list from the pawn it shows: it gets the real one for that moment.</summary>
 internal static void ShowReal() {
  if (DraftOfShown is Draft d && RealPawn(d.PawnId) is Pawn real) {
   rawSet = true;
   try { PawnProperty.SetValue(Api, real); } finally { rawSet = false; }
  }
 }
 internal static void ShowCopy() { if (Shown is Pawn p && !IsCopy(p)) PawnProperty.SetValue(Api, p); }

 static Pawn? RealPawn(int id) => DraftOpsRunner.Find_(id);

 static void Sync() {
  foreach (var d in drafts.Values) {
   if (d.Copy == null) continue;
   try { d.After = PawnText(d.Copy); }
   catch (Exception e) { Log.WarningOnce("[RimCoop] Character Editor: could not save a draft: " + e.GetBaseException().Message, 0x52434453); }
  }
 }

 internal static void Update() {
  if (!CharacterEditorSupport.Present || Current.ProgramState != ProgramState.Playing || !Session.DraftsActive || LongEventHandler.AnyEventNowOrWaiting) return;
  if (Time.realtimeSinceStartup < nextSave) return;
  nextSave = Time.realtimeSinceStartup + 2f;
  Refresh();
  if (Find.WindowStack.Windows.Any(CharacterEditorSupport.IsEditor)) Sync();
  Save();
 }

 static void Done() {
  Sync();
  int sent = 0;
  foreach (var d in drafts.Values.Where(d => d.Changed && !d.Waiting).ToList()) {
   if (!Session.SubmitPawnPatch(new PawnPatch { PawnId = d.PawnId, Label = d.Label, Before = d.Before, After = d.After })) continue;
   d.Sent = d.After; d.SentAt = Time.realtimeSinceStartup; sent++;
  }
  if (sent == 0) { Session.Notify(CoopUi.T("Edit.NothingSent")); return; }
  Session.Inform(CoopUi.T("Edit.Sent"));
  CloseWindows();
 }

 internal static void Answered(int pawnId, bool applied) {
  if (!drafts.TryGetValue(pawnId, out var d)) return;
  string? sent = d.Sent; d.Sent = null;
  if (!applied) return;
  // Edited on after sending: that part stays a draft, counted from what went in.
  if (sent != null && d.After != sent) d.Before = sent; else drafts.Remove(pawnId);
  Save();
 }

 static void Discard() {
  CloseWindows();
  drafts.Clear();
  Save();
 }

 static void CloseWindows() {
  foreach (var w in Find.WindowStack.Windows.Where(IsEditorWindow).ToList()) w.Close(false);
 }

 static void Panel(Window editor) {
  editor.closeOnClickedOutside = false;
  const float width = 190f, height = 154f;
  var at = editor.windowRect;
  float x = at.xMax + 6f;
  if (x + width > UI.screenWidth) x = at.x - width - 6f;
  if (x < 0f) x = UI.screenWidth - width - 6f;
  var rect = new Rect(x, Mathf.Clamp(at.y, 0f, UI.screenHeight - height), width, height);
  int changed = drafts.Values.Count(d => d.Changed);
  Find.WindowStack.ImmediateWindow(0x52434345, rect, WindowLayer.Super, () => {
   var r = rect.AtZero().ContractedBy(8f);
   Text.Font = GameFont.Small;
   GUI.color = CoopUi.Warn;
   Widgets.Label(new Rect(r.x, r.y, r.width, 24f), CoopUi.T("Edit.Draft"));
   GUI.color = Color.white;
   Widgets.Label(new Rect(r.x, r.y + 26f, r.width, 48f), CoopUi.T("Edit.Changed", changed));
   float y = r.y + 76f;
   if (CoopUi.PrimaryButton(new Rect(r.x, y, r.width, 28f), CoopUi.T("Edit.Done"))) Done();
   y += 32f;
   if (CoopUi.SecondaryButton(new Rect(r.x, y, r.width, 28f), CoopUi.T("Edit.Discard"))) Discard();
  });
 }

 // ---- the drafts on disk ----

 static string Pack(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s));
 static string Unpack(string s) => Encoding.UTF8.GetString(Convert.FromBase64String(s));

 static void Save() {
  if (file.Length == 0) return;
  string text = string.Join("\n", drafts.Values.Where(d => d.Changed).OrderBy(d => d.PawnId).Select(d => d.PawnId + " " + Pack(d.Label) + " " + Pack(d.Before) + " " + Pack(d.After)));
  if (text == written) return;
  try { File.WriteAllText(file, text); written = text; }
  catch (Exception e) { Log.WarningOnce("[RimCoop] Could not save the drafts: " + e.Message, 0x52434457); }
 }

 static void Load() {
  if (file.Length == 0 || !File.Exists(file)) return;
  try {
   foreach (var line in File.ReadAllLines(file)) {
    var parts = line.Split(' ');
    if (parts.Length != 4 || !int.TryParse(parts[0], out int id)) continue;
    drafts[id] = new Draft { PawnId = id, Label = Unpack(parts[1]), Before = Unpack(parts[2]), After = Unpack(parts[3]) };
   }
  } catch (Exception e) { Log.Warning("[RimCoop] Could not read the saved drafts: " + e.Message); }
 }

 // ---- host: what a finished draft does to the pawn ----

 internal static (string Problem, List<string[]> Ops, string Skipped) Plan(PawnPatch patch) {
  var real = RealPawn(patch.PawnId);
  if (real == null || real.Dead || real.Destroyed) return ("Gone", new List<string[]>(), "");
  // Only read: the copy takes no part in the shared game, and every player makes the new objects itself.
  var (ops, skipped) = CharacterEditorApply.Plan(real, Build(patch.After), patch);
  return ("", ops, string.Join(",", skipped));
 }

 /// <summary>The IDs the copy takes are given back, so every player keeps issuing the same ones.</summary>
 static class IdCounters {
  static readonly FieldInfo[] counters = typeof(UniqueIDsManager).GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).Where(f => f.FieldType == typeof(int)).ToArray();
  internal static int[] Take() => counters.Select(f => (int)f.GetValue(Find.UniqueIDsManager)).ToArray();
  internal static void Restore(int[] values) { for (int i = 0; i < counters.Length; i++) counters[i].SetValue(Find.UniqueIDsManager, values[i]); }
 }
}

[HarmonyPatch]
static class DraftPawnPatch {
 static bool Prepare() => CharacterEditorSupport.Present;
 static MethodBase TargetMethod() => AccessTools.PropertySetter(AccessTools.TypeByName("CharacterEditor.CEditor"), "Pawn");
 static bool Prefix(ref Pawn? __0, out Pawn? __state) => CharacterEditorDraft.Redirect(ref __0, out __state);
 /// <summary>The editor selects the pawn it shows on the map; a copy is not on it.</summary>
 static void Postfix(Pawn? __state) {
  if (__state == null || !__state.Spawned || __state.Map != Find.CurrentMap || Find.Selector.IsSelected(__state)) return;
  Find.Selector.ClearSelection();
  Find.Selector.Select(__state, false, false);
 }
}

[HarmonyPatch]
static class DraftListStepPatch {
 static bool Prepare() => CharacterEditorSupport.Present;
 static IEnumerable<MethodBase> TargetMethods() => new[] { "AChooseNextPawn", "AChoosePrevPawn" }
  .Select(n => (MethodBase)AccessTools.Method(AccessTools.TypeByName("CharacterEditor.CEditor+EditorUI+BlockPerson"), n)).Where(m => m != null);
 static void Prefix() { if (Session.DraftDepth > 0) CharacterEditorDraft.ShowReal(); }
 static void Finalizer() { if (Session.DraftDepth > 0) CharacterEditorDraft.ShowCopy(); }
}

/// <summary>Off while a draft is edited: whatever adds, removes or moves pawns and things, or changes factions, relations or definitions.</summary>
[HarmonyPatch]
static class DraftBlockPatch {
 static readonly string[] Actions = {
  "CEditor+EditorUI+BlockPerson:AAddPawn,ARemovePawn,ABeginTeleportSelectPawn,AClonePawn,AMoveDown,AMoveUp,AQuickResurrect,ARandomizePawn,ARandomizePawnKeepRace,ALoadPawn",
  "CEditor+EditorUI+BlockBio:ARecruit,AEnslave,AChangeFaction,AChangeIdeo,AOpenIdeoConfig,ASetTitle,ARemoveTitle,AChangeMutant,ASelectMaster,ATrain,AConfirmRaceChange,ACapsuleUI",
  "CEditor+EditorUI+BlockSocial:AAddRelation,AAddIndirectRelation,AToggleRemove,AChangeMentalState,AChangeInspiration",
  "CEditor+EditorUI+BlockInfo:ASetRelation",
  "CEditor+EditorUI+BlockPawnList:AAddStartPawn,AAllowRemovePawn",
  "PawnxTool:Delete,DeleteAllPawns,SpawnOrPassPawn,SpawnPawn,PassToWorld,AddOrCreateExistingPawn,AddOrCreateNewPawn,ReplacePawnWithPawnOfSameRace,TeleportPawn,RecruitPawn,EnslavePawn",
  "PlacingTool:DropThingWithPod,DropAllSelectedWithPod,DropSelectedWithPod,DoDrop,DropPawnWithPod,PlaceInCustomPosition,PlaceMultiplePawnsInCustomPosition,PlaceNearPawn,JustPlace,PlaceInPosition,BeginTeleportPawn,ClearCell,Destroy",
  "ThingTool:Spawn,DmoBuyAndPlaceItem",
  "DialogObjects:ASave,AReset,AResetAll,ADestroy,APlacingMode,ABuy",
 };
 /// <summary>Parts of the windows that are simply not drawn: buttons of the pawn list and the editors of item definitions.</summary>
 static readonly string[] Parts = {
  "CEditor+EditorUI+BlockPawnList:DrawTopBottons",
  // The records tab's capsule button: its window takes things off the map and drops them elsewhere.
  "CEditor+EditorUI+BlockRecords:DrawMiniCapsule",
  "DialogObjects:DrawStatFactors,DrawStatOffsets,DrawCosts,DrawCostsDiff,DrawCostStuffCount,DrawStuffCategories,DrawLayers,DrawCoveredBodyParts,DrawResearchBuilding,DrawTradeTags,DrawApparelTags,DrawOutfitTags,DrawWeaponTags,DrawWeaponTraits,DrawBulletBig,DrawBulletSmall,DrawRangedBig,DrawRangedSmall,DrawDamageSelectors,DrawSounds,DrawSoundCast,DrawOther,DrawEnums,DrawExtras",
 };
 static readonly HashSet<MethodBase> silent = new HashSet<MethodBase>();

 static bool Prepare() => CharacterEditorSupport.Present;
 static IEnumerable<MethodBase> TargetMethods() {
  foreach (var (list, quiet) in new[] { (Actions, false), (Parts, true) })
   foreach (var line in list) {
    var type = AccessTools.TypeByName("CharacterEditor." + line.Split(':')[0]);
    foreach (var name in line.Split(':')[1].Split(',')) {
     var methods = type == null ? new List<MethodInfo>() : AccessTools.GetDeclaredMethods(type).Where(m => m.Name == name && m.ReturnType == typeof(void)).ToList();
     if (methods.Count == 0) Log.Warning("[RimCoop] Character Editor changed: " + line.Split(':')[0] + "." + name + " was not found.");
     foreach (var m in methods) { if (quiet) silent.Add(m); yield return m; }
    }
   }
 }
 static bool Prefix(MethodBase __originalMethod) {
  if (Session.DraftDepth == 0 || CharacterEditorDraft.Building) return true;
  if (!silent.Contains(__originalMethod)) Session.Notify(CoopUi.T("Edit.NotInDraft"));
  return false;
 }
}

/// <summary>A copy is a new pawn of its own: no relatives among real pawns and never one the world already has.</summary>
[HarmonyPatch(typeof(PawnGenerator), nameof(PawnGenerator.GeneratePawn), new[] { typeof(PawnGenerationRequest) })]
static class DraftGenerationPatch {
 static bool Prepare() => CharacterEditorSupport.Present;
 static void Prefix(ref PawnGenerationRequest request) {
  if (!CharacterEditorDraft.Building) return;
  request.CanGeneratePawnRelations = false;
  request.ForceGenerateNewPawn = true;
 }
}

/// <summary>The editor's pawn text gives a copy its title the way a player would: it asks to confirm the loss of
/// the title the generator gave the copy, then grants the title with rewards and a letter, which only this
/// computer would get and the games would part. The copy only has to show the title, so it is just written.</summary>
[HarmonyPatch]
static class DraftTitlePatch {
 static bool Prepare() => CharacterEditorSupport.Present;
 static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("CharacterEditor.NameTool"), "SetRoyalTitleFromSeparatedString");
 static bool Prefix(Pawn __0, string __1) {
  if (!CharacterEditorDraft.Building) return true;
  if (__0?.royalty == null) return false;
  var titles = __0.royalty.AllTitlesForReading;
  titles.Clear();
  var def = string.IsNullOrEmpty(__1) ? null : DefDatabase<RoyalTitleDef>.GetNamedSilentFail(__1);
  var faction = def == null ? null : Find.FactionManager.AllFactionsListForReading
   .Where(f => f.def.RoyalTitlesAwardableInSeniorityOrderForReading.Contains(def)).OrderBy(f => f.loadID).FirstOrDefault();
  if (faction != null) titles.Add(new RoyalTitle { def = def, faction = faction, pawn = __0, receivedTick = Find.TickManager.TicksGame });
  return false;
 }
}

[HarmonyPatch]
static class DraftQuietPatch {
 static bool Prepare() => CharacterEditorSupport.Present && AccessTools.TypeByName("CharacterEditor.MessageTool") != null;
 static IEnumerable<MethodBase> TargetMethods() => AccessTools.GetDeclaredMethods(AccessTools.TypeByName("CharacterEditor.MessageTool")).Where(m => m.Name == "Show" && m.ReturnType == typeof(void));
 static bool Prefix() => !CharacterEditorDraft.Writing && !CharacterEditorDraft.Building;
}

/// <summary>Enter accepts an editor dialog outside its drawing: that too belongs to the draft.</summary>
[HarmonyPatch(typeof(WindowStack), nameof(WindowStack.Notify_PressedAccept))]
static class DraftAcceptPatch {
 static bool Prepare() => CharacterEditorSupport.Present;
 static void Prefix(WindowStack __instance, out bool __state) {
  __state = Session.DraftsActive && __instance.Windows.Any(w => w.GetType().FullName?.StartsWith("CharacterEditor.", StringComparison.Ordinal) == true);
  if (__state) CharacterEditorDraft.Enter();
 }
 static void Finalizer(bool __state) { if (__state) CharacterEditorDraft.Exit(); }
}
}
