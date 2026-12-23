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
/// <summary>The larger windows and tabs: psycast tab, gene choice, item customization, heraldry, barter, vassals.</summary>
internal static partial class VanillaExpandedWindows {
 /// <summary>Runs <paramref name="transpiler"/> over every method of a type and of its closures that it would change.</summary>
 static void Rewrite(Type type, Func<CodeInstruction, bool> wanted, string transpiler) {
  int patched = 0;
  foreach (var t in type.GetNestedTypes(AccessTools.all).Append(type))
   foreach (var m in t.GetMethods(AccessTools.allDeclared).Cast<MethodBase>().Concat(t.GetConstructors(AccessTools.allDeclared))) {
    if (m.IsAbstract || m.ContainsGenericParameters || m.GetMethodBody() == null) continue;
    if (!PatchProcessor.GetOriginalInstructions(m).Any(wanted)) continue;
    harmony.Patch(m, transpiler: Own(transpiler)); patched++;
   }
  if (patched == 0) throw new MissingMethodException(type.FullName, transpiler);
 }

 static CodeInstruction Swap(CodeInstruction old, MethodInfo shim) {
  var call = new CodeInstruction(OpCodes.Call, shim);
  call.labels.AddRange(old.labels); call.blocks.AddRange(old.blocks);
  return call;
 }

 static bool OwnerRuns => Session.CurrentCommandScope != null && Session.IsLocalScope(Session.CurrentCommandScope);

 // ---- Psycasts: points and what they buy --------------------------------------------------

 static Type? psyHediff, vefComp;
 static object? spendingOn;
 static int spending, spendingFrame;
 const int BuyPath = 0, BuyStats = 1, BuyFocus = 2, BuyAbility = 3;

 static void Psycasts() {
  psyHediff = Named("VanillaPsycastsExpanded.Hediff_PsycastAbilities"); if (psyHediff == null) return;
  vefComp = Named("VEF.Abilities.CompAbilities")!;
  Sync(nameof(Buy));
  // The tab spends the points and then takes what was bought in a second call: both travel as one command, so a second
  // press before the first arrived cannot pay twice.
  harmony.Patch(Method(psyHediff, "SpentPoints"), prefix: Own(nameof(SpendPrefix)));
  harmony.Patch(Method(psyHediff, "UnlockPath"), prefix: Own(nameof(PathPrefix)));
  harmony.Patch(Method(psyHediff, "ImproveStats"), prefix: Own(nameof(StatsPrefix)));
  harmony.Patch(Method(psyHediff, "UnlockMeditationFocus"), prefix: Own(nameof(FocusPrefix)));
  harmony.Patch(Method(vefComp, "GiveAbility"), prefix: Own(nameof(AbilityPrefix)));
 }

 static Hediff? Psylink(Pawn? pawn) => pawn?.health?.hediffSet?.hediffs.FirstOrDefault(h => psyHediff!.IsInstanceOfType(h));

 static bool SpendPrefix(Hediff __instance, int __0) {
  if (!Capturing) return true;
  spendingOn = __instance.pawn; spending = __0; spendingFrame = Time.frameCount;
  return false;
 }

 static int Spent(Pawn pawn) {
  int points = spendingOn == pawn && spendingFrame == Time.frameCount ? spending : 0;
  spendingOn = null;
  return points;
 }

 static bool PathPrefix(Hediff __instance, Def __0) { if (!Capturing) return true; Buy(__instance.pawn, BuyPath, __0, 1, Spent(__instance.pawn)); return false; }
 static bool StatsPrefix(Hediff __instance, int __0) { if (!Capturing) return true; Buy(__instance.pawn, BuyStats, null, __0, Spent(__instance.pawn)); return false; }
 static bool FocusPrefix(Hediff __instance, Def __0) { if (!Capturing) return true; Buy(__instance.pawn, BuyFocus, __0, 1, Spent(__instance.pawn)); return false; }
 static bool AbilityPrefix(ThingComp __instance, Def __0) {
  if (!Capturing || !(__instance.parent is Pawn pawn)) return true;
  Buy(pawn, BuyAbility, __0, 1, Spent(pawn));
  return false;
 }

