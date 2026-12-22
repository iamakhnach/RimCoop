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
using Verse.AI;

namespace RimCoop {
/// <summary>
/// Windows and tabs of Vanilla Expanded and Alpha mods whose confirmation changed the game on the computer of the player
/// who clicked only. The general window watch cannot send them: they call into the game. Outside a co-op game every
/// patch steps aside.
///  - Outposts: founding an outpost from a caravan, giving and taking items;
///  - Alpha Genes: the three gene windows a job opens (the first choice counts and closes them for everyone);
///  - Ancients: the archite injector and loading the pneumatic tube;
///  - Genetics: starting a growth cell; Insector: creating and editing a geneline;
///  - Psycasts: spending points, unlocking paths and learning psycasts in the tab;
///  - PipeSystem: adding and pasting recipes of a processor; random building graphics;
///  - Drone Factory: the standby box of the drones table.
/// </summary>
internal static class VanillaExpandedWindows {
 static readonly Harmony harmony = new Harmony("stickeers.rimcoop.vanillaexpanded.windows");
 static bool Capturing => MpApi.MpBridge.Capturing;

 internal static void Register() {
  Try("Outposts", Outposts);
  Try("Alpha Genes windows", AlphaGenes);
  Try("Ancients", Ancients);
  Try("Genetics growth cell", () => Direct("GeneticRim.CompGenomorpher", "Initialize"));
  Try("Insector genelines", Genelines);
  Try("Psycasts tab", Psycasts);
  Try("PipeSystem processor", Pipes);
  Try("random building graphics", () => Direct("VEF.Buildings.CompRandomBuildingGraphic", "ChangeGraphic"));
  Try("Drone Factory", Drones);
 }

 static void Try(string name, Action register) {
  try { register(); }
  catch (Exception e) { Log.Warning("[RimCoop] Vanilla Expanded " + name + ": not synchronized, using it will desynchronize the game: " + e); }
 }

 static Type? Named(string name) => VanillaExpandedSupport.Named(name);
 static MethodInfo Method(Type type, string name, Type[]? args = null) => VanillaExpandedSupport.Method(type, name, args);
 static FieldInfo Field(Type type, string name) => VanillaExpandedSupport.Field(type, name);
 static HarmonyMethod Own(string name) => new HarmonyMethod(typeof(VanillaExpandedWindows), name);
 static void Sync(string name) => MpApi.MpBridge.SyncMethod(Method(typeof(VanillaExpandedWindows), name));
 static object? Get(object target, string name) => Field(target.GetType(), name).GetValue(target);

 /// <summary>A method that is the whole action: sent as it is.</summary>
 static void Direct(string typeName, string method) {
  // Declared first: ThingComp has a method of the same name (Initialize).
  if (Named(typeName) is Type type) MpApi.MpBridge.SyncMethod(AccessTools.DeclaredMethod(type, method) ?? Method(type, method));
 }

 static void CloseAll(Type type, Func<Window, bool> which) {
  foreach (var window in Find.WindowStack.Windows.Where(w => w.GetType() == type && which(w)).ToList()) window.Close(false);
 }

 // ---- a button inside a method that draws a whole window ----------------------------------

 static object? drawing, argument;
 static int buttons;

 static void Entering(object __instance) { drawing = __instance; buttons = 0; }
 static void EnteringWith(object __instance, object __1) { drawing = __instance; argument = __1; buttons = 0; }
 static Exception? Left(Exception? __exception) { drawing = null; argument = null; return __exception; }

 /// <summary>Watches the clicks of the buttons that <paramref name="method"/> draws.</summary>
 static void Watch(MethodInfo method, string enter = nameof(Entering)) =>
  harmony.Patch(method, prefix: Own(enter), finalizer: Own(nameof(Left)), transpiler: Own(nameof(Buttons)));

