using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// Universal Trade Hub: buying a subscription, cancelling it, placing an order and cancelling one change the game from
/// the windows, so in co-op they happened only for the player who clicked. Each is sent as a command (uth.*) and every
/// computer runs the mod's own method for it. The price and the delivery time are the ones the clicking player saw.
/// </summary>
internal static class UniversalTradeHubSupport {
 internal const string PackageId = "alt4s.UniversalTradeHub";
 const string SubscribeKind = "uth.subscribe", UnsubscribeKind = "uth.unsubscribe", OrderKind = "uth.order", CancelKind = "uth.cancel";

 static Type? T(string name) => AccessTools.TypeByName("Universal_Trade_Hub." + name);
 static FieldInfo? F(Type? type, string name) => type == null ? null : AccessTools.Field(type, name);
 static MethodInfo? M(Type? type, string name) => type == null ? null : AccessTools.DeclaredMethod(type, name);

 static readonly Type? subscriptionMenu = T("UTH_SubscriptionMenu"), finalMenu = T("UTH_FinalOrderMenu"), activeMenu = T("UTH_ActiveOrdersMenu");
 static readonly Type? tracker = T("UTH_WorldComponent_SubscriptionTracker"), scheduler = T("UTH_WorldComponent_OrderScheduler"), order = T("ScheduledOrderData");

 internal static readonly MethodInfo? Purchase = M(subscriptionMenu, "ProcessPurchase"), Contents = M(subscriptionMenu, "DoWindowContents");
 internal static readonly MethodInfo? Place = M(finalMenu, "PlaceOrderAndScheduleDelivery"), Cancel = M(activeMenu, "CancelOrder");
 static readonly MethodInfo? refund = M(scheduler, "RefundOrder");
 static readonly PropertyInfo? orders = scheduler == null ? null : AccessTools.Property(scheduler, "ScheduledOrders");

 static readonly FieldInfo? subConsole = F(subscriptionMenu, "console"), subTracker = F(subscriptionMenu, "subscriptionTracker");
 static readonly FieldInfo? orderConsole = F(finalMenu, "console"), items = F(finalMenu, "orderedItems"), qualities = F(finalMenu, "orderedItemsQualities"), insured = F(finalMenu, "insuranceChecked");
 static readonly FieldInfo? active = F(tracker, "hasSubscription"), deliveryTick = F(order, "deliveryTick"), orderCost = F(order, "orderCost");

 internal static bool Available => Purchase != null && Contents != null && Place != null && Cancel != null && refund != null && orders != null
  && subConsole != null && subTracker != null && orderConsole != null && items != null && qualities != null && insured != null && active != null && deliveryTick != null && orderCost != null;

 internal static void Register() {
  if (!Available) return;
  ModSupport.Register(SubscribeKind, ApplySubscribe);
  ModSupport.Register(UnsubscribeKind, ApplyUnsubscribe);
  ModSupport.Register(OrderKind, ApplyOrder);
  ModSupport.Register(CancelKind, ApplyCancel);
 }