 static void Buy(Pawn pawn, int kind, Def? def, int amount, int points) {
  if (pawn == null) return;
  var hediff = Psylink(pawn);
  var comp = pawn.AllComps.FirstOrDefault(c => vefComp!.IsInstanceOfType(c));
  if (hediff == null && (kind != BuyAbility || points > 0) || kind == BuyAbility && comp == null) return;
  bool Has(string list, string property) => ((IEnumerable)Field(psyHediff!, list).GetValue(hediff)!).Cast<object>()
   .Any(o => property.Length == 0 ? o == (object?)def : AccessTools.Field(o.GetType(), property).GetValue(o) == def);
  if (kind == BuyPath && Has("unlockedPaths", "") || kind == BuyFocus && Has("unlockedMeditationFoci", "")) return;
  if (kind == BuyAbility && ((IEnumerable)AccessTools.Property(vefComp, "LearnedAbilities").GetValue(comp)!).Cast<object>().Any(a => AccessTools.Field(a.GetType(), "def").GetValue(a) == def)) return;
  if (points > 0) {
   if ((int)Field(psyHediff!, "points").GetValue(hediff)! < points) { Messages.Message("VPE.NotEnoughPoints".Translate(), MessageTypeDefOf.RejectInput, false); return; }
   Method(psyHediff!, "SpentPoints").Invoke(hediff, new object[] { points });
  }
  if (kind == BuyAbility) Method(vefComp!, "GiveAbility").Invoke(comp, new object[] { def! });
  else Method(psyHediff!, kind == BuyPath ? "UnlockPath" : kind == BuyStats ? "ImproveStats" : "UnlockMeditationFocus").Invoke(hediff, new object[] { kind == BuyStats ? amount : (object)def! });
 }

 // ---- Psycasts: ability sets --------------------------------------------------------------

 static Type? psyTab, psysetDialog, psySetType;

 static void Psysets() {
  psyTab = Named("VanillaPsycastsExpanded.UI.ITab_Pawn_Psycasts"); if (psyTab == null || psyHediff == null) return;
  psysetDialog = Named("VanillaPsycastsExpanded.UI.Dialog_Psyset")!;
  psySetType = Named("VanillaPsycastsExpanded.PsySet") ?? Named("VanillaPsycastsExpanded.UI.PsySet") ?? throw new TypeLoadException("PsySet");
  Sync(nameof(CreatePsyset)); Sync(nameof(RemovePsyset)); Sync(nameof(PsysetAbility));
  Watch(Method(psyTab, "DoPsysets"));
  handlers.Add(PsysetClick);
  harmony.Patch(Method(psyHediff, "RemovePsySet"), prefix: Own(nameof(RemovePsysetPrefix)));
  Rewrite(psysetDialog, SetCall, nameof(PsysetCalls));
  // The game's own rename window already sends the new name: it only has to know how to find the set again.
  EditAddress.CustomOf = o => psySetType!.IsInstanceOfType(o) && PsysetOwner(o) is (Pawn pawn, int index) ? "psyset:" + pawn.thingIDNumber + ":" + index : null;
  EditAddress.CustomResolve = address => {
   var p = address.Split(':');
   return p.Length == 3 && p[0] == "psyset" && EditAddress.FindThing(int.Parse(p[1], CultureInfo.InvariantCulture)) is Pawn pawn ? PsysetAt(pawn, int.Parse(p[2], CultureInfo.InvariantCulture)) : null;
  };
 }

 static IList? Psysets(Pawn? pawn) => Psylink(pawn) is Hediff h ? (IList)Field(psyHediff!, "psysets").GetValue(h)! : null;
 static object? PsysetAt(Pawn pawn, int index) => Psysets(pawn) is IList list && index >= 0 && index < list.Count ? list[index] : null;

