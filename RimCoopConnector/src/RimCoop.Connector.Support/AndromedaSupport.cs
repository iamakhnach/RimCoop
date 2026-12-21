using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// Andromeda's mods: the places where their windows change the game directly. Stack gap, Useful Marks, Packable
/// Containers and the research queue of Nice Research Tab declare their own synchronization (Multiplayer API),
/// Nice Inventory Tab is in <see cref="NiceInventoryTabSupport"/>. Here:
/// - Nice Bill Tab draws the whole bills tab before RimCoop's recording of bill edits starts, moves and pastes
///   bills by writing the list, and sets a new bill up after adding it;
/// - Nice Health Tab (1.7) writes through NHTSync without declaring it to the Multiplayer API;
/// - Help me build's button depends on this player's selection and cache;
/// - Nice Research Tab writes the current project into its saved queue while the tab draws.
/// </summary>
internal static class AndromedaSupport {
 const string BillTabId = "Andromeda.NiceBillTab", HealthTabId = "Andromeda.NiceHealthTab",
  HelpMeBuildId = "Andromeda.HelpMeBuild", UsefulMarksId = "Andromeda.UsefulMarks",
  ResearchTabId = "Andromeda.NiceResearchTab";
 const BindingFlags Statics = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly;
 static readonly Harmony harmony = new Harmony("stickeers.rimcoop.andromeda");

 internal static void Register() {
  Support(ResearchTabId, "Nice Research Tab", ResearchTab);
  Support(BillTabId, "Nice Bill Tab", BillTab);
  Support(HealthTabId, "Nice Health Tab", HealthTab);
  Support(HelpMeBuildId, "Help me build", HelpMeBuild);
  Support(UsefulMarksId, "Useful Marks", UsefulMarks);
 }

 static void Support(string packageId, string name, Action setup) {
  if (!ModSupport.Active(packageId)) return;
  try { setup(); Log.Message("[RimCoop] Co-op support for " + name + " enabled."); }
  catch (Exception e) { Log.Warning("[RimCoop] " + name + ": co-op support failed, its windows may desynchronize the game: " + e); }
 }

 static Type TypeNamed(string name) => AccessTools.TypeByName(name) ?? throw new TypeLoadException(name + " not found (another version of the mod?)");
 static MethodInfo Method(Type type, string name) => AccessTools.Method(type, name) ?? throw new MissingMethodException(type.FullName, name);
 static HarmonyMethod Own(string name, int priority = Priority.Normal) => new HarmonyMethod(typeof(AndromedaSupport), name) { priority = priority };

 // ---- Nice Bill Tab ------------------------------------------------------------------------

 static MethodInfo? selTable;
 static Func<Building_WorkTable?>? drawnTable;

 static void BillTab() {
  // The mod makes throwaway mechanoids to read their stats when a game starts or loads. Only the guest loads the
  // colony on joining, so its id counters ran ahead: new things got other ids than on the host (orders on them
  // found nothing, then the games drifted apart). Whatever such a pawn takes is given back, in any state.
  harmony.Patch(Method(TypeNamed("NiceBillTab.StatMechanoidWorker"), "GetMechStats"), prefix: Own(nameof(StatPawnPrefix), Priority.First), finalizer: Own(nameof(StatPawnFinalizer), Priority.Last));
  var drawer = TypeNamed("NiceBillTab.TabBillsDrawer");
  selTable = AccessTools.PropertyGetter(typeof(ITab_Bills), "SelTable");
  var field = AccessTools.Field(drawer, "LastSelTable");
  var property = field == null ? AccessTools.PropertyGetter(drawer, "LastSelTable") : null;
  if (field == null && property == null) throw new MissingMemberException(drawer.FullName, "LastSelTable");
  drawnTable = () => (field != null ? field.GetValue(null) : property!.Invoke(null, null)) as Building_WorkTable;

  // Around the mod's prefix, which draws the tab: ours starts first and ends last, so RimCoop's own
  // recording of the vanilla tab stays nested inside.
  harmony.Patch(Method(typeof(ITab_Bills), "FillTab"), prefix: Own(nameof(TabPrefix), Priority.First), finalizer: Own(nameof(TabFinalizer), Priority.Last));
  harmony.Patch(Method(typeof(BillStack), nameof(BillStack.AddBill)), prefix: Own(nameof(AddBillPrefix), Priority.First));
  foreach (var m in new[] { Method(drawer, "TryAddBillToQueue"), Method(TypeNamed("NiceBillTab.Utils"), "TryAddBillToQueue") })
   harmony.Patch(m, prefix: Own(nameof(NewBillPrefix)), finalizer: Own(nameof(NewBillFinalizer)));
  harmony.Patch(Method(drawer, "InsertBill"), prefix: Own(nameof(InsertBillPrefix)));
  harmony.Patch(Method(drawer, "HandleBillDrop"), prefix: Own(nameof(DropPrefix)), finalizer: Own(nameof(DropFinalizer)));
 }