 static IEnumerable<CodeInstruction> Buttons(IEnumerable<CodeInstruction> instructions) {
  foreach (var i in instructions) {
   if ((i.opcode == OpCodes.Call || i.opcode == OpCodes.Callvirt) && i.operand is MethodInfo m && m.DeclaringType == typeof(Widgets) && m.ReturnType == typeof(bool)) {
    var shim = m.Name == nameof(Widgets.ButtonText) ? nameof(TextButton) : m.Name == nameof(Widgets.ButtonInvisible) ? nameof(HiddenButton) : m.Name == nameof(Widgets.ButtonImage) ? nameof(ImageButton) : null;
    var replacement = shim == null ? null : AccessTools.Method(typeof(VanillaExpandedWindows), shim, m.GetParameters().Select(p => p.ParameterType).ToArray());
    if (replacement != null) {
     var call = new CodeInstruction(OpCodes.Call, replacement);
     call.labels.AddRange(i.labels); call.blocks.AddRange(i.blocks);
     yield return call;
     continue;
    }
   }
   yield return i;
  }
 }

 static readonly List<Func<object, string, int, bool>> handlers = new List<Func<object, string, int, bool>>();

 /// <summary>False when the click became a command: the method must not act on it here.</summary>
 static bool Clicked(string label) {
  int index = buttons++;
  return drawing == null || !Capturing || !handlers.Any(h => h(drawing, label, index));
 }

 static bool Pressed(bool clicked, string label) {
  if (!clicked) { buttons++; return false; }
  return Clicked(label);
 }

 static bool TextButton(Rect rect, string label, bool drawBackground, bool doMouseoverSound, bool active, TextAnchor? overrideTextAnchor) =>
  Pressed(Widgets.ButtonText(rect, label, drawBackground, doMouseoverSound, active, overrideTextAnchor), label);
 static bool HiddenButton(Rect butRect, bool doMouseoverSound) => Pressed(Widgets.ButtonInvisible(butRect, doMouseoverSound), "");
 static bool ImageButton(Rect butRect, Texture2D tex, bool doMouseoverSound, string tooltip) =>
  Pressed(Widgets.ButtonImage(butRect, tex, doMouseoverSound, tooltip), tex?.name ?? "");

 // ---- Outposts ----------------------------------------------------------------------------

 static Type? createDialog, giveDialog, takeDialog, outpostType;

 static void Outposts() {
  createDialog = Named("Outposts.Dialog_CreateCamp"); if (createDialog == null) return;
  giveDialog = Named("Outposts.Dialog_GiveItems")!; takeDialog = Named("Outposts.Dialog_TakeItems")!; outpostType = Named("Outposts.Outpost")!;
  Sync(nameof(FoundOutpost)); Sync(nameof(MoveItems));
  Watch(Method(createDialog, "DoOutpostDisplay"), nameof(EnteringWith));
  Watch(Method(giveDialog, "DoBottomButtons"));
  Watch(Method(takeDialog, "DoBottomButtons"));
  handlers.Add(OutpostClick);
 }

 static bool OutpostClick(object window, string label, int index) {
  if (window.GetType() == createDialog) {
   if (label != "Outposts.Dialog.Create".Translate().ToString() || !(argument is WorldObjectDef def)) return false;
   // The mod's own check: an unmet requirement is told to this player by the window itself.
   var validity = (IDictionary)Get(window, "validity")!;
   if (!string.IsNullOrEmpty((string?)Get(validity[def]!, "first"))) return false;
   FoundOutpost((Caravan)Get(window, "creator")!, def);
   ((Window)window).Close(true);
   return true;
  }
  bool take = window.GetType() == takeDialog;
  if (!take && window.GetType() != giveDialog) return false;
  if (label != (take ? "Outposts.Take" : "Outposts.Give").Translate().ToString()) return false;
  var moved = new List<string>();
  foreach (var transferable in (List<TransferableOneWay>)Get(window, "transferables")!)
   if (transferable.HasAnyThing && transferable.CountToTransfer > 0)
    moved.Add(string.Join(",", transferable.things.Select(t => t.thingIDNumber.ToString(CultureInfo.InvariantCulture))) + ":" + transferable.CountToTransfer.ToString(CultureInfo.InvariantCulture));
  if (moved.Count > 0) MoveItems((WorldObject)Get(window, "outpost")!, (Caravan)Get(window, "caravan")!, take, moved);
  ((Window)window).Close(true);
  return true;
 }