 static (Pawn, int)? PsysetOwner(object set) {
  foreach (var pawn in PawnsFinder.AllMapsWorldAndTemporary_Alive)
   if (pawn.Faction == Faction.OfPlayer && Psysets(pawn) is IList list && list.IndexOf(set) is int i && i >= 0) return (pawn, i);
  return null;
 }

 static bool PsysetClick(object window, string label, int index) {
  if (window.GetType() != psyTab || label != "VPE.CreatePsyset".Translate().ToString() || !(Get(window, "pawn") is Pawn pawn)) return false;
  CreatePsyset(pawn);
  return true;
 }

 static void CreatePsyset(Pawn pawn) {
  if (!(Psysets(pawn) is IList list)) return;
  var set = Activator.CreateInstance(psySetType!);
  Field(psySetType!, "Name").SetValue(set, "VPE.Untitled".Translate().ToString());
  list.Add(set);
  // The set's editor opens for the player who asked for it, as it does alone.
  if (OwnerRuns) Find.WindowStack.Add((Window)Activator.CreateInstance(psysetDialog, set, pawn));
 }

 static bool RemovePsysetPrefix(object __0) {
  if (!Capturing) return true;
  if (PsysetOwner(__0) is (Pawn pawn, int index)) RemovePsyset(pawn, index);
  return false;
 }

 static void RemovePsyset(Pawn pawn, int index) {
  if (Psylink(pawn) is Hediff h && PsysetAt(pawn, index) is object set) Method(psyHediff!, "RemovePsySet").Invoke(h, new[] { set });
 }

 static bool SetCall(CodeInstruction i) => i.operand is MethodInfo m && m.DeclaringType is { IsGenericType: true } t && t.GetGenericTypeDefinition() == typeof(HashSet<>) && (m.Name == "Add" || m.Name == "Remove");

 static IEnumerable<CodeInstruction> PsysetCalls(IEnumerable<CodeInstruction> instructions) {
  foreach (var i in instructions) {
   if (SetCall(i) && ((MethodInfo)i.operand).DeclaringType!.GetGenericArguments()[0] is Type item && typeof(Def).IsAssignableFrom(item))
    yield return Swap(i, AccessTools.Method(typeof(VanillaExpandedWindows), ((MethodInfo)i.operand).Name == "Add" ? nameof(SetAdd) : nameof(SetRemove)).MakeGenericMethod(item));
   else yield return i;
  }
 }

 static bool SetAdd<T>(HashSet<T> set, T item) where T : Def => Capturing && EditedPsyset(set, item!, true) || set.Add(item);
 static bool SetRemove<T>(HashSet<T> set, T item) where T : Def => Capturing && EditedPsyset(set, item!, false) || set.Remove(item);

 static bool EditedPsyset(object abilities, Def def, bool add) {
  foreach (var window in Find.WindowStack.Windows.Where(w => w.GetType() == psysetDialog)) {
   var set = Get(window, "psyset")!;
   if (Get(set, "Abilities") != abilities) continue;
   if (PsysetOwner(set) is (Pawn pawn, int index)) PsysetAbility(pawn, index, def, add);
   return true;
  }
  return false;
 }

 static void PsysetAbility(Pawn pawn, int index, Def def, bool add) {
  if (def == null || !(PsysetAt(pawn, index) is object set)) return;
  var abilities = Get(set, "Abilities")!;
  abilities.GetType().GetMethod(add ? "Add" : "Remove")!.Invoke(abilities, new object[] { def });
 }

 // ---- Ancients: the genes offered after an injection --------------------------------------

 static Type? geneChoice, injector;
 static readonly Dictionary<Thing, Action<GeneDef?, GeneDef?>> offered = new Dictionary<Thing, Action<GeneDef?, GeneDef?>>();

