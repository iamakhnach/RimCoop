using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Verse;
using static RimCoop.CoopUi;

namespace RimCoop {
/// <summary>
/// RimCoop's own screen for every long event of the game (generating the planet or the map, loading and saving,
/// starting up, placing objects): the game's centre box, its tip box and the list of mods are not drawn, this panel is.
/// It is drawn from <see cref="LoadingBackgroundPatch"/> in place of <c>LongEventHandler.LongEventsOnGUI</c>, so it is
/// also what the host sees. Only on this player's screen: nothing here is sent to anyone. With the setting off the game's own
/// boxes are drawn.
///
/// Everything it reads is the game's own: the event's text, the share of the level being loaded and the tip lines. The
/// one thing the game's drawing does besides drawing is to tell the event that it has been shown (it waits for that before
/// it starts working), so <see cref="Draw"/> does it too.
/// </summary>
internal static class LoadingPanel {
 static readonly Type? queued = AccessTools.Inner(typeof(LongEventHandler), "QueuedLongEvent");
 static readonly FieldInfo? currentEvent = AccessTools.Field(typeof(LongEventHandler), "currentEvent");
 static readonly FieldInfo? levelLoadOp = AccessTools.Field(typeof(LongEventHandler), "levelLoadOp");
 static readonly FieldInfo? textLock = AccessTools.Field(typeof(LongEventHandler), "CurrentEventTextLock");
 static readonly FieldInfo? eventText = queued == null ? null : AccessTools.Field(queued, "eventText");
 static readonly FieldInfo? eventKey = queued == null ? null : AccessTools.Field(queued, "eventTextKey");
 static readonly FieldInfo? forceHideUI = queued == null ? null : AccessTools.Field(queued, "forceHideUI");
 static readonly FieldInfo? alreadyDisplayed = queued == null ? null : AccessTools.Field(queued, "alreadyDisplayed");
 static readonly FieldInfo? showExtra = queued == null ? null : AccessTools.Field(queued, "showExtraUIInfo");
 static readonly PropertyInfo? standardWindow = queued == null ? null : AccessTools.Property(queued, "UseStandardWindow");
 static readonly PropertyInfo? animatedDots = queued == null ? null : AccessTools.Property(queued, "UseAnimatedDots");

 /// <summary>False when the game's drawing has changed so much that this one cannot read it: the game's boxes stay.</summary>
 internal static bool Usable => currentEvent != null && eventText != null && forceHideUI != null && alreadyDisplayed != null;

 /// <summary>
 /// The game has finished starting (RimCoop's patches are applied in StaticConstructorOnStartup, the last step of loading). During the
 /// start the game's own loading screen stays: switching to this panel half way made the background picture jump, and drawing it
 /// before the language was loaded collided with the loading thread on a long mod list (the game dropped every mod but the base one
 /// and started again; VE Medical, Plants, Pirates and others, 12.12.2026).
 /// </summary>
 internal static bool StartupDone;

 internal static bool HasEvent => currentEvent?.GetValue(null) != null;

 /// <summary>Whether the event asks for no screen at all.</summary>
 internal static bool Hidden => currentEvent?.GetValue(null) is { } ev && forceHideUI?.GetValue(ev) is true;

 const float Pad = 26f, HeaderH = 124f;

 static readonly List<string> tips = new List<string>();
 static int tipIndex;
 static float tipSince = -100f;
 static string lastKey = "";
 static float keySince;