 static void FoundOutpost(Caravan caravan, WorldObjectDef def) {
  if (caravan == null || caravan.Destroyed) return;
  var outpost = (WorldObject)WorldObjectMaker.MakeWorldObject(def);
  var taken = Find.WorldObjects.AllWorldObjects.Where(o => outpostType!.IsInstanceOfType(o)).Select(o => (string)Field(outpostType!, "Name").GetValue(o)!);
  Field(outpostType!, "Name").SetValue(outpost, NameGenerator.GenerateName(caravan.Faction.def.settlementNameMaker, taken, false, null));
  outpost.Tile = caravan.Tile;
  outpost.SetFaction(caravan.Faction);
  Find.WorldObjects.Add(outpost);
  foreach (var pawn in caravan.PawnsListForReading.ToList()) Method(outpostType!, "AddPawn").Invoke(outpost, new object[] { pawn });
 }

 static void MoveItems(WorldObject outpost, Caravan caravan, bool take, List<string> moved) {
  if (outpost == null || caravan == null || outpost.Destroyed || caravan.Destroyed) return;
  var available = (take ? ((IEnumerable)AccessTools.Property(outpostType, "Things")!.GetValue(outpost)!).Cast<Thing>() : CaravanInventoryUtility.AllInventoryItems(caravan)).ToList();
  foreach (var entry in moved) {
   var parts = entry.Split(':');
   int left = int.Parse(parts[1], CultureInfo.InvariantCulture);
   foreach (var text in parts[0].Split(',')) {
    if (left <= 0) break;
    int id = int.Parse(text, CultureInfo.InvariantCulture);
    var thing = available.FirstOrDefault(t => t.thingIDNumber == id);
    if (thing == null || thing.Destroyed) continue;
    int count = Math.Min(left, thing.stackCount);
    left -= count;
    bool whole = count == thing.stackCount;
    if (whole) thing.holdingOwner?.Remove(thing);
    if (take) caravan.AddPawnOrItem(whole ? (Thing)Method(outpostType!, "TakeItem").Invoke(outpost, new object[] { thing })! : thing.SplitOff(count), true);
    else Method(outpostType!, "AddItem").Invoke(outpost, new object[] { whole ? thing : thing.SplitOff(count) });
   }
  }
 }

 // ---- Alpha Genes -------------------------------------------------------------------------

 static Type? removeGene, toXenogene, toEndogene;

 static void AlphaGenes() {
  removeGene = Named("AlphaMemes.Dialog_ChooseAndRemoveGene"); if (removeGene == null) return;
  toXenogene = Named("AlphaMemes.Dialog_EndogeneToXenogene")!; toEndogene = Named("AlphaMemes.Dialog_XenogeneToEndogene")!;
  Sync(nameof(ChangeGene));
  foreach (var type in new[] { removeGene, toXenogene, toEndogene }) Watch(Method(type, "DoWindowContents"));
  handlers.Add(GeneClick);
 }

 static bool GeneClick(object window, string label, int index) {
  var type = window.GetType();
  if (type != removeGene && type != toXenogene && type != toEndogene) return false;
  var genes = (List<GeneDef>)Get(window, "genes")!;
  if (label.Length != 0 || index >= genes.Count) return false;
  ChangeGene((Pawn)Get(window, "pawn")!, (Thing)Get(window, "tool")!, genes[index], type == removeGene ? 0 : type == toXenogene ? 1 : 2);
  ((Window)window).Close(true);
  return true;
 }

