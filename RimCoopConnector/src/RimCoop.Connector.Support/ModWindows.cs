using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using RimWorld.QuestGen;
using UnityEngine;
using Verse;
using Verse.Sound;
using Verse.AI;

namespace RimCoop {
/// <summary>
/// Windows and gizmos of Vanilla Expanded mods that changed the game on the computer of the player who clicked only.
/// Each decision is sent as one command (MpBridge.SyncMethod) that every player runs at the same tick.
///  - Hair Expanded: the styling window a job opens for everyone; the first answer counts and closes it for all;
///  - Ranching Expanded: the nutrition bar of the animal trough, sent when the mouse button is released, and the trough's
///    level written by "paste settings";
///  - Deserters: contraband orders, the services, service quests and plot missions of the deserter network.
/// </summary>
internal static class ModWindows {
 static readonly Harmony harmony = new Harmony("stickeers.rimcoop.modwindows");

 static bool Coop => Session.LockstepControllingClock;

 internal static void Register() {
  Try("Vanilla Hair Expanded", "VanillaExpanded.VHE", Hair);
  Try("Vanilla Ranching Expanded", "vanillaexpanded.ranching", Ranching);
  Try("Vanilla Factions Expanded - Deserters", "OskarPotocki.VFE.Deserters", Deserters);
 }

 static void Try(string name, string packageId, Action register) {
  if (!ModSupport.Active(packageId)) return;
  try { register(); Log.Message("[RimCoop] Co-op support for the windows of " + name + " enabled."); }
  catch (Exception e) { Log.Warning("[RimCoop] " + name + ": its window is not synchronized and will desynchronize the game: " + e); }
 }

 static Type TypeNamed(string name) => AccessTools.TypeByName(name) ?? throw new TypeLoadException(name + " not found");
 static MethodInfo Method(Type type, string name, Type[]? args = null) => AccessTools.Method(type, name, args) ?? throw new MissingMethodException(type.FullName, name);
 static FieldInfo Field(Type type, string name) => AccessTools.Field(type, name) ?? throw new MissingFieldException(type.FullName, name);
 static HarmonyMethod Own(string name) => new HarmonyMethod(typeof(ModWindows), name);
 static void Sync(string name) => MpApi.MpBridge.SyncMethod(Method(typeof(ModWindows), name));

 // ---- Hair Expanded ------------------------------------------------------------------------

 static Type? hairDialog, hairDriver;
 static bool hairAnswered, hairClosing;

 static void Hair() {
  hairDialog = TypeNamed("VanillaHairExpanded.Dialog_ChangeHairstyle");
  hairDriver = TypeNamed("VanillaHairExpanded.JobDriver_ChangeHairstyle");
  Sync(nameof(FinishStyling));
  harmony.Patch(Method(hairDialog, "SetHairstyle"), prefix: Own(nameof(SetHairstylePrefix)));
  harmony.Patch(Method(hairDialog, "PostClose"), prefix: Own(nameof(HairClosePrefix)));
 }

 static Pawn HairPawn(object dialog) => ((JobDriver)Field(hairDialog!, "jobDriver").GetValue(dialog)).pawn;

 static bool SetHairstylePrefix(object __instance) {
  if (!ColonyInput.Capture) return true;
  var chosen = Field(hairDialog!, "newHairBeardCombo").GetValue(__instance);
  var color = (Color)Field(chosen.GetType(), "hairColour").GetValue(chosen);
  hairAnswered = true;
  FinishStyling(HairPawn(__instance), true, (HairDef)Field(chosen.GetType(), "hairDef").GetValue(chosen), (BeardDef)Field(chosen.GetType(), "beardDef").GetValue(chosen),
   color.r, color.g, color.b, color.a, (int)AccessTools.PropertyGetter(hairDialog, "RestyleTicks").Invoke(__instance, null));
  return false;
 }

 /// <summary>Closing only puts this player's preview back; the job goes on when the shared answer runs.</summary>
 static bool HairClosePrefix(object __instance) {
  if (!Coop) return true;
  var pawn = HairPawn(__instance);
  var before = Field(hairDialog!, "initHairBeardCombo").GetValue(__instance);
  Method(before.GetType(), "ApplyToPawn").Invoke(before, new object[] { pawn });
  if (!hairClosing && !hairAnswered && ColonyInput.Capture) FinishStyling(pawn, false, null, null, 0f, 0f, 0f, 0f, 0);
  hairAnswered = false;
  return false;
 }

