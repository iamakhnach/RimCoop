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

 static readonly FieldInfo? languageLoaded = AccessTools.Field(typeof(LoadedLanguage), "dataIsLoaded");

 /// <summary>
 /// The active language has its texts. The game loads them on its loading thread while this panel draws on the main one; translating
 /// before that logs "No active language" errors, and with a long mod list that drawing collided with the thread's own work
 /// ("Operations that change non-concurrent collections ... language data"): the game dropped every mod but the base one and started
 /// again (VE Medical, Plants, Pirates and other mods with many textures, 12.12.2026). Until then the game's own boxes are drawn.
 /// </summary>
 internal static bool LanguageReady => LanguageDatabase.activeLanguage is { } language && (languageLoaded == null || languageLoaded.GetValue(language) is true);

 internal static bool HasEvent => currentEvent?.GetValue(null) != null;

 /// <summary>Whether the event asks for no screen at all.</summary>
 internal static bool Hidden => currentEvent?.GetValue(null) is { } ev && forceHideUI?.GetValue(ev) is true;

 const float Pad = 26f, HeaderH = 110f, TipH = 92f;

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
  float width = Mathf.Min(760f, screen.width - 60f);
  float height = HeaderH + 28f + (tip.Length > 0 ? TipH + 18f : 0f) + 52f;
  // The list of mods under the panel, as the game puts it: only where the game shows it too.
  bool mods = !overGame && Current.Game != null && showExtra?.GetValue(ev) is true;
  Vector2 modSize = mods ? ModSummaryWindow.GetEffectiveSize() : Vector2.zero;
  float total = height + (mods ? 17f + modSize.y : 0f);
  var panel = new Rect((screen.width - width) / 2f, (screen.height - total) / 2f, width, height).Rounded();
  Widgets.DrawBoxSolid(panel, new Color(0.075f, 0.075f, 0.09f, 0.97f));
  var head = new Rect(panel.x, panel.y, panel.width, HeaderH);
  Widgets.DrawBoxSolid(head, new Color(Accent.r, Accent.g, Accent.b, 0.09f));
  Widgets.DrawBoxSolid(new Rect(head.x, head.yMax - 2f, head.width, 2f), Accent);
  CoopUi.Panel(panel);
  LoadingMascot.Draw(new Rect(head.x + 14f, head.y + 10f, 140f, HeaderH - 22f), SceneFor(key));

  float x = head.x + 170f, w = head.xMax - Pad - x;
  string title = text.TrimEnd('.', '…', ' ');
  if (dots) title += new string('.', (int)(Time.realtimeSinceStartup * 2f) % 4);
  var anchor = Text.Anchor; var font = Text.Font; var color = GUI.color;
  Text.Anchor = TextAnchor.UpperLeft;
  Text.Font = GameFont.Medium;
  float th = Text.CalcHeight(title, w);
  Widgets.Label(new Rect(x, head.y + (HeaderH - 24f - Mathf.Min(th, 70f)) / 2f, w, Mathf.Min(th, 70f)), title);
  Text.Font = GameFont.Small; GUI.color = Subtle;
  Widgets.Label(new Rect(x, head.yMax - 38f, w, 24f), (loaded ? T("Loading.Brand") : "RimCoop").Truncate(w));
  GUI.color = Color.white;

  float y = head.yMax + 22f;
  var bar = new Rect(panel.x + Pad, y, panel.width - 2f * Pad, 12f);
  Widgets.DrawBoxSolid(bar, new Color(1f, 1f, 1f, 0.07f));
  if (share.HasValue) Widgets.DrawBoxSolid(new Rect(bar.x, bar.y, bar.width * Mathf.Clamp01(share.Value), bar.height), new Color(0.42f, 0.68f, 0.36f));
  else {
   float t = Time.realtimeSinceStartup * 0.5f % 1.3f - 0.3f;
   var seg = new Rect(bar.x + bar.width * Mathf.Clamp01(t), bar.y, 0f, bar.height);
   seg.xMax = bar.x + bar.width * Mathf.Clamp01(t + 0.3f);
   if (seg.width > 0f) Widgets.DrawBoxSolid(seg, new Color(Accent.r, Accent.g, Accent.b, 0.7f));
  }
  y = bar.yMax + 6f;
  Text.Font = GameFont.Tiny; GUI.color = Subtle; Text.Anchor = TextAnchor.UpperRight;
  float elapsed = Time.realtimeSinceStartup - keySince;
  if (elapsed >= 3f) Widgets.Label(new Rect(bar.x, y, bar.width, 18f), Session.FormatDuration(elapsed));
  y += 22f;

  if (tip.Length > 0) {
   var box = new Rect(panel.x + Pad, y + 6f, panel.width - 2f * Pad, TipH);
   CoopUi.Panel(box);
   Text.Font = GameFont.Tiny; GUI.color = Accent; Text.Anchor = TextAnchor.UpperLeft;
   Widgets.Label(new Rect(box.x + 14f, box.y + 8f, box.width - 28f, 18f), T("Loading.Tip"));
   Text.Font = GameFont.Small; GUI.color = new Color(0.9f, 0.9f, 0.9f);
   Widgets.Label(new Rect(box.x + 14f, box.y + 28f, box.width - 28f, box.height - 34f), tip);
  }
  if (mods) ModSummaryWindow.DrawWindow(new Vector2((screen.width - modSize.x) / 2f, panel.yMax + 17f), false);
  Text.Anchor = anchor; Text.Font = font; GUI.color = color;
  TooltipHandler.DoTooltipGUI();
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