 static void GeneChoice() {
  geneChoice = Named("VanillaQuestsExpandedAncients.Window_GeneChoice"); if (geneChoice == null) return;
  injector = Named("VanillaQuestsExpandedAncients.Building_ArchogenInjector")!;
  Sync(nameof(ChooseGenes));
  // The window opens for everyone from the shared simulation; the first confirmation counts.
  harmony.Patch(AccessTools.GetDeclaredConstructors(geneChoice, false).Single(), postfix: Own(nameof(Offered)));
  Watch(Method(geneChoice, "DoWindowContents"));
  handlers.Add(GeneChoiceClick);
 }

 /// <summary>The injector a callback belongs to: it or one of the closures it sits in holds it.</summary>
 static Thing? Injector(object? holder, int depth) {
  if (holder == null || depth > 3) return null;
  if (injector!.IsInstanceOfType(holder)) return (Thing)holder;
  return holder.GetType().GetFields(AccessTools.all).Where(f => !f.IsStatic && (f.FieldType == injector || f.FieldType.Name.Contains("<>")))
   .Select(f => Injector(f.GetValue(holder), depth + 1)).FirstOrDefault(t => t != null);
 }

 static void Offered(Action<GeneDef?, GeneDef?> __2) {
  if (Injector(__2.Target, 0) is Thing building) offered[building] = __2;
  else Log.Warning("[RimCoop] The injector of the gene choice was not found: choosing there will desynchronize the game.");
 }

 static bool GeneChoiceClick(object window, string label, int index) {
  if (window.GetType() != geneChoice || label != "Confirm".Translate().ToString()) return false;
  var archite = (GeneDef?)Get(window, "selectedArchiteGene"); var side = (GeneDef?)Get(window, "selectedSideEffectGene");
  // Nothing chosen where there is a choice: the window tells this player itself.
  if (archite == null && ((List<GeneDef>)Get(window, "architeGenes")!).Count > 0 || side == null && ((List<GeneDef>)Get(window, "sideEffectGenes")!).Count > 0) return false;
  if (!(Injector(((Delegate)Get(window, "onGenesSelected")!).Target, 0) is Thing building)) return false;
  ChooseGenes(building, archite, side);
  ((Window)window).Close(true);
  return true;
 }

 static void ChooseGenes(Thing building, GeneDef? archite, GeneDef? side) {
  if (building == null || !offered.TryGetValue(building, out var choose)) return;
  offered.Remove(building);
  CloseAll(geneChoice!, w => Injector(((Delegate)Get(w, "onGenesSelected")!).Target, 0) == building);
  choose(archite, side);
 }

 // ---- Vanilla Expanded Framework: item customization --------------------------------------

 static Type? customDialog, customComp;

 static void Customization() {
  customDialog = Named("VEF.Graphics.Dialog_GraphicCustomization") ?? Named("GraphicCustomization.Dialog_GraphicCustomization"); if (customDialog == null) return;
  customComp = (AccessTools.Field(customDialog, "comp") ?? throw new MissingFieldException("comp")).FieldType;
  Sync(nameof(CustomizeItem));
  harmony.Patch(Method(customDialog, "DrawConfirmButton"), prefix: Own(nameof(CustomPrefix)));
  // The looks an item starts with are rolled when it is first drawn: the same roll on every computer.
  harmony.Patch(Method(customComp, "TryInit"), prefix: Own(nameof(RollPrefix)), finalizer: Own(nameof(RollFinalizer)));
 }

 static void RollPrefix(ThingComp __instance, out bool __state) {
  __state = Session.LockstepControllingClock;
  if (__state) Rand.PushState(Gen.HashCombineInt(__instance.parent.thingIDNumber, 0x5EF));
 }
 static Exception? RollFinalizer(Exception? __exception, bool __state) { if (__state) Rand.PopState(); return __exception; }