 static void ChangeGene(Pawn pawn, Thing tool, GeneDef def, int kind) {
  foreach (var type in new[] { removeGene!, toXenogene!, toEndogene! }) CloseAll(type, w => Get(w, "pawn") == pawn && Get(w, "tool") == tool);
  if (pawn?.genes == null || pawn.Map == null || tool == null || tool.Destroyed) return;
  var gene = (kind == 1 ? pawn.genes.Endogenes : kind == 2 ? pawn.genes.Xenogenes : pawn.genes.GenesListForReading).FirstOrDefault(g => g.def == def);
  if (gene == null) return;
  if (CellFinder.TryFindRandomReachableCellNearPosition(pawn.Position, pawn.Position, pawn.Map, 2f, TraverseParms.For(TraverseMode.NoPassClosedDoors), null, null, out var cell))
   FilthMaker.TryMakeFilth(cell, pawn.Map, ThingDefOf.Filth_Blood, 1);
  var coma = DefDatabase<HediffDef>.GetNamedSilentFail("AG_GeneRemovalComa");
  var settings = AccessTools.Field(Named("AlphaGenes.AlphaGenes_Mod"), "settings")?.GetValue(null);
  if (coma != null && settings != null && (bool)Get(settings, "AG_GeneRemovalComa")! && pawn.health.hediffSet.GetFirstHediffOfDef(coma) == null) pawn.health.AddHediff(coma);
  pawn.genes.RemoveGene(gene);
  if (kind != 0) pawn.genes.AddGene(def, kind == 1);
  tool.Destroy();
 }

 // ---- Ancients ----------------------------------------------------------------------------

 static Type? tubeDialog;

 static void Ancients() {
  if (Named("VanillaQuestsExpandedAncients.Building_ArchogenInjector") is Type injector) {
   MpApi.MpBridge.SyncMethod(Method(injector, "ConfirmInjection"));
   MpApi.MpBridge.SyncMethod(Method(injector, "CancelProcess"));
  }
  tubeDialog = Named("VanillaQuestsExpandedAncients.Dialog_LoadPneumaticTube"); if (tubeDialog == null) return;
  Sync(nameof(LoadTube));
  harmony.Patch(Method(tubeDialog, "TryAccept"), prefix: Own(nameof(TubePrefix)));
 }

 static bool TubePrefix(object __instance, ref bool __result) {
  if (!Capturing) return true;
  if ((float)AccessTools.Property(tubeDialog, "MassUsage")!.GetValue(__instance)! > (float)AccessTools.Property(tubeDialog, "MassCapacity")!.GetValue(__instance)!) return true;
  var moved = new List<string>();
  foreach (var transferable in (List<TransferableOneWay>)Get(__instance, "transferables")!)
   if (transferable.CountToTransfer > 0)
    moved.Add(string.Join(",", transferable.things.Select(t => t.thingIDNumber.ToString(CultureInfo.InvariantCulture))) + ":" + transferable.CountToTransfer.ToString(CultureInfo.InvariantCulture));
  LoadTube((ThingComp)Get(__instance, "transporter")!, moved);
  __result = true;
  return false;
 }

 static void LoadTube(ThingComp tube, List<string> moved) {
  if (!(tube is CompTransporter transporter) || transporter.parent?.Map == null) return;
  AccessTools.Method(tube.GetType(), "ResetNotifiedFlag")?.Invoke(tube, null);
  TransporterUtility.InitiateLoading(new List<CompTransporter> { transporter });
  foreach (var entry in moved) {
   var parts = entry.Split(':');
   var transferable = new TransferableOneWay();
   foreach (var text in parts[0].Split(','))
    if (EditAddress.FindThing(int.Parse(text, CultureInfo.InvariantCulture)) is Thing thing) transferable.things.Add(thing);
   if (transferable.HasAnyThing) transporter.AddToTheToLoadList(transferable, int.Parse(parts[1], CultureInfo.InvariantCulture));
  }
 }

