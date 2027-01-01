using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// The trade window is shared by every player. The game opens it inside the shared simulation, so
/// every peer already has the same trade session; now every player sees the window (before, only the
/// player who sent the negotiator did).
///
/// Anyone can change how many of each thing goes which way, the reset button and gift mode: a change
/// is applied locally at once and sent as a TradeCounts command with absolute counts, applied by every
/// peer in command order. A player's own command that arrives after a newer local change of the same
/// row is skipped, so dragging a slider does not jump back. Counts are only interface state: they do
/// not change the game until the deal is accepted.
///
/// Only the owner (the player who sent the negotiator, or who chose "trade" in a dialog) accepts the
/// deal: their accept sends the whole deal (TradeSync), the others' accept button is refused with a
/// message. When the owner accepts or closes the window, it closes for everyone at the same tick, and
/// the trader's parting quest (Odyssey, TradeUtility.ReceiveQuestFromTrader) is made there once, inside
/// the shared simulation, instead of on the closing player's game only. Others may close their own
/// window at any time; that only hides it for them.
/// </summary>
internal static class SharedTrade {
 sealed class Info { public string Trader = ""; public int Negotiator; public string OwnerScope = ""; public bool Owner; }
 static Info? current;

 // ---- who owns the trade ----

 /// <summary>A trade window opened inside the shared simulation (on every peer at the same tick).</summary>
 /// <summary>This player's trade window of the shared trade (reopened from the decisions panel after closing it).</summary>
 internal static Dialog_Trade? Window;

 internal static void Opened(string? commandScope, Dialog_Trade? window = null) {
  Window = window;
  var negotiator = TradeSession.playerNegotiator;
  var trader = TradeSession.trader;
  string? address = trader == null ? null : TradeSync.TraderAddress(trader);
  pending.Clear(); lastSent.Clear(); giftPending = null;
  if (address == null || negotiator == null) { current = null; return; }
  string scope = commandScope ?? Session.CommanderScope(negotiator);
  current = new Info { Trader = address, Negotiator = negotiator.thingIDNumber, OwnerScope = scope, Owner = Session.IsLocalScope(scope) };
 }

 /// <summary>The owner left the session: the deal passes to the host.</summary>
 internal static void OwnerLeft(string scope) {
  if (current == null || current.OwnerScope != scope) return;
  current.OwnerScope = Session.HostScopeId;
  current.Owner = Session.IsLocalScope(Session.HostScopeId);
 }

 /// <summary>The trade session open on this game is the shared one.</summary>
 internal static bool IsShared => current != null && TradeSession.Active && TradeSession.trader != null && TradeSync.TraderAddress(TradeSession.trader) == current.Trader;

 /// <summary>This player may accept the open deal (always true outside a shared trade).</summary>
 internal static bool LocalOwns => !IsShared || current!.Owner;

 internal static string OwnerName => current == null ? "" : Decisions.NameOf(current.OwnerScope, CoopUi.T(Session.IsHostScope(current.OwnerScope) ? "TradeHostName" : "AnotherPlayer"));

 // ---- changes made in this player's window ----

 sealed class RefEq : IEqualityComparer<Tradeable> { public bool Equals(Tradeable a, Tradeable b) => ReferenceEquals(a, b); public int GetHashCode(Tradeable t) => RuntimeHelpers.GetHashCode(t); }
 internal sealed class Snapshot { public Dictionary<Tradeable, int> Counts = null!; public bool Gift; }

 static readonly Dictionary<string, int> pending = new Dictionary<string, int>(StringComparer.Ordinal);
 static readonly Dictionary<string, int> lastSent = new Dictionary<string, int>(StringComparer.Ordinal);
 static bool? giftPending;
 static int seq;
 static float lastSend = -10f;
 const float Throttle = 0.15f;

 internal static Snapshot? Before() {
  if (!EditWatch.Active || !IsShared || TradeSession.deal == null) return null;
  var s = new Snapshot { Counts = new Dictionary<Tradeable, int>(new RefEq()), Gift = TradeSession.giftMode };
  foreach (var t in TradeSession.deal.AllTradeables) if (!t.IsCurrency) s.Counts[t] = t.CountToTransfer;
  return s;
 }

 internal static void After(Snapshot? s) {
  if (s == null || !IsShared || TradeSession.deal == null) return;
  // The reset button and gift mode make new rows: a row that is gone counts as set to zero.
  var seen = new HashSet<Tradeable>(new RefEq());
  foreach (var t in TradeSession.deal.AllTradeables) {
   if (t.IsCurrency) continue;
   seen.Add(t);
   int count = t.CountToTransfer;
   if (s.Counts.TryGetValue(t, out int old) ? old != count : count != 0) Queue(t, count);
  }
  foreach (var e in s.Counts) if (e.Value != 0 && !seen.Contains(e.Key)) Queue(e.Key, 0);
  if (TradeSession.giftMode != s.Gift) giftPending = TradeSession.giftMode;
 }