 static void CustomPrefix(object __instance, ref Action __2) {
  if (!Capturing) return;
  var window = (Window)__instance;
  if (__instance.GetType() == personaDialog) { __2 = PersonaConfirm(window); return; }
  if (__instance.GetType() != customDialog) return;
  __2 = () => {
   var comp = (ThingComp)Get(window, "comp")!;
   var chosen = ((IEnumerable)Get(window, "currentVariants")!).Cast<object>().ToList();
   var picks = new List<int>();
   foreach (var part in Parts(comp)) {
    var variants = (IList)Get(part, "texVariants")!;
    picks.Add(variants.IndexOf(chosen.FirstOrDefault(v => variants.Contains(v))));
   }
   if (Get(window, "pawn") is Pawn pawn) CustomizeItem(pawn, comp.parent, picks, (string?)Get(window, "currentName") ?? "");
   window.Close(true);
  };
 }

 static IEnumerable<object> Parts(ThingComp comp) => ((IEnumerable)Get(comp.props, "graphics")!).Cast<object>();

 static void CustomizeItem(Pawn pawn, Thing item, List<int> picks, string name) {
  if (pawn?.jobs == null || pawn.Dead || item == null || item.Destroyed || !(item is ThingWithComps thing)) return;
  var comp = thing.AllComps.FirstOrDefault(c => customComp!.IsInstanceOfType(c)); if (comp == null) return;
  Method(customComp!, "TryInit").Invoke(comp, null);
  var variants = (IList)Activator.CreateInstance(Field(customComp!, "texVariants").FieldType);
  int i = 0;
  foreach (var part in Parts(comp)) {
   var options = (IList)Get(part, "texVariants")!;
   if (i < picks.Count && picks[i] >= 0 && picks[i] < options.Count) variants.Add(options[picks[i]]);
   i++;
  }
  Field(customComp!, "texVariantsToCustomize").SetValue(comp, variants);
  var named = thing.AllComps.FirstOrDefault(c => c.GetType().Name == "CompGeneratedNames");
  if (named != null) Field(named.GetType(), "name").SetValue(named, name);
  pawn.jobs.TryTakeOrderedJob(JobMaker.MakeJob(DefDatabase<JobDef>.GetNamed("VEF_CustomizeItem"), thing), JobTag.Misc);
 }

 // ---- Medieval 2: heraldry ----------------------------------------------------------------

 static Type? heraldryDialog, tagged;
 static readonly Dictionary<string, float> sent = new Dictionary<string, float>();
 const string ColorTag = "SetColorTag", TextTag = "SetStringTag";

 static void Heraldry() {
  heraldryDialog = Named("VFEMedieval.Dialog_Heraldic"); if (heraldryDialog == null) return;
  tagged = Named("VEF.Graphics.TaggedItemHelper") ?? Named("VEF.TaggedItemHelper") ?? throw new TypeLoadException("TaggedItemHelper");
  Sync(nameof(Heraldic));
  Rewrite(heraldryDialog, TagCall, nameof(TagCalls));
 }

 static bool TagCall(CodeInstruction i) => i.operand is MethodInfo m && m.DeclaringType?.Name == "TaggedItemHelper"
  && (m.Name == ColorTag || m.Name == TextTag || m.Name == "RemoveColorTag" || m.Name == "RemoveStringTag");

 static IEnumerable<CodeInstruction> TagCalls(IEnumerable<CodeInstruction> instructions) {
  foreach (var i in instructions)
   yield return TagCall(i) ? Swap(i, AccessTools.Method(typeof(VanillaExpandedWindows), "Heraldry" + ((MethodInfo)i.operand).Name)) : i;
 }

 static void HeraldrySetColorTag(ILoadReferenceable target, string tag, Color color) => Tag(target, ColorTag, tag, "", color);
 static void HeraldrySetStringTag(ILoadReferenceable target, string tag, string value) => Tag(target, TextTag, tag, value, default);
 static void HeraldryRemoveColorTag(ILoadReferenceable target, string tag) => Tag(target, "RemoveColorTag", tag, "", default);
 static void HeraldryRemoveStringTag(ILoadReferenceable target, string tag) => Tag(target, "RemoveStringTag", tag, "", default);