 static readonly FieldInfo[] idCounters = typeof(UniqueIDsManager).GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).Where(f => f.FieldType == typeof(int)).ToArray();

 static void StatPawnPrefix(out int[]? __state) {
  __state = Current.Game == null || Find.UniqueIDsManager == null ? null : idCounters.Select(f => (int)f.GetValue(Find.UniqueIDsManager)).ToArray();
  Rand.PushState();
 }
 static void StatPawnFinalizer(int[]? __state) {
  Rand.PopState();
  if (__state != null) for (int i = 0; i < idCounters.Length; i++) idCounters[i].SetValue(Find.UniqueIDsManager, __state[i]);
 }

 static void TabPrefix(ITab_Bills __instance, out EditWatch.Scope? __state) {
  __state = null;
  if (!EditWatch.Active) return;
  var table = selTable!.Invoke(__instance, null) as Building_WorkTable;
  __state = EditWatch.Begin(table?.billStack.Bills.Cast<object>().ToArray() ?? new object[0]);
 }
 static void TabFinalizer(EditWatch.Scope? __state) => EditWatch.End(__state);

 // The mod adds a new bill first and chooses its material, name and repeat count afterwards. In co-op the
 // command carries the bill as it is at AddBill, so the add waits until the mod has finished with it.
 static bool deferring;
 static BillStack? heldStack;
 static Bill? heldBill;

 static void NewBillPrefix(out bool __state) {
  __state = !deferring && ColonyInput.Capture;
  if (__state) deferring = true;
 }

 static bool AddBillPrefix(BillStack __instance, Bill bill) {
  if (!deferring || heldBill != null) return true;
  // The mod reads the bill back from the list to set it up, so it stays there until the finalizer.
  heldStack = __instance; heldBill = bill; bill.billStack = __instance;
  __instance.Bills.Add(bill);
  return false;
 }

 static void NewBillFinalizer(bool __state) {
  if (!__state) return;
  deferring = false;
  var stack = heldStack; var bill = heldBill; heldStack = null; heldBill = null;
  if (stack == null || bill == null) return;
  stack.Bills.Remove(bill);
  stack.AddBill(bill);
 }

 /// <summary>Pasting into the middle of the list: shared as an ordinary add, the bill goes to the end.</summary>
 static bool InsertBillPrefix(Building_WorkTable SelTable, Bill bill) {
  if (!ColonyInput.Capture) return true;
  SelTable.billStack.AddBill(bill);
  return false;
 }

 /// <summary>Dragging a bill rewrites the list: put it back and send the move as a reorder.</summary>
 static void DropPrefix(out List<Bill>? __state) =>
  __state = ColonyInput.Capture ? drawnTable!()?.billStack.Bills.ToList() : null;

 static void DropFinalizer(List<Bill>? __state) {
  var stack = __state == null ? null : drawnTable!()?.billStack;
  if (stack == null || stack.Bills.SequenceEqual(__state!)) return;
  var after = stack.Bills.ToList();
  stack.Bills.Clear(); stack.Bills.AddRange(__state!);
  for (int from = 0; from < __state!.Count; from++) {
   var bill = __state[from];
   int to = after.IndexOf(bill);
   if (to < 0 || to == from || !__state.Where(b => b != bill).SequenceEqual(after.Where(b => b != bill))) continue;
   stack.Reorder(bill, to - from);
   return;
  }
 }

 // ---- Nice Health Tab ----------------------------------------------------------------------

 static void HealthTab() {
  var methods = TypeNamed("NiceHealthTab.NHTSync").GetMethods(Statics)
   .Where(m => m.ReturnType == typeof(void) && (m.Name.StartsWith("Set", StringComparison.Ordinal) || m.Name.StartsWith("Reorder", StringComparison.Ordinal))).ToList();
  if (methods.Count == 0) throw new MissingMethodException("NiceHealthTab.NHTSync", "Set*/Reorder*");
  foreach (var m in methods) MpApi.MpBridge.SyncMethod(m);
 }

 // ---- Help me build ------------------------------------------------------------------------

 static MethodInfo? blueprintNeeds, frameNeeds, makeBills;

 static void HelpMeBuild() {
  blueprintNeeds = Method(TypeNamed("HelpMeBuild.GizmoPatchBlueprint"), "ComputeNeededIngredients");
  frameNeeds = Method(TypeNamed("HelpMeBuild.GizmoPatchBuilding"), "GetIngredients");
  makeBills = Method(TypeNamed("HelpMeBuild.Utils"), "MakeBills");
  harmony.Patch(Method(typeof(Blueprint_Build), nameof(Blueprint_Build.GetGizmos)), postfix: Own(nameof(BuildGizmos), Priority.Last));
  harmony.Patch(Method(typeof(Frame), nameof(Frame.GetGizmos)), postfix: Own(nameof(BuildGizmos), Priority.Last));
  MpApi.MpBridge.SyncMethod(Method(typeof(AndromedaSupport), nameof(MakeIngredientBills)));
 }

 /// <summary>The mod's button stays this player's click; what it orders is one shared command.</summary>
 static IEnumerable<Gizmo> BuildGizmos(IEnumerable<Gizmo> __result, object __instance) {
  var target = (Thing)__instance;
  foreach (var gizmo in __result) {
   if (Session.LockstepInputActive && !Session.InSimulation && gizmo is Command_Action command
       && command.action?.Method.DeclaringType?.DeclaringType?.Namespace == "HelpMeBuild") {
    command.action = () => MakeIngredientBills(target);
    GizmoInput.ForceLocal(command);
   }
   yield return gizmo;
  }
 }

 /// <summary>Counted from the map at the tick the command runs, so every peer orders the same bills.</summary>
 static void MakeIngredientBills(Thing target) {
  if (target == null || !target.Spawned) return;
  object? needed = target is Blueprint_Build blueprint ? blueprintNeeds!.Invoke(null, new object[] { blueprint, blueprint.TotalMaterialCost() })
   : target is Frame frame ? frameNeeds!.Invoke(null, new object[] { frame }) : null;
  if (needed == null) return;
  makeBills!.Invoke(null, new object[] { target.Map, needed, target.Position });
 }

 // ---- Nice Research Tab --------------------------------------------------------------------

 /// <summary>Looking at the tab put the current project into the queue, so the queues of the players differed
 /// and later started different projects. The queue changes only inside the shared game.</summary>
 static void ResearchTab() {
  var queue = TypeNamed("NiceResearchTab.ResearchQueue");
  foreach (var name in new[] { "EnsureCurrentInQueue", "EnsureGravtechInQueue" })
   harmony.Patch(Method(queue, name), prefix: Own(nameof(SharedOnly)));
 }

 static bool SharedOnly() => !Session.LockstepInputActive || Session.InSimulation || ModSupport.Replaying > 0;

 // ---- Useful Marks -------------------------------------------------------------------------

 /// <summary>The mod declares a getter synchronized: a window (Legendary Boss) reading it got nothing back
 /// and sent a command every frame. Reading stays local.</summary>
 static void UsefulMarks() =>
  MpApi.MpBridge.SyncMethod(Method(TypeNamed("UsefulMarks.PawnLabelCustomColors_WorldComponent"), "GetMarkerExtraData"), _ => true);
}
}