 static void FinishStyling(Pawn pawn, bool changed, HairDef? hair, BeardDef? beard, float r, float g, float b, float a, int ticks) {
  if (pawn == null) return;
  hairClosing = true;
  try {
   foreach (var window in Find.WindowStack.Windows.Where(w => w.GetType() == hairDialog && HairPawn(w) == pawn).ToList()) window.Close(false);
  } finally { hairClosing = false; }
  var driver = pawn.jobs?.curDriver;
  if (driver == null || driver.GetType() != hairDriver) return;
  if (changed) {
   Field(hairDriver!, "newHairDef").SetValue(driver, hair);
   Field(hairDriver!, "newHairColour").SetValue(driver, (Color?)new Color(r, g, b, a));
   Field(hairDriver!, "newBeardDef").SetValue(driver, beard);
   Field(hairDriver!, "ticksToRestyle").SetValue(driver, ticks);
  }
  driver.ReadyForNextToil();
 }

 // ---- Ranching Expanded: the trough's nutrition bar ------------------------------------------

 static FieldInfo? troughOfGizmo, copiedNutrition;
 static MethodInfo? setNutrition, findTrough;
 static readonly Dictionary<Thing, float> dragged = new Dictionary<Thing, float>();
 static readonly HashSet<Thing> sent = new HashSet<Thing>();

 static void Ranching() {
  var gizmo = TypeNamed("VanillaRanchingExpanded.Gizmo_AnimalTroughNutrition");
  troughOfGizmo = Field(gizmo, "trough");
  setNutrition = Method(TypeNamed("VanillaRanchingExpanded.Building_AnimalTrough"), "SetNutritionTarget");
  Sync(nameof(SetTrough));
  harmony.Patch(AccessTools.PropertySetter(gizmo, "Target") ?? throw new MissingMethodException(gizmo.FullName, "set_Target"), prefix: Own(nameof(TroughSetPrefix)));
  harmony.Patch(AccessTools.PropertyGetter(gizmo, "Target"), postfix: Own(nameof(TroughGetPostfix)));
  harmony.Patch(Method(typeof(Root), nameof(Root.OnGUI)), postfix: Own(nameof(SendDragged)));
  var clipboard = TypeNamed("VanillaRanchingExpanded.VanillaRanchingExpanded_StorageSettingsClipboard_Patches");
  copiedNutrition = Field(clipboard, "copiedNutritionTarget");
  findTrough = Method(clipboard, "FindTrough");
  harmony.Patch(Method(clipboard, "Paste"), prefix: Own(nameof(TroughPastePrefix)));
 }

 // The mod keeps the copied level in this player's memory and writes it into the trough after a paste. The game sends
 // only the storage settings of a paste, so the level goes to everyone as a command of its own.
 static bool TroughPastePrefix(StorageSettings __0) {
  if (!MpApi.MpBridge.Capturing) return true;
  if (copiedNutrition!.GetValue(null) is float percent && findTrough!.Invoke(null, new object[] { __0 }) is Thing trough)
   SetTrough(trough, percent);
  return false;
 }

 // The game's slider works with shares (0..1); the trough keeps a percentage.
 static bool TroughSetPrefix(object __instance, float value) {
  // Not ColonyInput.Capture: the bar is dragged in events that are not clicks.
  if (!MpApi.MpBridge.Capturing) return true;
  var trough = (Thing)troughOfGizmo!.GetValue(__instance);
  dragged[trough] = value; sent.Remove(trough);
  return false;
 }

 static void TroughGetPostfix(object __instance, ref float __result) {
  if (dragged.Count > 0 && dragged.TryGetValue((Thing)troughOfGizmo!.GetValue(__instance), out var value)) __result = value;
 }

 static void SendDragged() {
  if (dragged.Count == 0) return;
  if (!Coop) { dragged.Clear(); sent.Clear(); return; }
  if (Input.GetMouseButton(0)) return;
  foreach (var pair in dragged.ToList())
   if (sent.Add(pair.Key)) SetTrough(pair.Key, Mathf.Round(pair.Value * 100f));
 }

 static void SetTrough(Thing trough, float percent) {
  if (trough != null && !trough.Destroyed) setNutrition!.Invoke(trough, new object[] { percent });
  if (trough != null) { dragged.Remove(trough); sent.Remove(trough); }
 }

 // ---- Deserters: the deserter network ------------------------------------------------------