 static object? Component(Type type) => Find.World.components.FirstOrDefault(c => c.GetType() == type);
 static string I(int v) => v.ToString(CultureInfo.InvariantCulture);
 static string R(float v) => v.ToString("R", CultureInfo.InvariantCulture);
 static bool N(string s, out int v) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v);
 static bool N(string s, out float v) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);

 static Map? MapOf(Intent c) => Find.Maps.FirstOrDefault(m => m.uniqueID.ToString() == c.Map);
 static Thing? Console(Map? map, string id) => N(id, out int n) ? map?.listerThings.AllThings.FirstOrDefault(t => t.thingIDNumber == n) : null;
 static int Silver(Map map) => TradeUtility.AllLaunchableThingsForTrade(map).Where(t => t.def == ThingDefOf.Silver).Sum(t => t.stackCount);

 /// <summary>Runs a method of the mod on a window that was never opened: its constructor reads the screen state of one
 /// player, and the method needs only the fields set here.</summary>
 static string? Run(Map map, Type type, Action<object> fill, MethodInfo method, params object[] args) {
  try {
   return MapContext.Run<string?>(map, () => {
    var window = FormatterServices.GetUninitializedObject(type);
    fill(window);
    method.Invoke(window, args);
    return null;
   });
  } catch (TargetInvocationException e) { return "The trade hub action failed: " + (e.InnerException?.Message ?? e.Message); }
 }

 // ---- subscription ----

 internal static bool SendSubscribe(object window, float price, float days) {
  if (!MpApi.MpBridge.Capturing) return true;
  if (subConsole!.GetValue(window) is not Thing console || console.Map == null) return true;
  ModSupport.Submit(SubscribeKind, console.Map, string.Join(";", I(console.thingIDNumber), R(price), R(days)));
  return false;
 }

 static string? ApplySubscribe(Intent c) {
  var p = c.Option.Split(';');
  if (p.Length != 3 || !N(p[1], out float price) || !N(p[2], out float days)) return "Invalid command";
  var map = MapOf(c);
  var console = Console(map, p[0]);
  var state = Component(tracker!);
  if (map == null || console == null || state == null) return "The trade hub console is no longer there";
  if ((bool)active!.GetValue(state)) return "The subscription is already active";
  if (Silver(map) < (int)price) return "Not enough silver for this";
  return Run(map, subscriptionMenu!, w => { subConsole!.SetValue(w, console); subTracker!.SetValue(w, state); }, Purchase!, price, days);
 }

 /// <summary>"Cancel subscription" is written straight into the save component inside the window's drawing: the
 /// change is taken back and sent.</summary>
 internal static bool BeforeDraw() => MpApi.MpBridge.Capturing && Component(tracker!) is { } state && (bool)active!.GetValue(state);

 internal static void AfterDraw(bool was) {
  if (!was || Component(tracker!) is not { } state || (bool)active!.GetValue(state)) return;
  active.SetValue(state, true);
  ModSupport.Submit(UnsubscribeKind, null, "");
 }

 static string? ApplyUnsubscribe(Intent c) {
  if (Component(tracker!) is not { } state) return "Invalid command";
  active!.SetValue(state, false);
  return null;
 }

 // ---- orders ----

 internal static bool SendOrder(object window, float finalPrice, float insuranceCost, float days) {
  if (!MpApi.MpBridge.Capturing) return true;
  if (orderConsole!.GetValue(window) is not Thing console || console.Map == null || items!.GetValue(window) is not IDictionary cart) return true;
  var quality = qualities!.GetValue(window) as IDictionary;
  var lines = cart.Keys.Cast<ThingDef>().Select(def => def.defName + ":" + I((int)cart[def]!) + ":" + I(quality != null && quality.Contains(def) ? (int)quality[def]! : 2));
  ModSupport.Submit(OrderKind, console.Map, string.Join(";", new[] { I(console.thingIDNumber), R(finalPrice), R(insuranceCost), R(days), (bool)insured!.GetValue(window) ? "1" : "0" }.Concat(lines)));
  return false;
 }

 static string? ApplyOrder(Intent c) {
  var p = c.Option.Split(';');
  if (p.Length < 6 || !N(p[1], out float price) || !N(p[2], out float insurance) || !N(p[3], out float days)) return "Invalid command";
  var map = MapOf(c);
  var console = Console(map, p[0]);
  if (map == null || console == null) return "The trade hub console is no longer there";
  var cart = new Dictionary<ThingDef, int>();
  var quality = new Dictionary<ThingDef, int>();
  foreach (var line in p.Skip(5)) {
   var part = line.Split(':');
   if (part.Length != 3 || !N(part[1], out int count) || !N(part[2], out int level) || DefDatabase<ThingDef>.GetNamedSilentFail(part[0]) is not { } def) return "Invalid command";
   cart[def] = count; quality[def] = level;
  }
  if (Silver(map) < (int)price) return "Not enough silver for this";
  return Run(map, finalMenu!, w => {
   orderConsole!.SetValue(w, console); items!.SetValue(w, cart); qualities!.SetValue(w, quality); insured!.SetValue(w, p[4] == "1");
  }, Place!, price, insurance, days);
 }

 internal static bool SendCancel(object scheduled) {
  if (!MpApi.MpBridge.Capturing) return true;
  if (Component(scheduler!) is not { } component || orders!.GetValue(component) is not IList list) return true;
  int index = list.IndexOf(scheduled);
  if (index < 0) return false;
  ModSupport.Submit(CancelKind, null, string.Join(";", I(index), I((int)deliveryTick!.GetValue(scheduled)), R((float)orderCost!.GetValue(scheduled))));
  return false;
 }

 static string? ApplyCancel(Intent c) {
  var p = c.Option.Split(';');
  if (p.Length != 3 || !N(p[0], out int index) || !N(p[1], out int tick) || !N(p[2], out float cost)) return "Invalid command";
  if (Component(scheduler!) is not { } component || orders!.GetValue(component) is not IList list) return "Invalid command";
  // An order delivered or cancelled meanwhile moves the others up, so the number alone does not name it.
  var found = list.Cast<object>().Select((o, i) => (o, i)).Where(x => (int)deliveryTick!.GetValue(x.o) == tick && (float)orderCost!.GetValue(x.o) == cost)
   .OrderBy(x => Math.Abs(x.i - index)).Select(x => x.o).FirstOrDefault();
  if (found == null) return "This order is already gone";
  try {
   refund!.Invoke(component, new[] { found, (object)false });
  } catch (TargetInvocationException e) { return "The trade hub action failed: " + (e.InnerException?.Message ?? e.Message); }
  // Taken out at once: the mod only marks it, and a second cancellation before its next check would refund it twice.
  list.Remove(found);
  return null;
 }
}