 /// <summary>Draws the panel for the game's current long event. Call it only while an event is on and not hidden.</summary>
 internal static void Draw() {
  var ev = currentEvent?.GetValue(null);
  if (ev == null) return;
  bool repaint = Event.current.type == EventType.Repaint;
  if (repaint) alreadyDisplayed!.SetValue(ev, true);

  // The guest's own "please wait" (LoadingScreen) covers the screen with the join's steps: it stays the only thing drawn.
  if (LoadingScreen.WindowShown) return;

  string text = "";
  object? gate = textLock?.GetValue(null);
  if (gate != null) lock (gate) text = eventText!.GetValue(ev) as string ?? "";
  else text = eventText!.GetValue(ev) as string ?? "";
  string key = eventKey?.GetValue(ev) as string ?? "";
  if (key != lastKey) { lastKey = key; keySince = Time.realtimeSinceStartup; }
  bool dots = animatedDots?.GetValue(ev) is not false;
  bool overGame = standardWindow?.GetValue(ev) is true && Find.UIRoot != null && Find.WindowStack != null;
  bool loaded = PlayDataLoader.Loaded;

  var screen = new Rect(0f, 0f, UI.screenWidth, UI.screenHeight);
  if (overGame) Widgets.DrawBoxSolid(screen, new Color(0.02f, 0.02f, 0.03f, 0.72f));
  else LoadingBackgroundPatch.DrawBackground();

  // The share of the level being loaded, when there is one (the game's "Loading assets 40%").
  float? share = null;
  if (levelLoadOp?.GetValue(null) is AsyncOperation op) {
   share = op.isDone ? 1f : op.progress;
   text = "LoadingAssets".Translate() + " " + share.Value.ToStringPercent();
   dots = false;
  }

  string tip = loaded ? CurrentTip() : "";
  if (title0(text).Length == 0) text = loaded ? T("Loading.Generic") : "…";
  float width = Mathf.Min(860f, screen.width - 60f), inner = width - 2f * Pad;
  // The mods the game runs with, as chips inside the same card (the game's own list is not drawn).
  bool mods = !overGame && Current.Game != null && showExtra?.GetValue(ev) is true;
  Text.Font = GameFont.Small;
  float tipH = tip.Length > 0 ? Text.CalcHeight(tip, inner - 34f) + 44f : 0f;
  float fixedH = HeaderH + 22f + 38f + (tipH > 0f ? 14f + tipH : 0f) + 22f;
  int maxRows = Mathf.Max(1, (int)((screen.height - 60f - fixedH - 70f) / 30f));
  var chips = new List<(Rect, string, bool)>();
  float chipsBlock = 0f, chipsH0 = 0f; int count0 = 0;
  if (mods) { chips = Chips(inner, maxRows, out chipsH0, out count0); chipsBlock = 20f + 28f + chipsH0; }
  float height = fixedH + chipsBlock;
  var panel = new Rect((screen.width - width) / 2f, (screen.height - height) / 2f, width, height).Rounded();
  Widgets.DrawBoxSolid(panel, new Color(0.07f, 0.07f, 0.085f, 0.96f));
  var head = new Rect(panel.x, panel.y, panel.width, HeaderH);
  Widgets.DrawBoxSolid(head, new Color(Accent.r, Accent.g, Accent.b, 0.10f));
  Widgets.DrawBoxSolid(new Rect(head.x, head.yMax - 2f, head.width, 2f), Accent);
  CoopUi.Panel(panel);
  LoadingMascot.Draw(new Rect(head.x + 16f, head.y + 8f, 170f, HeaderH - 16f), SceneFor(key));

  float x = head.x + 204f, w = head.xMax - Pad - x;
  string title = text.TrimEnd('.', '…', ' ');
  if (dots) title += new string('.', (int)(Time.realtimeSinceStartup * 2f) % 4);
  var anchor = Text.Anchor; var font = Text.Font; var color = GUI.color;
  Text.Anchor = TextAnchor.LowerLeft;
  Text.Font = GameFont.Medium;
  Widgets.Label(new Rect(x, head.y + 14f, w, 56f), title);
  Text.Anchor = TextAnchor.UpperLeft;
  Text.Font = GameFont.Small; GUI.color = Accent;
  Widgets.Label(new Rect(x, head.y + 76f, w, 24f), (loaded ? T("Loading.Brand") : "RimCoop").Truncate(w));
  GUI.color = Color.white;

  float y = head.yMax + 22f;
  var bar = new Rect(panel.x + Pad, y, inner, 10f);
  Widgets.DrawBoxSolid(bar, new Color(1f, 1f, 1f, 0.07f));
  if (share.HasValue) Widgets.DrawBoxSolid(new Rect(bar.x, bar.y, bar.width * Mathf.Clamp01(share.Value), bar.height), new Color(0.42f, 0.68f, 0.36f));
  else {
   float t = Time.realtimeSinceStartup * 0.5f % 1.3f - 0.3f;
   var seg = new Rect(bar.x + bar.width * Mathf.Clamp01(t), bar.y, 0f, bar.height);
   seg.xMax = bar.x + bar.width * Mathf.Clamp01(t + 0.3f);
   if (seg.width > 0f) Widgets.DrawBoxSolid(seg, new Color(Accent.r, Accent.g, Accent.b, 0.8f));
  }
  y = bar.yMax + 4f;
  Text.Font = GameFont.Tiny; GUI.color = Subtle; Text.Anchor = TextAnchor.UpperRight;
  float elapsed = Time.realtimeSinceStartup - keySince;
  if (elapsed >= 3f) Widgets.Label(new Rect(bar.x, y, bar.width, 18f), Session.FormatDuration(elapsed));
  y += 24f;

  if (tipH > 0f) {
   var box = new Rect(panel.x + Pad, y + 14f, inner, tipH);
   Widgets.DrawBoxSolid(box, new Color(1f, 1f, 1f, 0.035f));
   Widgets.DrawBoxSolid(new Rect(box.x, box.y, 3f, box.height), Accent);
   Text.Font = GameFont.Tiny; GUI.color = Accent; Text.Anchor = TextAnchor.UpperLeft;
   Widgets.Label(new Rect(box.x + 18f, box.y + 8f, box.width - 34f, 18f), T("Loading.Tip").ToUpperInvariant());
   Text.Font = GameFont.Small; GUI.color = new Color(0.92f, 0.92f, 0.92f);
   Widgets.Label(new Rect(box.x + 18f, box.y + 28f, box.width - 34f, box.height - 32f), tip);
   y = box.yMax;
  }
  if (mods) {
   y += 20f;
   Widgets.DrawBoxSolid(new Rect(panel.x + Pad, y, inner, 1f), new Color(1f, 1f, 1f, 0.10f));
   Text.Font = GameFont.Tiny; GUI.color = Subtle; Text.Anchor = TextAnchor.UpperLeft;
   Widgets.Label(new Rect(panel.x + Pad, y + 8f, inner, 18f), T("Loading.Mods", count0.ToString()).ToUpperInvariant());
   float cy = y + 30f;
   foreach (var (r, name, official) in chips) {
    var chip = new Rect(panel.x + Pad + r.x, cy + r.y, r.width, r.height);
    Widgets.DrawBoxSolid(chip, official ? new Color(Accent.r, Accent.g, Accent.b, 0.16f) : new Color(1f, 1f, 1f, 0.06f));
    GUI.color = official ? new Color(Accent.r, Accent.g, Accent.b, 0.45f) : new Color(1f, 1f, 1f, 0.12f);
    Widgets.DrawBox(chip);
    GUI.color = official ? new Color(1f, 0.95f, 0.85f) : new Color(0.88f, 0.88f, 0.88f);
    Text.Anchor = TextAnchor.MiddleCenter;
    Widgets.Label(chip, name.Truncate(chip.width - 8f));
   }
  }
  Text.Anchor = anchor; Text.Font = font; GUI.color = color;
  TooltipHandler.DoTooltipGUI();
 }