 static Type? network, cartManager, utilities, component, serviceWorkers, approachChoices;
 static MethodInfo? spendBoth, spendOne, spendService;
 static bool drySpend;
 /// <summary>The map a service of the network was bought on, while it runs.</summary>
 static Map? callMap;

 static void Deserters() {
  network = TypeNamed("VFED.Dialog_DeserterNetwork");
  cartManager = TypeNamed("VFED.ContrabandManager");
  utilities = TypeNamed("VFED.Utilities");
  component = TypeNamed("VFED.WorldComponent_Deserters");
  serviceWorkers = TypeNamed("VFED.DeserterServiceWorkers");
  approachChoices = TypeNamed("VFED.QuestPart_ApproachChoices");
  var services = TypeNamed("VFED.DeserterTabWorker_Services");
  var plots = TypeNamed("VFED.DeserterTabWorker_Plots");
  spendBoth = Method(network, "TrySpendIntel", new[] { typeof(int), typeof(int) });
  spendOne = Method(network, "TrySpendIntel", new[] { typeof(int), typeof(bool) });
  spendService = Method(network, "TrySpendIntel", new[] { typeof(int), typeof(bool), typeof(Func<bool>) });
  foreach (var name in new[] { nameof(OrderContraband), nameof(RunService), nameof(AcceptServiceQuest), nameof(AcceptPlot) }) Sync(name);
  harmony.Patch(spendBoth, prefix: Own(nameof(DrySpendPrefix)));
  harmony.Patch(Method(TypeNamed("VFED.DeserterTabWorker_Contraband"), "DoMainPart"), transpiler: Own(nameof(ContrabandButtons)));
  harmony.Patch(Method(services, "DrawService"), transpiler: Own(nameof(ServiceButton)));
  harmony.Patch(Method(services, "DoMainPart"), transpiler: Own(nameof(ServiceQuestButton)));
  harmony.Patch(Method(plots, "DoMainPart"), transpiler: Own(nameof(PlotChoiceButton)));
  harmony.Patch(Method(plots, "<DoMainPart>b__8_0"), prefix: Own(nameof(PlotConfirmPrefix)));
  foreach (var name in new[] { "CallShuttle", "ChangeCritical", "TryTauntImperials" })
   harmony.Patch(Method(serviceWorkers, name), transpiler: Own(nameof(ServiceMapTranspiler)));
 }

 static Map MapOfDialog(object dialog) => (Map)Field(network!, "Map").GetValue(dialog);

 /// <summary>While one of our buttons is drawn, pressing it only says so: the intel is spent by the command.</summary>
 static bool DrySpendPrefix(ref bool __result) {
  if (!drySpend) return true;
  __result = true;
  return false;
 }

 static bool DrawPurchase(Rect rect, string label, int intel, int critical, object parent, bool disabled) {
  var draw = Method(TypeNamed("VFED.DesertersUIUtility"), "DoPurchaseButton");
  drySpend = Coop;
  try { return (bool)draw.Invoke(null, new[] { rect, label, intel, critical, parent, disabled }); }
  finally { drySpend = false; }
 }

 static IEnumerable<CodeInstruction> Redirect(IEnumerable<CodeInstruction> instructions, Func<CodeInstruction, bool> match, Func<int, IReadOnlyList<CodeInstruction>, int, IEnumerable<CodeInstruction>> replace, int expected) {
  var code = instructions.ToList();
  var result = new List<CodeInstruction>();
  int found = 0;
  for (int i = 0; i < code.Count; i++) {
   if (!match(code[i])) { result.Add(code[i]); continue; }
   var with = replace(found++, code, i).ToList();
   with[0].labels.AddRange(code[i].labels);
   with[0].blocks.AddRange(code[i].blocks);
   result.AddRange(with);
  }
  if (found != expected) throw new InvalidOperationException("The mod's window changed: " + found + " places instead of " + expected + ".");
  return result;
 }

 static bool IsPurchaseButton(CodeInstruction i) => i.operand is MethodInfo m && m.Name == "DoPurchaseButton";

 static IEnumerable<CodeInstruction> ContrabandButtons(IEnumerable<CodeInstruction> instructions) =>
  Redirect(instructions, IsPurchaseButton, (n, _, __) => new[] { new CodeInstruction(OpCodes.Call, Method(typeof(ModWindows), n == 0 ? nameof(DeliveryButton) : nameof(RushButton))) }, 2);