 static void Queue(Tradeable t, int count) {
  string key = TradeSync.KeyOf(t);
  if (key.Length > 0) pending[key] = count;
 }

 /// <summary>Called once per frame outside the simulation: sends the latest counts, at most every 0.15 s.</summary>
 internal static void Flush() {
  if (pending.Count == 0 && giftPending == null) return;
  if (current == null || !Session.LockstepInputActive) { pending.Clear(); giftPending = null; return; }
  float now = Time.realtimeSinceStartup;
  if (now - lastSend < Throttle) return;
  lastSend = now;
  seq++;
  string gift = giftPending == null ? "" : giftPending.Value ? "gift1" : "gift0";
  var parts = new List<string>();
  int length = 0;
  foreach (var e in pending) {
   lastSent[e.Key] = seq;
   string part = e.Key + "=" + e.Value;
   if (parts.Count > 0 && length + part.Length > 7000) { Send(gift, parts); gift = ""; parts = new List<string>(); length = 0; }
   parts.Add(part); length += part.Length + 1;
  }
  if (parts.Count > 0 || gift.Length > 0) Send(gift, parts);
  pending.Clear(); giftPending = null;
 }

 static void Send(string gift, List<string> parts) {
  string map = (Find.CurrentMap ?? Find.AnyPlayerHomeMap)?.uniqueID.ToString() ?? "";
  Session.SubmitLockstep(ActionKind.Dialog, current!.Negotiator, value: (int)DialogSync.Op.TradeCounts, def: current.Trader, stuff: gift, target: seq, mapId: map, option: string.Join(";", parts));
 }

 // ---- commands (inside the shared simulation) ----

 static readonly MethodInfo? cacheTradeables = AccessTools.Method(typeof(Dialog_Trade), "CacheTradeables");
 static readonly MethodInfo? countsChanged = AccessTools.Method(typeof(Dialog_Trade), "CountToTransferChanged");

 static void Refresh(bool rows) {
  foreach (var w in Find.WindowStack.Windows.OfType<Dialog_Trade>().ToList()) {
   try {
    if (rows) cacheTradeables?.Invoke(w, null);
    countsChanged?.Invoke(w, null);
   } catch (Exception e) { Log.Warning("[RimCoop] Could not refresh the trade window: " + e.Message); }
  }
 }

 internal static string? ApplyCounts(Intent c) {
  // Nobody here is in that trade (the window was closed, or another trade is open): nothing to do.
  if (current == null || current.Trader != c.Def || !IsShared) return null;
  var deal = TradeSession.deal;
  bool own = Session.IsLocalScope(c.Scope);
  bool rows = false;
  if (c.Stuff == "gift1" || c.Stuff == "gift0") {
   bool gift = c.Stuff == "gift1";
   if (TradeSession.giftMode != gift) { TradeSession.giftMode = gift; deal.Reset(); rows = true; }
  }
  var byKey = deal.AllTradeables.Where(t => !t.IsCurrency).GroupBy(TradeSync.KeyOf).Where(g => g.Key.Length > 0).ToDictionary(g => g.Key, g => g.First());
  foreach (var entry in (c.Option ?? "").Split(';')) {
   int eq = entry.IndexOf('=');
   if (eq <= 0 || !int.TryParse(entry.Substring(eq + 1), out int count)) continue;
   string key = entry.Substring(0, eq);
   // This player has changed the row again since: their newer value is on its way.
   if (own && lastSent.TryGetValue(key, out int sent) && sent > c.Target) continue;
   if (byKey.TryGetValue(key, out var t) && t.CountToTransfer != count && t.CanAdjustTo(count).Accepted) t.AdjustTo(count);
  }
  deal.UpdateCurrencyCount();
  Refresh(rows);
  return null;
 }

 /// <summary>Set while windows are closed by a shared command (their own close must not send anything).</summary>
 static bool closing;
 /// <summary>The owner just sent the deal: the window closing right after is part of the accept.</summary>
 internal static bool JustAccepted;
 /// <summary>While a trade window closes in co-op: the parting quest is made by the shared command instead.</summary>
 internal static int SuppressQuest;