 static string title0(string s) => s.TrimEnd('.', '…', ' ');

 /// <summary>The running mods as chips in rows of the given width: the game's own content first. Beyond the rows that fit,
 /// the rest is one "+N" chip.</summary>
 static List<(Rect, string, bool)> Chips(float width, int maxRows, out float height, out int total) {
  var result = new List<(Rect, string, bool)>();
  var all = LoadedModManager.RunningModsListForReading.OrderByDescending(m => m.IsOfficialMod).ToList();
  total = all.Count;
  var font = Text.Font; Text.Font = GameFont.Tiny;
  float x = 0f; int row = 0, hidden = 0;
  foreach (var m in all) {
   string name = m.Name ?? m.PackageId;
   float w = Mathf.Min(Text.CalcSize(name).x + 24f, width);
   if (x + w > width && x > 0f) { x = 0f; row++; }
   if (row >= maxRows) { hidden++; continue; }
   result.Add((new Rect(x, row * 30f, w, 24f), name, m.IsOfficialMod));
   x += w + 6f;
  }
  if (hidden > 0 && result.Count > 0) {
   var last = result[result.Count - 1];
   result[result.Count - 1] = (new Rect(last.Item1.x, last.Item1.y, Mathf.Max(44f, Mathf.Min(last.Item1.width, 60f)), 24f), "+" + (hidden + 1), false);
  }
  Text.Font = font;
  height = (result.Count == 0 ? 0f : result.Max(c => c.Item1.yMax));
  return result;
 }

 static LoadingMascot.Scene SceneFor(string key) => key switch {
  "GeneratingWorld" => LoadingMascot.Scene.World,
  "GeneratingMap" or "GeneratingMapForNewEncounter" => LoadingMascot.Scene.Map,
  "LoadingLongEvent" => LoadingMascot.Scene.Restore,
  "SavingLongEvent" => LoadingMascot.Scene.Save,
  _ => LoadingMascot.Scene.Signal,
 };

 /// <summary>A line of the game's own tips, changed every ten seconds. Its own order and its own random numbers: the game's
 /// random generator is not touched.</summary>
 static string CurrentTip() {
  try {
   if (tips.Count == 0) {
    var all = DefDatabase<TipSetDef>.AllDefsListForReading.SelectMany(d => d.tips).Where(s => !string.IsNullOrEmpty(s)).ToList();
    if (all.Count == 0) return "";
    var rng = new System.Random(Environment.TickCount);
    tips.AddRange(all.OrderBy(_ => rng.Next()));
    tipIndex = 0; tipSince = Time.realtimeSinceStartup;
   }
   if (Time.realtimeSinceStartup - tipSince > 10f) { tipIndex = (tipIndex + 1) % tips.Count; tipSince = Time.realtimeSinceStartup; }
   return tips[tipIndex % tips.Count];
  } catch { return ""; }
 }
}
}