 // Object parameters where the mod's own types are passed: the loader accepts any reference.
 static bool DeliveryButton(Rect rect, string label, int intel, int critical, object parent, bool disabled) => ContrabandButton(false, rect, label, intel, critical, parent, disabled);
 static bool RushButton(Rect rect, string label, int intel, int critical, object parent, bool disabled) => ContrabandButton(true, rect, label, intel, critical, parent, disabled);

 static IDictionary Cart => (IDictionary)Field(cartManager!, "ShoppingCart").GetValue(null);

 static bool ContrabandButton(bool rush, Rect rect, string label, int intel, int critical, object parent, bool disabled) {
  if (!DrawPurchase(rect, label, intel, critical, parent, disabled)) return false;
  if (!Coop) return true;
  var order = new List<string>();
  foreach (DictionaryEntry entry in Cart) order.Add(((ThingDef)Field(entry.Key.GetType(), "Item1").GetValue(entry.Key)).defName + ":" + (int)entry.Value);
  OrderContraband(MapOfDialog(parent), rush, string.Join(";", order));
  Method(cartManager!, "ClearCart").Invoke(null, null);
  return false;
 }

 static bool CanSpend(Map map, int intel, int critical) {
  int Count(string name) => TradeUtility.AllLaunchableThingsForTrade(map).Where(t => t.def.defName == name).Sum(t => t.stackCount);
  return Count("VFED_Intel") >= intel && Count("VFED_CriticalIntel") >= critical;
 }

 static bool Spend(Map map, int intel, int critical) {
  var intelDef = DefDatabase<ThingDef>.GetNamed("VFED_Intel");
  var criticalDef = DefDatabase<ThingDef>.GetNamed("VFED_CriticalIntel");
  // Another player may have spent it between the click and the tick.
  if (!CanSpend(map, intel, critical)) return false;
  if (intel > 0) TradeUtility.LaunchThingsOfType(intelDef, intel, map, null);
  if (critical > 0) TradeUtility.LaunchThingsOfType(criticalDef, critical, map, null);
  foreach (var window in Find.WindowStack.Windows.Where(w => w.GetType() == network && MapOfDialog(w) == map)) {
   var total = Field(network!, "TotalIntel"); total.SetValue(window, (int)total.GetValue(window) - intel);
   var totalCritical = Field(network!, "TotalCriticalIntel"); totalCritical.SetValue(window, (int)totalCritical.GetValue(window) - critical);
  }
  return true;
 }

 static void OrderContraband(Map map, bool rush, string order) {
  if (map == null) return;
  // The mod counts an order's price and size in one static cart: use it, then give the player's own cart back.
  var clear = Method(cartManager!, "ClearCart");
  var add = Method(cartManager!, "AddToCart");
  // The registered goods with their prices. The mod's TryGiveExtension is not a lookup: it gives a fresh,
  // unpriced extension to techprints and refuses everything else.
  var registered = new Dictionary<ThingDef, object>();
  foreach (var item in (IEnumerable)Field(cartManager!, "AllContraband").GetValue(null))
   registered[(ThingDef)Field(item.GetType(), "Item1").GetValue(item)] = Field(item.GetType(), "Item2").GetValue(item);
  void Fill(IEnumerable<(ThingDef def, object extension, int count)> items) {
   clear.Invoke(null, null);
   foreach (var item in items) for (int n = 0; n < item.count; n++) add.Invoke(null, new[] { item.def, item.extension });
  }
  var mine = new List<(ThingDef, object, int)>();
  foreach (DictionaryEntry entry in Cart)
   mine.Add(((ThingDef)Field(entry.Key.GetType(), "Item1").GetValue(entry.Key), Field(entry.Key.GetType(), "Item2").GetValue(entry.Key), (int)entry.Value));
  var ordered = new List<(ThingDef, object, int)>();
  foreach (var part in order.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)) {
   var pair = part.Split(':');
   if (DefDatabase<ThingDef>.GetNamedSilentFail(pair[0]) is ThingDef def && registered.TryGetValue(def, out var extension)) ordered.Add((def, extension, int.Parse(pair[1])));
  }
  if (ordered.Count == 0) return;
  try {
   Fill(ordered);
   int Total(string name) => (int)Field(cartManager!, name).GetValue(null);
   int factor = rush ? 2 : 1, amount = Total("TotalAmount");
   if (!Spend(map, Total("TotalCostIntel") * factor, Total("TotalCostCriticalIntel") * factor)) return;
   var goods = new List<ThingDef>();
   foreach (var (def, extension, count) in ordered)
    for (int n = count * (int)Field(extension.GetType(), "countMult").GetValue(extension); n > 0; n--) goods.Add(def);
   if (rush) DropGoods(map, goods); else SendGoods(goods, amount);
  } finally { Fill(mine); }
 }