[ForMod(UniversalTradeHubSupport.PackageId)]
[HarmonyPatch]
static class UniversalTradeHubPurchasePatch {
 static bool Prepare() => UniversalTradeHubSupport.Available;
 static MethodBase TargetMethod() => UniversalTradeHubSupport.Purchase!;
 static bool Prefix(object __instance, float __0, float __1) => UniversalTradeHubSupport.SendSubscribe(__instance, __0, __1);
}

[ForMod(UniversalTradeHubSupport.PackageId)]
[HarmonyPatch]
static class UniversalTradeHubUnsubscribePatch {
 static bool Prepare() => UniversalTradeHubSupport.Available;
 static MethodBase TargetMethod() => UniversalTradeHubSupport.Contents!;
 static void Prefix(out bool __state) => __state = UniversalTradeHubSupport.BeforeDraw();
 static void Postfix(bool __state) => UniversalTradeHubSupport.AfterDraw(__state);
}

[ForMod(UniversalTradeHubSupport.PackageId)]
[HarmonyPatch]
static class UniversalTradeHubOrderPatch {
 static bool Prepare() => UniversalTradeHubSupport.Available;
 static MethodBase TargetMethod() => UniversalTradeHubSupport.Place!;
 static bool Prefix(object __instance, float __0, float __1, float __2) => UniversalTradeHubSupport.SendOrder(__instance, __0, __1, __2);
}

[ForMod(UniversalTradeHubSupport.PackageId)]
[HarmonyPatch]
static class UniversalTradeHubCancelPatch {
 static bool Prepare() => UniversalTradeHubSupport.Available;
 static MethodBase TargetMethod() => UniversalTradeHubSupport.Cancel!;
 static bool Prefix(object __0) => UniversalTradeHubSupport.SendCancel(__0);
}

/// <summary>The console's window is opened by the pawn's job, inside the simulation, so it appeared for every player.
/// It opens for the one who sent the pawn there.</summary>
[ForMod(UniversalTradeHubSupport.PackageId)]
[HarmonyPatch]
static class UniversalTradeHubCallPatch {
 /// <summary>Pawns another player sent to a console. Not saved: after a load the window shows to everyone once.</summary>
 internal static readonly HashSet<int> SentByOthers = new HashSet<int>();
 static MethodInfo? Target => AccessTools.TypeByName("Universal_Trade_Hub.Building_UniversalTradeConsole") is { } t ? AccessTools.DeclaredMethod(t, "CallHub") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;

 static void Postfix(Pawn __0) {
  if (!Session.InSimulation || Session.CurrentCommandScope == null) return;
  if (Session.IsLocalScope(Session.CurrentCommandScope)) SentByOthers.Remove(__0.thingIDNumber);
  else SentByOthers.Add(__0.thingIDNumber);
 }
}

[ForMod(UniversalTradeHubSupport.PackageId)]
[HarmonyPatch(typeof(WindowStack), nameof(WindowStack.Add))]
static class UniversalTradeHubWindowPatch {
 static readonly Type? menu = AccessTools.TypeByName("Universal_Trade_Hub.UTH_TradingMenu");
 static readonly FieldInfo? pawn = menu == null ? null : AccessTools.GetDeclaredFields(menu).FirstOrDefault(f => f.FieldType == typeof(Pawn));
 static bool Prepare() => pawn != null;

 static bool Prefix(Window window) => !Session.LockstepControllingClock || !Session.InSimulation || window.GetType() != menu
  || !(pawn!.GetValue(window) is Pawn p && UniversalTradeHubCallPatch.SentByOthers.Contains(p.thingIDNumber));
}
}