 /// <summary>The owner accepted or closed the deal: every peer closes its window and the trader's parting quest is made once.</summary>
 internal static void ApplyClose(string traderAddress, int negotiatorId) {
  var trader = TradeSync.ResolveTrader(traderAddress);
  if (trader is Pawn traderPawn && EditAddress.FindThing(negotiatorId) is Pawn negotiator) {
   try { TradeUtility.ReceiveQuestFromTrader(traderPawn, negotiator); }
   catch (Exception e) { Log.Warning("[RimCoop] Trader quest failed: " + e.Message); }
  }
  closing = true;
  try {
   foreach (var w in Find.WindowStack.Windows.OfType<Dialog_Trade>().ToList())
    if (TradeSession.trader == null || TradeSync.TraderAddress(TradeSession.trader) == traderAddress) w.Close(false);
  } finally { closing = false; }
  if (current?.Trader == traderAddress) current = null;
  pending.Clear(); giftPending = null;
 }

 /// <summary>Dialog_Trade.Close in co-op: the owner's cancel closes the trade for everyone.</summary>
 internal static void OnClose() {
  bool accepted = JustAccepted;
  JustAccepted = false;
  if (closing || accepted || !Session.LockstepInputActive || Session.InSimulation) return;
  var trader = TradeSession.trader;
  var negotiator = TradeSession.playerNegotiator;
  string? address = trader == null ? null : TradeSync.TraderAddress(trader);
  if (address == null || negotiator == null || !LocalOwns) return;
  Flush();
  string map = (negotiator.MapHeld ?? Find.CurrentMap ?? Find.AnyPlayerHomeMap)?.uniqueID.ToString() ?? "";
  Session.SubmitLockstep(ActionKind.Dialog, negotiator.thingIDNumber, value: (int)DialogSync.Op.TradeClose, def: address, mapId: map);
 }

 // ---- the window ----

 internal const float BannerHeight = 28f;

 internal static void DrawBanner(Rect rect) {
  if (!IsShared) return;
  string text = current!.Owner ? CoopUi.T("TradeSharedOwner") : CoopUi.T("TradeSharedViewer", OwnerName);
  var old = GUI.color;
  GUI.color = new Color(1f, 1f, 1f, 0.08f);
  GUI.DrawTexture(rect, BaseContent.WhiteTex);
  GUI.color = current.Owner ? new Color(0.75f, 0.9f, 1f) : new Color(1f, 0.85f, 0.55f);
  var font = Text.Font; var anchor = Text.Anchor;
  Text.Font = GameFont.Small; Text.Anchor = TextAnchor.MiddleCenter;
  Widgets.Label(rect, text);
  Text.Font = font; Text.Anchor = anchor; GUI.color = old;
 }
}

// ---- patches ----------------------------------------------------------------------------

[HarmonyPatch(typeof(Dialog_Trade), nameof(Dialog_Trade.DoWindowContents))]
static class SharedTradeWindowPatch {
 static void Prefix(ref Rect inRect, out (bool grouped, SharedTrade.Snapshot? counts) __state) {
  __state = default;
  if (!Session.LockstepControllingClock) return;
  // The window is made taller (SharedTradeSizePatch); the banner takes the top strip.
  SharedTrade.DrawBanner(new Rect(inRect.x, inRect.y, inRect.width, SharedTrade.BannerHeight - 4f));
  // The rest is a group of its own that starts at zero: the game and Trade UI Revised place the bottom rows
  // by the height alone, which with a moved top drew them over the list.
  Widgets.BeginGroup(new Rect(inRect.x, inRect.y + SharedTrade.BannerHeight, inRect.width, inRect.height - SharedTrade.BannerHeight));
  inRect = new Rect(0f, 0f, inRect.width, inRect.height - SharedTrade.BannerHeight);
  __state = (true, SharedTrade.Before());
 }
 static void Finalizer((bool grouped, SharedTrade.Snapshot? counts) __state) {
  if (__state.grouped) Widgets.EndGroup();
  SharedTrade.After(__state.counts);
 }
}

[HarmonyPatch(typeof(Dialog_Trade), nameof(Dialog_Trade.InitialSize), MethodType.Getter)]
static class SharedTradeSizePatch {
 static void Postfix(ref Vector2 __result) { if (Session.LockstepControllingClock) __result.y += SharedTrade.BannerHeight; }
}

[HarmonyPatch(typeof(Dialog_Trade), nameof(Dialog_Trade.Close))]
static class SharedTradeClosePatch {
 static void Prefix(out bool __state) {
  __state = Session.LockstepControllingClock;
  if (!__state) return;
  SharedTrade.SuppressQuest++;
  SharedTrade.OnClose();
 }
 static void Finalizer(bool __state) { if (__state) SharedTrade.SuppressQuest--; }
}

/// <summary>The parting quest of a trader is made by the shared close command, not by a player's window.</summary>
[HarmonyPatch(typeof(TradeUtility), nameof(TradeUtility.ReceiveQuestFromTrader))]
static class SharedTradeQuestPatch {
 static bool Prefix() => SharedTrade.SuppressQuest == 0;
}
}