 static int DaysToTicks(float days) => (int)Method(utilities!, "DaysToTicks").Invoke(null, new object[] { days });

 static void SendGoods(List<ThingDef> goods, int amount) {
  var slate = new Slate();
  slate.Set("delayTicks", DaysToTicks(((FloatRange)Method(utilities!, "ReceiveTimeRange").Invoke(null, new object[] { amount })).RandomInRange));
  slate.Set("availableTime", DaysToTicks((float)Method(utilities!, "SiteExistTime").Invoke(null, new object[] { amount })));
  slate.Set("itemStashThings", goods);
  QuestUtility.GenerateQuestAndMakeAvailable(DefDatabase<QuestScriptDef>.GetNamed("VFED_DeadDrop"), slate);
 }

 static void DropGoods(Map map, List<ThingDef> goods) {
  var groups = new List<List<Thing>>();
  var group = new List<Thing>();
  foreach (var def in goods) {
   group.Add(ThingMaker.MakeThing(def, def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null).TryMakeMinified());
   if (group.Count > 10) { groups.Add(group); group = new List<Thing>(); }
  }
  groups.Add(group);
  var spot = DropCellFinder.TradeDropSpot(map);
  var faction = (Faction)AccessTools.PropertyGetter(TypeNamed("VFEEmpire.EmpireUtility"), "Deserters").Invoke(null, null);
  DropPodUtility.DropThingGroupsNear(spot, map, groups, 110, false, false, false, false, false, false, faction);
  Messages.Message("VFED.ContrabandArrived".Translate(), new TargetInfo(spot, map), MessageTypeDefOf.PositiveEvent);
 }

 // A service: one call spends the intel around the service's "try" method, then its plain method runs.
 static IEnumerable<CodeInstruction> ServiceButton(IEnumerable<CodeInstruction> instructions) =>
  Redirect(instructions, i => i.Calls(spendService!), (_, __, ___) => new[] {
   new CodeInstruction(OpCodes.Ldarg_2), new CodeInstruction(OpCodes.Call, Method(typeof(ModWindows), nameof(ServiceSpend))) }, 1);

 // In co-op the button only sends the command: false keeps the mod from running the service for this player.
 static bool ServiceSpend(object dialog, int cost, bool critical, Func<bool>? attempt, Def service) {
  if (!Coop) return (bool)spendService!.Invoke(dialog, new object?[] { cost, critical, attempt });
  // Not enough intel: the mod's own check says so.
  if (!(bool)Method(network!, "HasIntel", new[] { typeof(int), typeof(bool) }).Invoke(dialog, new object[] { cost, critical })) {
   spendOne!.Invoke(dialog, new object[] { cost, critical });
   return false;
  }
  RunService(MapOfDialog(dialog), service.defName, critical ? 0 : cost, critical ? cost : 0);
  (Field(service.GetType(), "soundOnSuccess").GetValue(service) as SoundDef)?.PlayOneShotOnCamera();
  return false;
 }

 static void RunService(Map map, string name, int intel, int critical) {
  var def = GenDefDatabase.GetDef(TypeNamed("VFED.DeserterServiceDef"), name, false);
  if (map == null || def == null || !CanSpend(map, intel, critical)) return;
  object? Worker(string field) {
   var reference = Field(def.GetType(), field).GetValue(def);
   return reference == null ? null : Field(reference.GetType(), "Call").GetValue(reference);
  }
  callMap = map;
  try {
   // As in the mod: the intel is only spent when the "try" method succeeds.
   if (Worker("tryWorker") is Func<bool> attempt && !attempt()) return;
   Spend(map, intel, critical);
   (Worker("worker") as Action)?.Invoke();
  } finally { callMap = null; }
 }

 static Map? ServiceCallMap() => callMap ?? Find.CurrentMap;

 static IEnumerable<CodeInstruction> ServiceMapTranspiler(IEnumerable<CodeInstruction> instructions) =>
  ModMapFixes.OwnMap(instructions, () => new[] { new CodeInstruction(OpCodes.Call, Method(typeof(ModWindows), nameof(ServiceCallMap))) });