 // ---- Insector ----------------------------------------------------------------------------

 static Type? editGeneline, genelines;

 static void Genelines() {
  editGeneline = Named("VanillaRacesExpandedInsector.Window_EditGeneline"); if (editGeneline == null) return;
  genelines = Named("VanillaRacesExpandedInsector.GameComponent_Genelines")!;
  Sync(nameof(SaveGeneline));
  harmony.Patch(Method(editGeneline, "Accept"), prefix: Own(nameof(GenelinePrefix)));
 }

 static object GenelineManager => Current.Game.components.First(c => genelines!.IsInstanceOfType(c));

 static bool GenelinePrefix(object __instance) {
  if (!Capturing) return true;
  var geneline = Get(__instance, "geneline")!;
  bool known = ((IList)Get(GenelineManager, "genelines")!).Contains(geneline);
  var genes = ((IEnumerable)AccessTools.Property(editGeneline, "SelectedGenes")!.GetValue(__instance)!).Cast<Def>().ToList();
  SaveGeneline(known ? (int)Get(geneline, "id")! : 0, genes, (string)Get(__instance, "genelineName")!);
  ((Window)__instance).Close(true);
  return false;
 }

 static void SaveGeneline(int id, List<Def> genes, string name) {
  var manager = GenelineManager;
  var geneline = id == 0 ? Method(genelines!, "CreateGeneline").Invoke(manager, null)!
   : ((IEnumerable)Get(manager, "genelines")!).Cast<object>().FirstOrDefault(g => (int)Get(g, "id")! == id);
  if (geneline == null) return;
  var edit = Method(geneline.GetType(), "EditGeneline");
  var list = (IList)Activator.CreateInstance(edit.GetParameters()[0].ParameterType)!;
  foreach (var gene in genes) list.Add(gene);
  edit.Invoke(geneline, new object[] { list, name });
  if (id == 0) Method(genelines!, "AddGeneline").Invoke(manager, new[] { geneline });
 }

 // ---- Psycasts ----------------------------------------------------------------------------

 static void Psycasts() {
  if (!(Named("VanillaPsycastsExpanded.Hediff_PsycastAbilities") is Type hediff)) return;
  foreach (var name in new[] { "SpentPoints", "ImproveStats", "UnlockPath" }) MpApi.MpBridge.SyncMethod(Method(hediff, name));
  Direct("VEF.Abilities.CompAbilities", "GiveAbility");
 }

 // ---- PipeSystem --------------------------------------------------------------------------

 static Type? processorTab, processorComp;

 static void Pipes() {
  processorTab = Named("PipeSystem.ITab_Processor"); if (processorTab == null) return;
  processorComp = Named("PipeSystem.CompAdvancedResourceProcessor")!;
  Sync(nameof(AddRecipe)); Sync(nameof(PasteRecipes));
  harmony.Patch(Method(Named("PipeSystem.ProcessStack")!, "AddProcess"), prefix: Own(nameof(AddRecipePrefix)));
  Watch(Method(processorTab, "FillTab"));
  handlers.Add(PasteClick);
 }

 static ThingComp? Processor(ThingWithComps thing) => thing?.AllComps.FirstOrDefault(c => processorComp!.IsInstanceOfType(c));
 static object Stack(ThingComp comp) => AccessTools.Property(processorComp, "ProcessStack")!.GetValue(comp)!;

 static bool AddRecipePrefix(object __0, ThingWithComps __1, BillRepeatModeDef __2, int __3, QualityCategory __4) {
  if (!Capturing || !(Processor(__1) is ThingComp comp)) return true;
  AddRecipe(comp, (Def)__0, __2, __3, __4);
  return false;
 }

