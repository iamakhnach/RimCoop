using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// Vanilla Expanded, Alpha and Superhero mods: actions that changed the game on the computer of the player who clicked
/// only. Each one is sent as a command every player runs at the same tick (MpBridge.SyncMethod). Without a co-op game
/// every patch here steps aside and the mod runs as it does alone.
///  - Vanilla Expanded Framework abilities (psycasts and every mod built on them): the cast, the auto-cast switch,
///    the switch of a toggled ability and the auto-cast of a drafted insect's ability;
///  - Superhero Genes: the auto-cast switch of an ability;
///  - Insectoids 2: the colour of a hive;
///  - Gravship, Medieval 2: caches and clipboards that only some computers had;
///  - Aspirations and Android: choices made in their letters.
/// </summary>
internal static class VanillaExpandedSupport {
 static readonly Harmony harmony = new Harmony("stickeers.rimcoop.vanillaexpanded");

 internal static void Register() {
  Try("abilities", Abilities);
  Try("Psycasts toggled abilities", PsycastToggles);
  Try("drafted insect auto-cast", DraftedAutoCast);
  Try("Superhero Genes auto-cast", SuperheroAutoCast);
  Try("Insectoids hive colour", HiveColour);
  Try("Aspirations", Aspirations);
  Try("Android awakening", Awakening);
  Try("Medieval research cost", MaynardCost);
  VanillaExpandedWindows.Register();
 }

 static void Try(string name, Action register) {
  try { register(); }
  catch (Exception e) { Log.Warning("[RimCoop] Vanilla Expanded " + name + ": not synchronized, using it will desynchronize the game: " + e); }
 }

 internal static Type? Named(string name) => AccessTools.TypeByName(name);
 internal static MethodInfo Method(Type type, string name, Type[]? args = null) => AccessTools.Method(type, name, args) ?? throw new MissingMethodException(type.FullName, name);
 internal static FieldInfo Field(Type type, string name) => AccessTools.Field(type, name) ?? throw new MissingFieldException(type.FullName, name);
 static HarmonyMethod Own(string name) => new HarmonyMethod(typeof(VanillaExpandedSupport), name);
 static void Sync(string name) => MpApi.MpBridge.SyncMethod(Method(typeof(VanillaExpandedSupport), name));
 static bool Capturing => MpApi.MpBridge.Capturing;

 // ---- Vanilla Expanded Framework: abilities ----------------------------------------------

 static Type? vefAbility, vefComp;
 static FieldInfo? vefPawn, vefDef, vefAuto, vefFirst;
 static MethodInfo? vefStart, vefEnabled;
 static PropertyInfo? vefLearned, vefCanAuto;

 static void Abilities() {
  vefAbility = Named("VEF.Abilities.Ability"); if (vefAbility == null) return;
  vefComp = Named("VEF.Abilities.CompAbilities")!;
  vefPawn = Field(vefAbility, "pawn"); vefDef = Field(vefAbility, "def"); vefAuto = Field(vefAbility, "autoCast"); vefFirst = Field(vefAbility, "firstTarget");
  vefStart = Method(vefAbility, "StartAbilityJob", new[] { typeof(GlobalTargetInfo[]) });
  vefEnabled = Method(vefAbility, "IsEnabledForPawn");
  vefLearned = AccessTools.Property(vefComp, "LearnedAbilities") ?? throw new MissingMemberException("LearnedAbilities");
  vefCanAuto = AccessTools.Property(vefAbility, "CanAutoCast") ?? throw new MissingMemberException("CanAutoCast");
  Sync(nameof(CastAbility)); Sync(nameof(SetAbilityAutoCast));
  // Every way of casting ends here, after the targets were picked and any "are you sure?" was answered.
  harmony.Patch(vefStart, prefix: Own(nameof(StartPrefix)));
  harmony.Patch(Method(vefAbility, "DoAction"), prefix: Own(nameof(ActionPrefix)));
  // The button and its cursors stay with the player who pressed it.
  GizmoInput.LocalOnly.Add(Named("VEF.Abilities.Command_Ability")!);
  Log.Message("[RimCoop] Co-op support for Vanilla Expanded Framework abilities enabled.");
 }

 static Pawn? PawnOfAbility(object ability) => (Pawn?)vefPawn!.GetValue(ability);

