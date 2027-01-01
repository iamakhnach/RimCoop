using System;
using RimCoop.Core;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace RimCoop {
/// <summary>
/// Drawing helpers for the mod's windows, in the game's own look: vanilla fonts, menu sections,
/// buttons and colours. Every text comes from Languages/*/Keyed/RimCoop.xml (key "RimCoop.&lt;name&gt;").
/// </summary>
internal static class CoopUi {
 internal static readonly Color Subtle = new Color(0.62f, 0.62f, 0.62f);
 internal static readonly Color Good = new Color(0.55f, 0.85f, 0.5f);
 internal static readonly Color Warn = new Color(0.95f, 0.8f, 0.35f);
 internal static readonly Color Bad = new Color(0.95f, 0.45f, 0.4f);
 internal static readonly Color Accent = new Color(0.85f, 0.75f, 0.55f);
 internal const float Gap = 10f, Row = 30f, ButtonHeight = 36f;

 internal static string T(string key) => ("RimCoop." + key).Translate();
 internal static string T(string key, NamedArgument a) => ("RimCoop." + key).Translate(a);
 internal static string T(string key, NamedArgument a, NamedArgument b) => ("RimCoop." + key).Translate(a, b);
 internal static string T(string key, NamedArgument a, NamedArgument b, NamedArgument c) => ("RimCoop." + key).Translate(a, b, c);
 internal static string T(string key, NamedArgument a, NamedArgument b, NamedArgument c, NamedArgument d) => ("RimCoop." + key).Translate(a, b, c, d);

 /// <summary>A window title in the medium font.</summary>
 internal static float Title(Rect r, string text, string? subtitle = null) {
  Text.Font = GameFont.Medium;
  Widgets.Label(new Rect(r.x, r.y, r.width, 34f), text);
  Text.Font = GameFont.Small;
  if (subtitle == null) return 40f;
  GUI.color = Subtle;
  Widgets.Label(new Rect(r.x, r.y + 34f, r.width, 24f), subtitle);
  GUI.color = Color.white;
  return 64f;
 }

 static readonly Color CardFill = new Color(1f, 1f, 1f, 0.035f), CardEdge = new Color(1f, 1f, 1f, 0.11f);
 internal const float CardPad = 12f, CardHead = 30f;

 /// <summary>A card: a faint panel with a thin frame.</summary>
 internal static void Panel(Rect r) {
  Widgets.DrawBoxSolid(r, CardFill);
  GUI.color = CardEdge;
  Widgets.DrawBox(r);
  GUI.color = Color.white;
 }

 /// <summary>A card with its title inside; returns the area under the title.</summary>
 internal static Rect Section(Rect r, string header) {
  Panel(r);
  CardTitle(r, header);
  return new Rect(r.x + CardPad, r.y + CardHead + 4f, r.width - 2f * CardPad, r.height - CardHead - 4f - CardPad);
 }

 /// <summary>The title line of a card whose top left corner is that of <paramref name="r"/>.</summary>
 internal static void CardTitle(Rect r, string header) {
  Text.Font = GameFont.Small;
  GUI.color = Accent;
  Widgets.Label(new Rect(r.x + CardPad, r.y + 6f, r.width - 2f * CardPad, 24f), header.Truncate(r.width - 2f * CardPad));
  GUI.color = CardEdge;
  Widgets.DrawLineHorizontal(r.x + CardPad, r.y + CardHead - 1f, r.width - 2f * CardPad);
  GUI.color = Color.white;
 }

 /// <summary>The window's main action: a warm filled button that is easy to find.</summary>
 internal static bool PrimaryButton(Rect r, string label, bool enabled = true) {
  bool over = enabled && Mouse.IsOver(r);
  Widgets.DrawBoxSolid(r, !enabled ? new Color(1f, 1f, 1f, 0.06f) : over ? new Color(0.68f, 0.51f, 0.24f) : new Color(0.55f, 0.40f, 0.18f));
  GUI.color = enabled ? new Color(0.93f, 0.80f, 0.52f, over ? 1f : 0.7f) : CardEdge;
  Widgets.DrawBox(r);
  GUI.color = enabled ? Color.white : Subtle;
  Text.Font = r.height < 34f ? GameFont.Small : GameFont.Medium;
  if (Text.CalcSize(label).x > r.width - 12f) Text.Font = GameFont.Small;
  Text.Anchor = TextAnchor.MiddleCenter;
  Widgets.Label(r, label);
  Text.Anchor = TextAnchor.UpperLeft;
  Text.Font = GameFont.Small;
  GUI.color = Color.white;
  if (!enabled) return false;
  MouseoverSounds.DoRegion(r);
  if (!Widgets.ButtonInvisible(r)) return false;
  Click();
  return true;
 }

 /// <summary>A plain button of the same shape as <see cref="PrimaryButton"/>, for the actions beside it.</summary>
 internal static bool SecondaryButton(Rect r, string label, bool enabled = true) {
  bool over = enabled && Mouse.IsOver(r);
  Widgets.DrawBoxSolid(r, over ? new Color(1f, 1f, 1f, 0.11f) : CardFill);
  GUI.color = over ? new Color(Accent.r, Accent.g, Accent.b, 0.8f) : CardEdge;
  Widgets.DrawBox(r);
  GUI.color = enabled ? Color.white : new Color(Subtle.r, Subtle.g, Subtle.b, 0.6f);
  Text.Anchor = TextAnchor.MiddleCenter;
  Widgets.Label(r, label);
  Text.Anchor = TextAnchor.UpperLeft;
  GUI.color = Color.white;
  if (!enabled) return false;
  MouseoverSounds.DoRegion(r);
  if (!Widgets.ButtonInvisible(r)) return false;
  Click();
  return true;
 }

 /// <summary>A button that ends something: red-tinted, so it is not pressed by habit.</summary>
 internal static bool DangerButton(Rect r, string label) {
  Widgets.DrawBoxSolid(r, new Color(Bad.r, Bad.g, Bad.b, Mouse.IsOver(r) ? 0.34f : 0.2f));
  var color = GUI.color;
  GUI.color = new Color(Bad.r, Bad.g, Bad.b, 0.8f);
  Widgets.DrawBox(r);
  GUI.color = color;
  var anchor = Text.Anchor;
  Text.Anchor = TextAnchor.MiddleCenter;
  Widgets.Label(r, label);
  Text.Anchor = anchor;
  MouseoverSounds.DoRegion(r);
  if (!Widgets.ButtonInvisible(r)) return false;
  Click();
  return true;
 }

 /// <summary>Equal-width tabs with the chosen one underlined; returns the index clicked, or -1.</summary>
 internal static int Tabs(Rect r, string[] labels, int chosen) {
  int clicked = -1;
  float w = r.width / labels.Length;
  Text.Anchor = TextAnchor.MiddleCenter;
  for (int i = 0; i < labels.Length; i++) {
   var tab = new Rect(r.x + w * i, r.y, w - (i == labels.Length - 1 ? 0f : 4f), r.height);
   bool on = i == chosen;
   Widgets.DrawBoxSolid(tab, on ? new Color(0.85f, 0.75f, 0.55f, 0.16f) : Mouse.IsOver(tab) ? new Color(1f, 1f, 1f, 0.07f) : CardFill);
   Widgets.DrawBoxSolid(new Rect(tab.x, tab.yMax - 3f, tab.width, 3f), on ? Accent : CardEdge);
   GUI.color = on ? Color.white : Subtle;
   Widgets.Label(tab, labels[i]);
   GUI.color = Color.white;
   MouseoverSounds.DoRegion(tab);
   if (Widgets.ButtonInvisible(tab) && !on) { clicked = i; Click(); }
  }
  Text.Anchor = TextAnchor.UpperLeft;
  return clicked;
 }

 /// <summary>Grey explanatory text; returns its height.</summary>
 internal static float Hint(Rect r, string text) {
  GUI.color = Subtle;
  float h = Text.CalcHeight(text, r.width);
  Widgets.Label(new Rect(r.x, r.y, r.width, h), text);
  GUI.color = Color.white;
  return h;
 }

 /// <summary>A label in a colour; returns its height.</summary>
 internal static float Colored(Rect r, string text, Color color) {
  GUI.color = color;
  float h = Text.CalcHeight(text, r.width);
  Widgets.Label(new Rect(r.x, r.y, r.width, h), text);
  GUI.color = Color.white;
  return h;
 }

 /// <summary>Big main-action button. Disabled buttons are drawn greyed out and do nothing.</summary>
 internal static bool BigButton(Rect r, string label, bool enabled = true) {
  if (!enabled) {
   GUI.color = new Color(1f, 1f, 1f, 0.45f);
   Widgets.ButtonText(r, label, true, true, false);
   GUI.color = Color.white;
   return false;
  }
  Text.Font = GameFont.Medium;
  bool clicked = Widgets.ButtonText(r, label);
  Text.Font = GameFont.Small;
  return clicked;
 }

 /// <summary>Copy-to-clipboard icon button (vanilla copy icon).</summary>
 internal static void CopyButton(Rect r, string text) {
  TooltipHandler.TipRegion(r, T("CopyTip"));
  if (!Widgets.ButtonImage(r, TexButton.Copy)) return;
  GUIUtility.systemCopyBuffer = text;
  Rand.PushState();
  try { Messages.Message(T("Copied", text.Replace('\n', ' ')), MessageTypeDefOf.SilentInput, false); } finally { Rand.PopState(); }
 }

 /// <summary>Label, value and a copy button on one row.</summary>
 internal static void CopyRow(Rect r, string label, string value, bool big = false) {
  GUI.color = Subtle;
  Widgets.Label(new Rect(r.x, r.y + (big ? 6f : 3f), 130f, 24f), label);
  GUI.color = Color.white;
  if (big) Text.Font = GameFont.Medium;
  Widgets.Label(new Rect(r.x + 132f, r.y, r.width - 132f - 30f, big ? 34f : 26f), value);
  Text.Font = GameFont.Small;
  CopyButton(new Rect(r.xMax - 24f, r.y + (big ? 6f : 2f), 22f, 22f), value);
 }

 internal static bool ShowLink(RosterEntry player) => !Session.Hosting || !player.Host;

 internal static string LinkRate(LinkStats link) =>
  T("Net.Rate", (link.SendBytesPerSecond / 1024d).ToString("0.0"), (link.ReceiveBytesPerSecond / 1024d).ToString("0.0"));

 internal static string LinkDetails(LinkStats link, string? tickDetails) {
  string Ms(int value) => value > 0 ? T("PingMs", value) : "—";
  int completed = link.ProbesAnswered + link.ProbesTimedOut;
  string timeouts = completed == 0 ? "—" : (100d * link.ProbesTimedOut / completed).ToString("0.#") + "% (" + link.ProbesTimedOut + "/" + completed + ")";
  string jitter = link.ProbesAnswered > 1 ? T("PingMs", link.JitterMs) : "—";
  return T("Net.Rtt", Ms(link.PingMs)) + "\n" + T("Net.Jitter", jitter) + "\n"
   + (tickDetails == null ? "" : T("Net.StepAck", Ms(link.StepAckMs)) + "\n" + tickDetails + "\n")
   + LinkRate(link) + "\n"
   + T("Net.Queue", link.OutgoingFrames, link.IncomingFrames) + "\n"
   + T("Net.Timeouts", timeouts) + "\n" + T("Net.LossUnavailable");
 }

 /// <summary>A player row: name, role and what they are doing.</summary>
 internal static void PlayerRow(Rect r, RosterEntry p, bool alt) {
  if (alt) Widgets.DrawLightHighlight(r);
  string name = p.Name + (p.You ? " " + T("You") : "");
  Widgets.Label(new Rect(r.x + 6f, r.y + 3f, r.width * 0.48f, 24f), name.Truncate(r.width * 0.48f));
  string role = p.Host ? T("RoleHost") : T("RoleGuest");
  if (ShowLink(p) && p.PingMs > 0) role += " · " + T("PingMs", p.PingMs);
  var (state, color) = p.State switch {
   RosterState.Playing => (T("StatePlaying"), Good),
   RosterState.Loading => (T("StateLoading"), Warn),
   RosterState.InLobby => (T("StateInLobby"), Good),
   _ => (T("StateConnecting"), Warn),
  };
  GUI.color = Subtle;
  if (p.PingMs >= 300) GUI.color = Warn;
  Widgets.Label(new Rect(r.x + r.width * 0.5f, r.y + 3f, r.width * 0.26f, 24f), role.Truncate(r.width * 0.26f));
  if (!p.Host && p.PingMs > 0) TooltipHandler.TipRegion(new Rect(r.x + r.width * 0.5f, r.y, r.width * 0.26f, r.height), T("PingTip", p.PingMs));
  GUI.color = color;
  Text.Anchor = TextAnchor.UpperRight;
  Widgets.Label(new Rect(r.x + r.width * 0.7f, r.y + 3f, r.width * 0.3f - 6f, 24f), state);
  Text.Anchor = TextAnchor.UpperLeft;
  GUI.color = Color.white;
 }

 /// <summary>A coloured dot and a status phrase.</summary>
 internal static void Status(Rect r, string text, Color color) {
  var dot = new Rect(r.x, r.y + 7f, 10f, 10f);
  GUI.color = color;
  GUI.DrawTexture(dot, BaseContent.WhiteTex);
  Widgets.Label(new Rect(r.x + 16f, r.y, r.width - 16f, 24f), text.Truncate(r.width - 16f));
  GUI.color = Color.white;
 }

 /// <summary>The session's stage as a phrase and a colour for the player.</summary>
 internal static (string text, Color color) StageText() {
  switch (Session.CurrentStage) {
   case Session.Stage.Connecting: return (T("StageConnecting"), Warn);
   case Session.Stage.Retrying: return (T("StageRetrying"), Bad);
   case Session.Stage.Lobby: return (Session.Hosting ? T("StageLobbyHost") : T("StageLobbyGuest"), Good);
   case Session.Stage.Loading: return (T("StageLoading"), Warn);
   case Session.Stage.Playing:
    if (Session.ClockFaulted) return (T("Lockstep.Faulted"), Bad);
    if (Session.PauseTitle.Length > 0) return (T("StageHeld", Session.PauseTitle), Warn);
    if (Session.SyncWarning.Length > 0) return (T("StageResync"), Warn);
    if (Session.ClockStatus.Length > 0) return (T("Lockstep." + Session.ClockStatus), Warn);
    return (Session.Hosting ? T("StageHosting") : T("StagePlaying"), Good);
   default: return (T("StageOffline"), Subtle);
  }
 }

 internal static void Click() => SoundDefOf.Click.PlayOneShotOnCamera();
}
}