 static void AddRecipe(ThingComp comp, Def process, BillRepeatModeDef repeat, int count, QualityCategory quality) {
  if (comp == null) return;
  var stack = Stack(comp);
  Method(stack.GetType(), "AddProcess").Invoke(stack, new object[] { process, comp.parent, repeat, count, quality });
 }

 static bool PasteClick(object window, string label, int index) {
  if (window.GetType() != processorTab || label != TexButton.Paste.name) return false;
  var selected = Find.Selector.SingleSelectedThing as ThingWithComps;
  var clipboard = (IDictionary?)AccessTools.Field(Named("PipeSystem.ProcessUtility"), "Clipboard")?.GetValue(null);
  if (clipboard == null || selected == null || !clipboard.Contains(selected.def) || !(Processor(selected) is ThingComp comp)) return false;
  var recipes = ((IEnumerable)clipboard[selected.def]!).Cast<object>().ToList();
  PasteRecipes(comp, recipes.Select(r => (Def)AccessTools.Property(r.GetType(), "Def").GetValue(r)!).ToList(), recipes.Select(r => (BillRepeatModeDef)Get(r, "repeatMode")!).ToList(),
   recipes.Select(r => (int)Get(r, "targetCount")!).ToList(), recipes.Select(r => (QualityCategory)Get(r, "qualityToOutput")!).ToList());
  return true;
 }

 static void PasteRecipes(ThingComp comp, List<Def> processes, List<BillRepeatModeDef> repeats, List<int> counts, List<QualityCategory> qualities) {
  if (comp == null) return;
  var stack = Stack(comp);
  var list = (IList)(AccessTools.Property(stack.GetType(), "Processes")?.GetValue(stack) ?? Get(stack, "processes"))!;
  list.Clear();
  for (int i = 0; i < processes.Count; i++) AddRecipe(comp, processes[i], repeats[i], counts[i], qualities[i]);
  foreach (var process in list) {
   var progress = AccessTools.Property(process.GetType(), "Progress");
   if (progress != null) progress.SetValue(process, 0f); else AccessTools.Field(process.GetType(), "Progress")?.SetValue(process, 0f);
  }
 }

 // ---- Drone Factory -----------------------------------------------------------------------

 static void Drones() {
  var column = Named("VanillaQuestsExpandedDroneFactory.PawnColumnWorker_Standby"); if (column == null) return;
  Sync(nameof(DroneStandby));
  harmony.Patch(AccessTools.DeclaredMethod(column, "SetValue") ?? throw new MissingMethodException("SetValue"), prefix: Own(nameof(DronePrefix)));
 }

 static bool DronePrefix(Pawn __0, bool __1) {
  if (!Capturing) return true;
  DroneStandby(__0, __1);
  return false;
 }

 static void DroneStandby(Pawn drone, bool standby) {
  if (drone == null) return;
  if (drone.Spawned) {
   var job = DefDatabase<JobDef>.GetNamed("VQE_EnterStandby");
   if (standby) drone.jobs.TryTakeOrderedJob(JobMaker.MakeJob(job, drone), JobTag.Misc);
   else if (drone.CurJobDef == job) drone.jobs.StopAll();
   return;
  }
  var station = DefDatabase<ThingDef>.GetNamed("VQE_DroneStandby");
  var reactivate = DefDatabase<DesignationDef>.GetNamed("VQE_ReactivateDrone_Designation");
  foreach (var map in Find.Maps)
   foreach (var building in map.listerBuildings.AllBuildingsColonistOfDef(station)) {
    if (!Equals(AccessTools.Field(building.GetType(), "drone")?.GetValue(building) ?? AccessTools.Property(building.GetType(), "drone")?.GetValue(building), drone)) continue;
    var order = map.designationManager.DesignationOn(building, reactivate);
    if (standby) order?.Delete();
    else if (order == null) map.designationManager.AddDesignation(new Designation(building, reactivate));
    return;
   }
 }
}
}