 static void Tag(ILoadReferenceable target, string method, string tag, string value, Color color) {
  if (!Capturing) { CallTag(target, method, tag, value, color); return; }
  // The window repeats a correction on every frame until it took effect: once a second is enough.
  string key = target.GetUniqueLoadID() + method + tag + value + color;
  if (sent.TryGetValue(key, out float at) && Time.realtimeSinceStartup - at < 1f) return;
  sent[key] = Time.realtimeSinceStartup;
  Heraldic(target as Thing, target is Faction f ? f.loadID : -1, method, tag, value, color.r, color.g, color.b, color.a);
 }

 static void CallTag(ILoadReferenceable target, string method, string tag, string value, Color color) {
  var args = method == ColorTag ? new object[] { target, tag, color } : method == TextTag ? new object[] { target, tag, value } : new object[] { target, tag };
  Method(tagged!, method).Invoke(null, args);
 }

 static void Heraldic(Thing? thing, int faction, string method, string tag, string value, float r, float g, float b, float a) {
  var target = (ILoadReferenceable?)thing ?? Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => f.loadID == faction);
  if (target == null) return;
  CallTag(target, method, tag, value, new Color(r, g, b, a));
  AccessTools.Method(heraldryDialog, "RefreshAllGraphics").Invoke(null, null);
  foreach (var window in Find.WindowStack.Windows.Where(w => w.GetType() == heraldryDialog))
   foreach (var name in new[] { "individualHeraldry", "sharedHeraldry" })
    if (Get(window, name) is object settings) Method(settings.GetType(), "Refresh").Invoke(settings, null);
 }

 // ---- Medieval 2: barter with the merchant guild ------------------------------------------

 static Type? barterDeal, barterDialog, guild;
 static bool bartering, silverIsCurrency;

 static void Barter() {
  barterDeal = Named("VFEMedieval.BarterDeal"); if (barterDeal == null) return;
  barterDialog = Named("VFEMedieval.Dialog_Barter")!; guild = Named("VFEMedieval.MerchantGuild")!;
  Sync(nameof(Exchange));
  harmony.Patch(Method(barterDeal, "TryExecute"), prefix: Own(nameof(BarterPrefix)));
  // While its window is open the mod says nothing is money. The shared game must not depend on who has it open.
  var currency = AccessTools.PropertyGetter(typeof(Tradeable), nameof(Tradeable.IsCurrency));
  harmony.Patch(currency, postfix: new HarmonyMethod(typeof(VanillaExpandedWindows), nameof(CurrencyBefore)) { priority = Priority.First });
  harmony.Patch(currency, postfix: new HarmonyMethod(typeof(VanillaExpandedWindows), nameof(CurrencyAfter)) { priority = Priority.Last });
  // The guild rolls its goods when somebody first looks at them: only the shared game may roll.
  harmony.Patch(AccessTools.PropertyGetter(guild, "Goods"), prefix: Own(nameof(GoodsPrefix)));
  harmony.Patch(AccessTools.DeclaredMethod(guild, "TickInterval") ?? throw new MissingMethodException("TickInterval"), postfix: Own(nameof(StockPostfix)));
 }

 static void CurrencyBefore(bool __result) => silverIsCurrency = __result;
 static void CurrencyAfter(ref bool __result) { if (Session.InSimulation) __result = !bartering && silverIsCurrency; }

 static bool GoodsPrefix(object __instance, ref IEnumerable<Thing> __result) {
  if (!Session.LockstepControllingClock || Session.InSimulation || Field(__instance.GetType(), "stock").GetValue(__instance) != null) return true;
  __result = Enumerable.Empty<Thing>();
  return false;
 }

 static void StockPostfix(object __instance) {
  if (Session.LockstepControllingClock && Field(__instance.GetType(), "stock").GetValue(__instance) == null) Method(__instance.GetType(), "RegenerateStock").Invoke(__instance, null);
 }

 static IEnumerable<Tradeable> Tradeables(object deal) =>
  ((List<Tradeable>)Field(barterDeal!, "tradeablesPlayer").GetValue(deal)!).Concat((List<Tradeable>)Field(barterDeal!, "tradeablesTrader").GetValue(deal)!);

 static bool BarterPrefix(object __instance, ref bool actuallyTraded, ref bool __result) {
  if (!Capturing) return true;
  var moved = Tradeables(__instance).Where(t => t.CountToTransfer != 0).Select(t => TradeSync.KeyOf(t) + "=" + t.CountToTransfer.ToString(CultureInfo.InvariantCulture)).ToList();
  actuallyTraded = moved.Count > 0;
  __result = true;
  if (actuallyTraded && TradeSession.trader is WorldObject trader) Exchange(TradeSession.playerNegotiator, trader, moved);
  return false;
 }

 static void Exchange(Pawn negotiator, WorldObject trader, List<string> moved) {
  if (negotiator == null || negotiator.Dead || !(trader is ITrader seller) || trader.Destroyed) return;
  var keepTrader = TradeSession.trader; var keepNegotiator = TradeSession.playerNegotiator; var keepDeal = TradeSession.deal; bool keepGift = TradeSession.giftMode;
  bartering = true;
  try {
   TradeSession.SetupWith(seller, negotiator, false);
   var deal = Activator.CreateInstance(barterDeal!);
   var byKey = Tradeables(deal).GroupBy(TradeSync.KeyOf).ToDictionary(g => g.Key, g => g.First());
   foreach (var entry in moved) {
    int eq = entry.IndexOf('=');
    int count = int.Parse(entry.Substring(eq + 1), CultureInfo.InvariantCulture);
    if (!byKey.TryGetValue(entry.Substring(0, eq), out var t) || !t.CanAdjustTo(count).Accepted) { Messages.Message(CoopUi.T("BarterChanged"), MessageTypeDefOf.RejectInput, false); return; }
    t.AdjustTo(count);
   }
   // The window's own condition: what is given is worth at least half of the exchange.
   if ((float)AccessTools.Property(barterDeal, "Fairness").GetValue(deal)! < 0.5f) return;
   var args = new object[] { false };
   Method(barterDeal!, "TryExecute").Invoke(deal, args);
   CaravanUtility.GetCaravan(negotiator)?.RecacheInventory();
   // The same window of the other players shows goods that changed hands.
   CloseAll(barterDialog!, _ => true);
  } finally {
   bartering = false;
   TradeSession.trader = keepTrader; TradeSession.playerNegotiator = keepNegotiator; TradeSession.deal = keepDeal; TradeSession.giftMode = keepGift;
  }
 }

 // ---- Empire: vassals ---------------------------------------------------------------------

 static Type? vassals, titheInfo, vassalWorker;

 static void Vassals() {
  vassals = Named("VFEEmpire.WorldComponent_Vassals"); if (vassals == null) return;
  titheInfo = Named("VFEEmpire.TitheInfo")!; vassalWorker = Named("VFEEmpire.RoyaltyTabWorker_Vassals")!;
  Sync(nameof(SetTitheLord)); Sync(nameof(SetTitheDays)); Sync(nameof(SetTitheSetting));
  MpApi.MpBridge.SyncMethod(Method(vassals, "ReleaseAllVassalsOf"));
  Rewrite(vassalWorker, TitheStore, nameof(TitheStores));
  // A settlement's terms are rolled when the tab first lists it: the same roll everywhere, and the tab alone keeps nothing.
  harmony.Patch(Method(vassals, "GetTitheInfo"), prefix: Own(nameof(TithePrefix)), finalizer: Own(nameof(TitheFinalizer)));
 }

 // Entries shown by the tab and not yet in the save: kept so the tab sees the same object from frame to frame.
 static readonly Dictionary<Settlement, object> shown = new Dictionary<Settlement, object>();

 static bool TithePrefix(object __instance, Settlement __0, ref object? __result, out int __state) {
  __state = 0;
  if (!Session.LockstepControllingClock || ((IDictionary)Field(vassals!, "titheInfo").GetValue(__instance)!).Contains(__0)) return true;
  if (!Session.InSimulation && shown.TryGetValue(__0, out var kept)) { __result = kept; return false; }
  __state = Session.InSimulation ? 1 : 2;
  Rand.PushState(Gen.HashCombineInt(Find.World.info.Seed, __0.ID));
  return true;
 }

 static Exception? TitheFinalizer(Exception? __exception, object __instance, Settlement __0, object? __result, int __state) {
  if (__state != 0) Rand.PopState();
  if (__state == 2) {
   ((IDictionary)Field(vassals!, "titheInfo").GetValue(__instance)!).Remove(__0);
   if (__result != null) shown[__0] = __result;
  }
  return __exception;
 }

 static bool TitheStore(CodeInstruction i) => i.opcode == OpCodes.Stfld && i.operand is FieldInfo f && f.DeclaringType == titheInfo && (f.Name == "Lord" || f.Name == "DaysSinceDelivery" || f.Name == "Setting");

 static IEnumerable<CodeInstruction> TitheStores(IEnumerable<CodeInstruction> instructions) {
  foreach (var i in instructions)
   if (!TitheStore(i)) yield return i;
   else {
    var name = ((FieldInfo)i.operand).Name;
    yield return Swap(i, AccessTools.Method(typeof(VanillaExpandedWindows), name == "Lord" ? nameof(StoreLord) : name == "Setting" ? nameof(StoreSetting) : nameof(StoreDays)));
   }
 }

 static Settlement SettlementOf(object info) => (Settlement)Field(titheInfo!, "Settlement").GetValue(info)!;
 static object? Tithe(Settlement settlement) {
  var component = Find.World.components.FirstOrDefault(c => c.GetType() == vassals);
  return component == null || settlement == null ? null : Method(vassals!, "GetTitheInfo").Invoke(component, new object[] { settlement });
 }
 static void Store(object info, string name, object? value) {
  var field = Field(titheInfo!, name);
  field.SetValue(info, value != null && field.FieldType.IsEnum ? Enum.ToObject(field.FieldType, value) : value);
 }

 static void StoreLord(object info, Pawn lord) { if (Capturing) SetTitheLord(SettlementOf(info), lord); else Store(info, "Lord", lord); }
 static void StoreDays(object info, int days) { if (Capturing) SetTitheDays(SettlementOf(info), days); else Store(info, "DaysSinceDelivery", days); }
 static void StoreSetting(object info, int setting) { if (Capturing) SetTitheSetting(SettlementOf(info), setting); else Store(info, "Setting", setting); }

 static void SetTitheDays(Settlement settlement, int days) { if (Tithe(settlement) is object info) Store(info, "DaysSinceDelivery", days); }
 static void SetTitheSetting(Settlement settlement, int setting) { if (Tithe(settlement) is object info) Store(info, "Setting", setting); }
 static void SetTitheLord(Settlement settlement, Pawn lord) {
  if (!(Tithe(settlement) is object info)) return;
  // Two players may take the last places: the lord needs a free one when the command arrives.
  if (lord != null) {
   if (Field(titheInfo!, "Lord").GetValue(info) != null) return;
   var free = Method(Named("VFEEmpire.VassalUtility")!, "VassalagePointsAvailable").Invoke(null, new object[] { lord.royalty, Faction.OfEmpire });
   if ((int)free! <= 0) return;
  }
  Store(info, "Lord", lord);
 }
}
}