 static object? AbilityOf(Pawn pawn, Def def) {
  var comp = pawn?.AllComps.FirstOrDefault(c => vefComp!.IsInstanceOfType(c));
  if (comp == null) return null;
  return ((IEnumerable)vefLearned!.GetValue(comp)!).Cast<object>().FirstOrDefault(a => vefDef!.GetValue(a) == def);
 }

 static bool StartPrefix(object __instance, GlobalTargetInfo[] __0) {
  if (!Capturing) return true;
  var pawn = PawnOfAbility(__instance);
  if (pawn == null || pawn.Faction != Faction.OfPlayer) return true;
  CastAbility(pawn, (Def)vefDef!.GetValue(__instance)!, string.Join(";", __0.Select(Encode)), Encode((LocalTargetInfo)vefFirst!.GetValue(__instance)!));
  return false;
 }

 static void CastAbility(Pawn pawn, Def def, string targets, string first) {
  if (pawn == null || pawn.Dead || AbilityOf(pawn, def) is not object ability) return;
  var enabled = new object?[] { null };
  // Two players may press the same button before either command arrives: the second finds it recharging.
  if (!(bool)vefEnabled!.Invoke(ability, enabled)!) { Messages.Message((string?)enabled[0] ?? "", pawn, MessageTypeDefOf.RejectInput, false); return; }
  var list = new List<GlobalTargetInfo>();
  foreach (var text in targets.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)) {
   if (!TryDecode(text, out var target)) return;
   list.Add(target);
  }
  if (TryDecode(first, out var chosen)) vefFirst!.SetValue(ability, chosen.HasThing ? new LocalTargetInfo(chosen.Thing) : chosen.Cell.IsValid ? new LocalTargetInfo(chosen.Cell) : LocalTargetInfo.Invalid);
  vefStart!.Invoke(ability, new object[] { list.ToArray() });
 }

 static bool ActionPrefix(object __instance) {
  if (!Capturing || Event.current == null || Event.current.button != 1) return true;
  var pawn = PawnOfAbility(__instance);
  if (pawn == null) return true;
  SetAbilityAutoCast(pawn, (Def)vefDef!.GetValue(__instance)!, (bool)vefCanAuto!.GetValue(__instance)! && !(bool)vefAuto!.GetValue(__instance)!);
  return false;
 }

 static void SetAbilityAutoCast(Pawn pawn, Def def, bool value) {
  if (pawn != null && AbilityOf(pawn, def) is object ability) vefAuto!.SetValue(ability, value);
 }

 static string Number(int n) => n.ToString(CultureInfo.InvariantCulture);
 static string Encode(LocalTargetInfo t) => !t.IsValid ? "-" : t.HasThing ? "#" + Number(t.Thing.thingIDNumber) : "c" + Number(t.Cell.x) + "," + Number(t.Cell.z) + ",-1";
 static string Encode(GlobalTargetInfo t) {
  if (!t.IsValid) return "-";
  if (t.HasThing) return "#" + Number(t.Thing.thingIDNumber);
  if (t.HasWorldObject) return "o" + Number(t.WorldObject.ID);
  if (t.Map != null) return "c" + Number(t.Cell.x) + "," + Number(t.Cell.z) + "," + Number(t.Map.uniqueID);
  return "t" + Number(t.Tile.tileId) + ":" + Number(t.Tile.Layer?.LayerID ?? 0);
 }

 static bool TryDecode(string text, out GlobalTargetInfo target) {
  target = GlobalTargetInfo.Invalid;
  if (text == "-") return true;
  if (text[0] == 'c') {
   var p = text.Substring(1).Split(',');
   var cell = new IntVec3(int.Parse(p[0], CultureInfo.InvariantCulture), 0, int.Parse(p[1], CultureInfo.InvariantCulture));
   int id = int.Parse(p[2], CultureInfo.InvariantCulture);
   if (id < 0) { target = new GlobalTargetInfo(cell, Find.CurrentMap, true); return true; }
   var map = Find.Maps.FirstOrDefault(m => m.uniqueID == id);
   if (map == null || !cell.InBounds(map)) return false;
   target = new GlobalTargetInfo(cell, map);
   return true;
  }
  if (!WorldTargets.TryDecode(text, out target)) return false;
  return true;
 }

 // ---- Psycasts: abilities that are switches ----------------------------------------------

 static Type? toggleCommand;

 static void PsycastToggles() {
  toggleCommand = Named("VanillaPsycastsExpanded.Staticlord.Command_AbilityToggle"); if (toggleCommand == null || vefAbility == null) return;
  Sync(nameof(SetToggle));
  harmony.Patch(AccessTools.DeclaredMethod(toggleCommand, "ProcessInput") ?? throw new MissingMethodException("ProcessInput"), prefix: Own(nameof(TogglePrefix)));
 }

 static PropertyInfo ToggleProperty(object ability) => ability.GetType().GetInterfaces().First(i => i.Name == "IAbilityToggle").GetProperty("Toggle")!;

 static bool TogglePrefix(object __instance) {
  if (!Capturing) return true;
  var ability = Field(toggleCommand!, "ability").GetValue(__instance)!;
  var pawn = PawnOfAbility(ability);
  if (pawn == null) return true;
  SetToggle(pawn, (Def)vefDef!.GetValue(ability)!, !(bool)ToggleProperty(ability).GetValue(ability)!);
  return false;
 }

 static void SetToggle(Pawn pawn, Def def, bool value) {
  if (pawn != null && AbilityOf(pawn, def) is object ability) ToggleProperty(ability).SetValue(ability, value);
 }

 // ---- drafted insects: auto-cast of their abilities ---------------------------------------

 static Type? draftData, draftHolder;

 static void DraftedAutoCast() {
  draftData = Named("VEF.AI.DraftedActionData"); if (draftData == null) return;
  draftHolder = Named("VEF.AI.DraftedActionHolder")!;
  Sync(nameof(SetDraftedAutoCast));
  harmony.Patch(Method(draftData, "ToggleAutoCastFor"), prefix: Own(nameof(DraftedPrefix)));
 }

 static bool DraftedPrefix(object __instance, AbilityDef __0) {
  if (!Capturing) return true;
  var pawn = (Pawn?)AccessTools.Property(draftData, "Pawn")!.GetValue(__instance);
  if (pawn == null) return true;
  SetDraftedAutoCast(pawn, __0, !(bool)Method(draftData!, "AutoCastFor").Invoke(__instance, new object[] { __0 })!);
  return false;
 }

 static void SetDraftedAutoCast(Pawn pawn, AbilityDef def, bool value) {
  if (pawn == null) return;
  var data = Method(draftHolder!, "GetData").Invoke(null, new object[] { pawn })!;
  if ((bool)Method(draftData!, "AutoCastFor").Invoke(data, new object[] { def })! != value) Method(draftData!, "ToggleAutoCastFor").Invoke(data, new object[] { def });
 }

 // ---- Superhero Genes ----------------------------------------------------------------------

 static Type? superCommand, superToggle;

 static void SuperheroAutoCast() {
  superCommand = Named("SuperHeroGenesBase.Command_AbilityAutocastToggle"); superToggle = Named("SuperHeroGenesBase.CompAbilityEffect_AutocastToggle");
  if (superCommand == null || superToggle == null) return;
  Sync(nameof(SetSuperAutoCast));
  harmony.Patch(AccessTools.DeclaredMethod(superCommand, "ProcessInput") ?? throw new MissingMethodException("ProcessInput"), prefix: Own(nameof(SuperPrefix)));
  GizmoInput.LocalOnly.Add(superCommand);
 }

 static bool SuperPrefix(object __instance, Event __0) {
  if (!Capturing || __0 == null || __0.button != 1) return true;
  var toggle = Field(superCommand!, "toggle").GetValue(__instance);
  var ability = (Ability?)Field(superCommand!, "ability").GetValue(__instance);
  if (toggle == null || ability?.pawn == null) return true;
  SetSuperAutoCast(ability.pawn, ability.def, !(bool)Field(superToggle!, "autocast").GetValue(toggle)!);
  return false;
 }

 static void SetSuperAutoCast(Pawn pawn, AbilityDef def, bool value) {
  var effect = pawn?.abilities?.GetAbility(def)?.comps?.FirstOrDefault(c => superToggle!.IsInstanceOfType(c));
  if (effect != null) Field(superToggle!, "autocast").SetValue(effect, value);
 }

 // ---- Insectoids 2: hive colour -----------------------------------------------------------

 static Type? hiveComp;
 static FieldInfo? closureComp;

 static void HiveColour() {
  var gizmo = Named("VFEInsectoids.Gizmo_Hive"); if (gizmo == null) return;
  hiveComp = Named("VFEInsectoids.CompHive")!;
  Sync(nameof(SetHiveColour));
  // The callback of the colour window: the only method of the gizmo (or of a closure of it) that takes a colour and returns nothing.
  var pick = gizmo.GetNestedTypes(AccessTools.all).Append(gizmo).SelectMany(t => t.GetMethods(AccessTools.allDeclared))
   .Single(m => m.ReturnType == typeof(void) && m.Name.Contains("<") && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(Color));
  closureComp = pick.DeclaringType!.GetFields(AccessTools.all).Single(f => f.FieldType == hiveComp);
  harmony.Patch(pick, prefix: Own(nameof(HivePrefix)));
 }

 static bool HivePrefix(object __instance, Color __0) {
  if (!Capturing) return true;
  SetHiveColour((ThingComp)closureComp!.GetValue(__instance)!, __0.r, __0.g, __0.b, __0.a);
  return false;
 }

 static void SetHiveColour(ThingComp hive, float r, float g, float b, float a) {
  if (hive == null) return;
  Field(hiveComp!, "insectColor").SetValue(hive, new Color(r, g, b, a));
  foreach (var insect in (IEnumerable<Pawn>)Field(hiveComp!, "insects").GetValue(hive)!) insect.Drawer.renderer.SetAllGraphicsDirty();
 }

 // ---- Aspirations: the aspirations chosen at a growth moment ------------------------------

 static void Aspirations() {
  // The window calls this and then the game's MakeChoices, which RimCoop already sends: both arrive in this order.
  var letter = Named("VAspirE.ChoiceLetter_GrowthMoment_Aspirations");
  if (letter != null) MpApi.MpBridge.SyncMethod(Method(letter, "MakeAspirationChoices"));
 }

 // ---- Android: an awakened android's passions and trait -----------------------------------

 static Type? awakenedLetter;

 static void Awakening() {
  awakenedLetter = Named("VREAndroids.ChoiceLetter_AndroidAwakened"); if (awakenedLetter == null) return;
  Sync(nameof(Awaken));
  harmony.Patch(Method(awakenedLetter, "MakeChoices"), prefix: Own(nameof(AwakenPrefix)));
 }

 static bool AwakenPrefix(Letter __instance, List<SkillDef> __0, Trait __1) {
  if (!Capturing) return true;
  Awaken(__instance, __0 ?? new List<SkillDef>(), __1?.def, __1?.Degree ?? 0);
  return false;
 }

 static void Awaken(Letter letter, List<SkillDef> passions, TraitDef? trait, int degree) {
  if (letter == null || !Find.LetterStack.LettersListForReading.Contains(letter)) return;
  Method(awakenedLetter!, "MakeChoices").Invoke(letter, new object?[] { passions, trait == null ? null : new Trait(trait, degree) });
  Find.LetterStack.RemoveLetter(letter);
  foreach (var window in Find.WindowStack.Windows.Where(w => w.GetType().Name == "Dialog_AndroidAwakenedChoices").ToList()) window.Close(false);
 }

 // ---- Medieval 2: the storyteller's research cost -----------------------------------------

 static Type? maynard;

 // The mod keeps the factor for 30 ticks. The research window reads it too, and on the computer that opened the
 // window the 30 ticks then started on another tick than everywhere else: outside the simulation nothing is kept.
 static void MaynardCost() {
  maynard = Named("VFEMedieval.ResearchPatchesHelper"); if (maynard == null) return;
  harmony.Patch(Method(maynard, "GetMaynardCostFactor"), prefix: Own(nameof(MaynardPrefix)));
 }

 static bool MaynardPrefix(ref float __result) {
  if (!Session.LockstepControllingClock || Session.InSimulation) return true;
  if (Find.Storyteller?.def?.defName != "VFEM_MaynardMedieval") return true;
  __result = 1f + DefDatabase<ResearchProjectDef>.AllDefsListForReading.Count(p => p.IsFinished) * 0.01f;
  return false;
 }
}
}