 // A service quest: the button's click is followed by the acceptance in the same method.
 static IEnumerable<CodeInstruction> ServiceQuestButton(IEnumerable<CodeInstruction> instructions) =>
  Redirect(instructions, IsPurchaseButton, (_, __, ___) => new[] {
   new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Call, Method(typeof(ModWindows), nameof(QuestButton))) }, 1);

 static bool QuestButton(Rect rect, string label, int intel, int critical, object parent, bool disabled, object tab) {
  if (!DrawPurchase(rect, label, intel, critical, parent, disabled)) return false;
  if (!Coop) return true;
  if (Field(tab.GetType(), "selected").GetValue(tab) is Quest quest) AcceptServiceQuest(MapOfDialog(parent), quest.id, intel, critical);
  ((Window)parent).Close();
  return false;
 }

 static Quest? QuestById(int id) => Find.QuestManager.QuestsListForReading.FirstOrDefault(q => q.id == id);

 static void AcceptServiceQuest(Map map, int questId, int intel, int critical) {
  var quest = QuestById(questId);
  if (map == null || quest == null || quest.State != QuestState.NotYetAccepted || !Spend(map, intel, critical)) return;
  quest.hidden = false; quest.hiddenInUI = false;
  var instance = Field(component!, "Instance").GetValue(null);
  ((IList)Field(component!, "ServiceQuests").GetValue(instance)).Remove(quest);
  Method(component!, "EnsureQuestListFilled").Invoke(instance, null);
  quest.Accept(null);
 }

 // A plot mission with a choice of approach: the approach is in the loop's local right before the price is read.
 static IEnumerable<CodeInstruction> PlotChoiceButton(IEnumerable<CodeInstruction> instructions) =>
  Redirect(instructions, i => i.Calls(spendOne!), (_, code, at) => {
   int info = at - 1;
   while (info > 1 && !(code[info].operand is FieldInfo f && f.Name == "info")) info--;
   if (info <= 1) throw new InvalidOperationException("The mod's plot window changed.");
   return new[] {
    new CodeInstruction(OpCodes.Ldarg_0),
    new CodeInstruction(code[info - 2].opcode, code[info - 2].operand), new CodeInstruction(code[info - 1].opcode, code[info - 1].operand),
    new CodeInstruction(OpCodes.Call, Method(typeof(ModWindows), nameof(PlotSpend))) };
  }, 1);

 static Quest? PlotQuest(object tab) {
  var plot = Field(tab.GetType(), "selectedPlot").GetValue(tab);
  return plot == null ? null : (Quest)Field(plot.GetType(), "quest").GetValue(plot);
 }

 static object? Approaches(Quest quest) => quest.PartsListForReading.FirstOrDefault(p => p.GetType() == approachChoices);

 static bool PlotSpend(object dialog, int cost, bool critical, object tab, object choice) {
  if (!Coop) return (bool)spendOne!.Invoke(dialog, new object[] { cost, critical });
  var quest = PlotQuest(tab);
  if (quest != null && Approaches(quest) is object part)
   AcceptPlot(MapOfDialog(dialog), quest.id, ((IList)Field(approachChoices!, "choices").GetValue(part)).IndexOf(choice), critical ? 0 : cost, critical ? cost : 0);
  ((Window)dialog).Close();
  return false;
 }

 static bool PlotConfirmPrefix(object __instance) {
  if (!ColonyInput.Capture) return true;
  var dialog = Field(__instance.GetType().BaseType!, "Parent").GetValue(__instance);
  if (PlotQuest(__instance) is Quest quest) AcceptPlot(MapOfDialog(dialog), quest.id, -1, 0, 0);
  ((Window)dialog).Close();
  return false;
 }

 static void AcceptPlot(Map map, int questId, int choice, int intel, int critical) {
  var quest = QuestById(questId);
  if (map == null || quest == null || quest.State != QuestState.NotYetAccepted || !Spend(map, intel, critical)) return;
  quest.hidden = false; quest.hiddenInUI = false;
  if (choice >= 0 && Approaches(quest) is object part) {
   var choices = (IList)Field(approachChoices!, "choices").GetValue(part);
   if (choice < choices.Count) Method(approachChoices!, "Choose").Invoke(part, new[] { choices[choice] });
  }
  quest.Accept(null);
 }
}
}
