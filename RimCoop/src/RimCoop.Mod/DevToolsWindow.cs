using System;
using System.Collections.Generic;
using System.Linq;
using RimCoop.Core;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace RimCoop {
internal sealed partial class DevToolsWindow : Window {
 internal enum Page { General, Things, Pawns, Map, Events, Effects, Minds, Research, Diagnostics, Journal, PawnTools, Objects, MapOps, World }

 static readonly Page[] Pages = (Page[])Enum.GetValues(typeof(Page));
 // Pages are grouped under a few tabs; a group of several pages gets a bar of its own above the page.
 static readonly Page[][] Groups = {
  new[] { Page.General }, new[] { Page.Things, Page.Pawns, Page.Effects },
  new[] { Page.Map, Page.PawnTools, Page.Objects, Page.MapOps, Page.Minds },
  new[] { Page.Events, Page.World, Page.Research }, new[] { Page.Diagnostics, Page.Journal },
 };
 static int GroupOf(Page p) => Array.FindIndex(Groups, g => Array.IndexOf(g, p) >= 0);
 readonly Page[] groupPage = Groups.Select(g => g[0]).ToArray();
 static readonly string[] Factions = { "Dev.FactionColony", "Dev.FactionHostile", "Dev.FactionNone" };
 static readonly ThingCategory[] Categories = { ThingCategory.Item, ThingCategory.Building, ThingCategory.Plant };
 const float RowHeight = 45f;
 static readonly Color RowFill = new Color(0f, 0f, 0f, 0.24f);
 readonly string[] tabs;
 readonly string[] queries = new string[Pages.Length];
 Page page;
 string countText = "1";
 ThingDef? selectedThing;
 int radiusIndex = 1, mindPart;
 static readonly int[] Radii = { 2, 4, 8, 15 };
 int quantityLimit = -1;
 string quantityLimitText = "", quantityLabel = "", quantityMaxTip = "";
 int crowdShown = -1;
 string crowdText = "", crowdHighText = "";
 int faction = DevTools.FactionColony;
 bool specialPawns;
 int category;
 Vector2 scroll;
 IEnumerable<Def>? filterSource;
 string? filterQuery;
 int filterCategory;
 List<Def> filtered = new List<Def>();
 IReadOnlyList<IncidentDef> availableEvents = Array.Empty<IncidentDef>();
 Map? eventsMap;
 Rect? expanded;
 string targetingHint = "";
 string targetingDetail = "";
 Color targetingDetailColor = Color.white;
 Thing? inspected;
 bool copied;
 /// <summary>Set by a placed spawn: aims the same spawn again (a right click or Esc cancels without it).</summary>
 Action? rearm;

 public override Vector2 InitialSize => new Vector2(Mathf.Min(900f, UI.screenWidth - 24f), Mathf.Min(660f, UI.screenHeight - 44f));

 internal static void Open() => OpenPage(null);

 internal static void OpenPage(Page? target) {
  if (!DevTools.CanUse) return;
  var window = Find.WindowStack.WindowOfType<DevToolsWindow>();
  if (window == null) {
   window = new DevToolsWindow();
   Find.WindowStack.Add(window);
  }
  // It may be there only to aim a pinned cheat: now the whole window is wanted.
  window.quick = false;
  window.StopAim();
  if (target.HasValue) window.SelectPage(target.Value);
 }

 internal DevToolsWindow() {
  int savedPage = RimCoopSettings.Current.devToolsPage;
  page = savedPage >= 0 && savedPage < Pages.Length ? Pages[savedPage] : Page.General;
  for (int g = 0; g < Groups.Length; g++) if (GroupOf(page) == g) groupPage[g] = page;
  tabs = Groups.Select((group, index) => T("Dev.Group." + index)).ToArray();
  doCloseX = true;
  draggable = true;
  closeOnClickedOutside = false;
  absorbInputAroundWindow = false;
  forcePause = false;
  preventCameraMotion = false;
 }

 public override void WindowUpdate() {
  base.WindowUpdate();
  TakeCheatQuestion();
  if (quick && !expanded.HasValue) { Close(false); return; }
  if (expanded.HasValue && !Find.Targeter.IsTargeting) {
   // A spawn was placed (not cancelled): aim again, until a right click or Esc stops it.
   if (rearm != null) { var again = rearm; rearm = null; again(); return; }
   windowRect = expanded.Value;
   expanded = null;
   closeOnCancel = true;
   if (quick) Close(false);
  }
 }

 public override void PostClose() {
  if (expanded.HasValue && Find.Targeter.IsTargeting) Find.Targeter.StopTargeting();
  base.PostClose();
 }

 public override void DoWindowContents(Rect r) {
  var oldFont = Text.Font;
  var oldAnchor = Text.Anchor;
  var oldWrap = Text.WordWrap;
  var oldColor = GUI.color;
  frameTimer.Restart();
  try {
   Text.Anchor = TextAnchor.MiddleLeft;
   Text.WordWrap = false;
   GUI.color = Color.white;
   if (expanded.HasValue) {
    if (targetingDetail.Length == 0) {
     Label(new Rect(0f, 0f, r.width - 20f, r.height), targetingHint, Color.white);
     return;
    }
    float half = r.height / 2f;
    Label(new Rect(0f, 0f, r.width - 20f, half), targetingHint, Color.white);
    Label(new Rect(0f, half, r.width - 20f, half), targetingDetail, targetingDetailColor);
    return;
   }

   Header(r);
   int current = GroupOf(page);
   for (int i = 0; i < tabs.Length; i++)
    TooltipHandler.TipRegion(new Rect(r.x + i * r.width / tabs.Length, r.y + 58f, r.width / tabs.Length, 34f), T("Dev.GroupTip." + i));
   int clicked = CoopUi.Tabs(new Rect(r.x, r.y + 58f, r.width, 34f), tabs, current);
   if (clicked >= 0) SelectPage(groupPage[clicked]);
   Text.Anchor = TextAnchor.MiddleLeft;
   DrawPage(Below(r, 102f));
  } finally {
   Text.Font = oldFont;
   Text.Anchor = oldAnchor;
   Text.WordWrap = oldWrap;
   GUI.color = oldColor;
   NoteFrame(page);
  }
 }

 static void NoteFrame(Page shown) {
  double ms = frameTimer.Elapsed.TotalMilliseconds;
  if (ms > 6) { slowTotal += ms; slowFrames++; }
  float now = Time.realtimeSinceStartup;
  if (slowFrames > 0 && now >= nextSlowLog) {
   nextSlowLog = now + 30f;
   CoopLog.Write("WARN", "Developer window page " + shown + ": " + slowFrames + " slow GUI passes of over 6 ms, " + (slowTotal / slowFrames).ToString("F1") + " ms on average.");
   slowTotal = 0; slowFrames = 0;
  }
 }

 // Translated text and text widths are cached: the game's Text.CalcSize (no cache in 1.7) and Translate run for every
 // button and label of every GUI event, dozens of times a frame, and are slow on the Waylith runtime.
 static readonly Dictionary<string, string> texts = new Dictionary<string, string>();
 static readonly Dictionary<string, float> widths = new Dictionary<string, float>();
 static LoadedLanguage? textsLanguage;

 static string T(string key) {
  if (!ReferenceEquals(textsLanguage, LanguageDatabase.activeLanguage)) {
   texts.Clear();
   widths.Clear();
   textsLanguage = LanguageDatabase.activeLanguage;
  }
  if (!texts.TryGetValue(key, out var text)) texts[key] = text = CoopUi.T(key);
  return text;
 }

 static float WidthOf(string text) {
  if (!widths.TryGetValue(text, out float width)) {
   if (widths.Count > 4000) widths.Clear();
   widths[text] = width = Text.CalcSize(text).x;
  }
  return width;
 }

 // Slow frames of the window are logged with their share, so a lag report says where the time goes.
 static readonly System.Diagnostics.Stopwatch frameTimer = new System.Diagnostics.Stopwatch();
 static double slowTotal; static int slowFrames; static float nextSlowLog;
 static string PageLabel(Page p) => T(p == Page.Map ? "Dev.Tab.Actions" : "Dev.Tab." + p);
 static string Role => T(Session.LockstepIsGuest ? "Dev.RoleGuest" : Session.Hosting ? "Dev.RoleHost" : "Dev.RoleSolo");
 static string Access => Session.LockstepIsGuest ? T("Dev.HostControls") : DevTools.AccessLabel(RimCoopSettings.Current.devTools);
 static Map? VisibleMap => WorldRendererUtility.WorldRendered ? null : Find.CurrentMap;
 static bool CanRun => DevTools.CanUse && (!Session.LockstepIsGuest || Session.LockstepInputActive);

 static void Header(Rect r) {
  Label(new Rect(r.x, r.y, r.width - 24f, 31f), T("Dev.Title"), Color.white, GameFont.Medium);
  string status = Session.InCoopSession ? Role + "  ·  " + Access : Role;
  Label(new Rect(r.x, r.y + 31f, r.width, 20f), status, CoopUi.Subtle, GameFont.Tiny);
  Label(new Rect(r.xMax - 140f, r.y + 6f, 104f, 20f), "RimCoop " + Session.OwnVersion(), CoopUi.Subtle, GameFont.Tiny);
 }

 void SelectPage(Page next, bool clearFocus = true) {
  if (next == page) return;
  page = next;
  groupPage[GroupOf(next)] = next;
  if (clearFocus) {
   RimCoopSettings.Current.devToolsPage = (int)next;
   LoadedModManager.GetMod<CoopMod>().WriteSettings();
  }
  scroll = Vector2.zero;
  copied = false;
  if (clearFocus && Event.current != null) GUI.FocusControl(null);
 }

#if RIMCOOP_QA
 internal Page QaPage => page;

 internal bool QaSelectPage(int index) {
  if (index >= Pages.Length) return false;
  SelectPage(Pages[index], clearFocus: false);
  return true;
 }
#endif

 void DrawPage(Rect r) {
  var group = Groups[GroupOf(page)];
  if (group.Length > 1) {
   int current = Array.IndexOf(group, page);
   float barWidth = Mathf.Min(r.width, 150f * group.Length);
   for (int i = 0; i < group.Length; i++)
    TooltipHandler.TipRegion(new Rect(r.x + i * barWidth / group.Length, r.y, barWidth / group.Length, 30f), T("Dev.TabTip." + group[i]));
   int chosen = Segments(new Rect(r.x, r.y, barWidth, r.height), current, group.Length, i => PageLabel(group[i]));
   if (chosen != current) SelectPage(group[chosen]);
   r = Below(r, 38f);
  }
  RefreshGame();
  if (GameOverlay(r)) return;
  switch (page) {
   case Page.General: ScrollPage(r, FlagsHeight, Overview); break;
   case Page.Things:
    CategoriesBar(r);
    if (category == Categories.Length + 1) GameCatalog(Below(r, 39f), GameList("things"));
    else Catalog(Below(r, 39f), DevTools.Things, PickThing, _ => T("Dev.Place"), VisibleMap != null && CanRun, true);
    break;
   case Page.Pawns:
    if (FactionBar(r)) GameCatalog(Below(r, 39f), GameList("pawns"));
    else Catalog(Below(r, 39f), DevTools.Kinds, PickPawn, _ => T("Dev.Place"), VisibleMap != null && CanRun);
    break;
   case Page.Map: ScrollPage(r, 440f, MapTools); break;
   case Page.Events:
    var map = VisibleMap;
    if (eventsMap != map) {
     eventsMap = map;
     availableEvents = map == null ? Array.Empty<IncidentDef>() : DevTools.IncidentsFor(map);
     gameLists.Remove("events");
    }
    GameCatalog(r, GameList("events", availableEvents), def => {
     if (map != null) Confirm(def.LabelCap, () => DevTools.RunIncident((IncidentDef)def, map));
    }, _ => T("Dev.Trigger"), map != null && CanRun);
    break;
   case Page.Effects:
    radiusIndex = Segments(r, radiusIndex, Radii.Length, i => CoopUi.T("Dev.Radius", Radii[i]));
    GameCatalog(Below(r, 39f), GameList("effects", DevTools.Effects, false), PickEffect, _ => T("Dev.Create"));
    break;
   case Page.Minds:
    int part = Segments(r, mindPart, 4, i => T("Dev.Minds." + i));
    if (part != mindPart) scroll = Vector2.zero;
    mindPart = part;
    if (mindPart == 3) GameCatalog(Below(r, 39f), GameList("minds"));
    else Catalog(Below(r, 39f), mindPart == 0 ? DevTools.MentalStates : mindPart == 1 ? DevTools.Inspirations : DevTools.Ideos, PickMind, _ => T("Dev.Apply"), VisibleMap != null && CanRun);
    break;
   case Page.Research:
    ResearchBar(r);
    GameCatalog(Below(r, 43f), GameList("research", DevTools.Research),
     def => Confirm(def.LabelCap, () => DevTools.FinishResearch((ResearchProjectDef)def)),
     def => ((ResearchProjectDef)def).IsFinished ? T("Dev.Finished") : T("Dev.Complete"),
     CanRun, def => !((ResearchProjectDef)def).IsFinished);
    break;
   case Page.Diagnostics: Diagnostics(r); break;
   case Page.Journal: Journal(r); break;
   case Page.PawnTools:
    int pawnPart = SectionBar(r, "Dev.PawnPart", 5);
    GameCatalog(Below(r, 39f), GameList("pawn." + pawnPart));
    break;
   case Page.Objects: GameCatalog(r, GameList("objects")); break;
   case Page.MapOps:
    int mapPart = SectionBar(r, "Dev.MapPart", 4);
    GameCatalog(Below(r, 39f), GameList("map." + mapPart));
    break;
   case Page.World:
    int worldPart = SectionBar(r, "Dev.WorldPart", 2);
    GameCatalog(Below(r, 39f), GameList("world." + worldPart));
    break;
  }
 }

 static readonly string[] FlagGroups = { "Economy", "World", "Pawns", "Ship" };
 const float GodCard = 104f;
 static float FlagCard(int flags) => CoopUi.CardHead + 14f + (float)Math.Ceiling(flags / 2.0) * 28f;
 static readonly float FlagsHeight = GodCard + FlagGroups.Sum(g => 10f + FlagCard(DevTools.Flags.Count(f => f.Group == g)));

 void Overview(Rect r) {
  bool godMode = DebugSettings.godMode;
  const float pad = CoopUi.CardPad;
  CoopUi.Panel(new Rect(r.x, r.y, r.width, GodCard));
  Text.Font = GameFont.Small;
  var toggle = new Rect(r.x + pad, r.y + 10f, r.width - 2f * pad - PinSize - 4f, 30f);
  PinButton(new Rect(toggle.xMax + 4f, toggle.y + 3f, PinSize, PinSize), "god");
  Widgets.CheckboxLabeled(toggle, T("Dev.GodMode"), ref godMode, disabled: !CanRun);
  if (godMode != DebugSettings.godMode) DevTools.SetGodMode(godMode);
  Hint(new Rect(r.x + pad, r.y + 46f, r.width - 2f * pad, 50f), T("Dev.GodModeTip"));

  // The game's shared switches: one value for every player, changed at the same tick.
  float y = r.y + GodCard + 10f, column = (r.width - 2f * pad - 24f) / 2f;
  foreach (var group in FlagGroups) {
   var card = new Rect(r.x, y, r.width, FlagCard(DevTools.Flags.Count(f => f.Group == group)));
   CoopUi.Panel(card);
   CoopUi.CardTitle(card, T("Dev.FlagGroup." + group));
   float top = y + CoopUi.CardHead + 6f;
   int n = 0;
   for (int i = 0; i < DevTools.Flags.Length; i++) {
    if (DevTools.Flags[i].Group != group) continue;
    var cell = new Rect(r.x + pad + (n % 2) * (column + 24f), top + (n / 2) * 28f, column - PinSize - 4f, 26f);
    PinButton(new Rect(cell.xMax + 4f, cell.y + 1f, PinSize, PinSize), "flag|" + DevTools.Flags[i].Name);
    bool on = DevTools.FlagOn(i);
    Text.Font = GameFont.Small;
    Widgets.DrawHighlightIfMouseover(cell);
    TooltipHandler.TipRegion(cell, T("Dev.FlagTip." + DevTools.Flags[i].Name));
    Widgets.CheckboxLabeled(cell, T("Dev.Flag." + DevTools.Flags[i].Name), ref on, disabled: !CanRun);
    if (on != DevTools.FlagOn(i)) DevTools.SetFlag(i, on);
    n++;
   }
   y = card.yMax + 10f;
  }
 }

 void ResearchBar(Rect r) {
  var project = Find.ResearchManager.GetProject();
  float half = (r.width - 8f) / 2f - PinSize - 4f;
  var current = new Rect(r.x, r.y, half, 34f);
  PinButton(new Rect(current.xMax + 4f, r.y + 5f, PinSize, PinSize), "finish|current");
  if (Button(current, T("Dev.FinishResearch"), enabled: CanRun && project != null))
   DevTools.FinishResearch(project!);
  TooltipHandler.TipRegion(current, T("Dev.FinishResearchTip") + (project != null ? "\n" + project.LabelCap : ""));
  var all = new Rect(current.xMax + PinSize + 12f, r.y, half, 34f);
  PinButton(new Rect(all.xMax + 4f, r.y + 5f, PinSize, PinSize), "finish|all");
  TooltipHandler.TipRegion(all, T("Dev.AllResearchTip"));
  if (Button(all, T("Dev.AllResearch"), enabled: CanRun))
   Confirm(T("Dev.AllResearch"), () => DevTools.FinishResearch(true));
 }

 void CategoriesBar(Rect r) {
  int next = Segments(r, category, Categories.Length + 2,
   i => T(i == 0 ? "Dev.All" : i > Categories.Length ? "Dev.Special" : "Dev.Category." + Categories[i - 1]));
  if (category != next) scroll = Vector2.zero;
  category = next;
 }

 /// <summary>The factions and, last, the game's special ways to spawn. True: the special list is chosen.</summary>
 bool FactionBar(Rect r) {
  int chosen = Segments(r, specialPawns ? Factions.Length : faction, Factions.Length + 1,
   i => T(i == Factions.Length ? "Dev.SpecialPawns" : Factions[i]));
  if (specialPawns != (chosen == Factions.Length)) scroll = Vector2.zero;
  specialPawns = chosen == Factions.Length;
  if (!specialPawns) faction = chosen;
  return specialPawns;
 }

 static int Segments(Rect r, int selected, int count, Func<int, string> label) {
  var labels = new string[count];
  for (int i = 0; i < count; i++) {
   labels[i] = label(i);
   float width = r.width / count;
   Text.Font = GameFont.Small;
   if (WidthOf(labels[i]) > width - 12f) {
    TooltipHandler.TipRegion(new Rect(r.x + i * width, r.y, width, 30f), labels[i]);
    labels[i] = labels[i].Truncate(width - 12f);
   }
  }
  Text.Font = GameFont.Small;
  int clicked = CoopUi.Tabs(new Rect(r.x, r.y, r.width, 30f), labels, selected);
  Text.Anchor = TextAnchor.MiddleLeft;
  return clicked < 0 ? selected : clicked;
 }

 void Catalog(Rect r, IEnumerable<Def> source, Action<Def> pick, Func<Def, string> action, bool enabled,
  bool quantity = false, Func<Def, bool>? available = null) {
  int index = (int)page;
  var searchRect = new Rect(r.x, r.y, r.width - 34f, 30f);
  Text.Font = GameFont.Small;
  string query = Widgets.TextField(searchRect, queries[index] ?? "", 120);
  if (query.Length == 0) Label(searchRect.ContractedBy(7f, 0f), T("Dev.Search"), Widgets.SeparatorLabelColor);
  if (Button(new Rect(searchRect.xMax + 4f, r.y, 30f, 30f), "×", enabled: query.Length > 0)) query = "";
  queries[index] = query;

  r.yMin += 38f;
  if (quantity) {
   QuantityBar(r);
   r.yMin += 35f;
  }

  string term = query.Trim();
  int categoryFilter = page == Page.Things && category <= Categories.Length ? category : 0;
  if (!ReferenceEquals(source, filterSource) || term != filterQuery || categoryFilter != filterCategory) {
   filterSource = source;
   filterQuery = term;
   filterCategory = categoryFilter;
   filtered = source.Where(def =>
    (categoryFilter == 0 || def is ThingDef thing && thing.category == Categories[categoryFilter - 1])
    && (term.Length == 0 || def.LabelCap.ToString().IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0
     || def.defName.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
   scroll = Vector2.zero;
  }

  bool mapRequired = page == Page.Things || page == Page.Pawns || page == Page.Events || page == Page.Effects || page == Page.Minds || page >= Page.PawnTools;
  string status = mapRequired && VisibleMap == null ? T("Dev.NeedVisibleMap")
   : !CanRun ? T("Dev.Unavailable") : CoopUi.T("Dev.Results", filtered.Count);
  Label(new Rect(r.x, r.y, r.width, 23f), status, Widgets.SeparatorLabelColor, GameFont.Tiny);
  if (page == Page.Pawns && VisibleMap != null) {
   // Every spawned creature thinks every tick: hundreds of them (and a thousand fires) drop a host from 150 to 10-20 ticks a second.
   int crowd = VisibleMap.mapPawns.AllPawnsSpawnedCount;
   var load = new Rect(r.x + r.width * 0.45f, r.y, r.width * 0.55f, 23f);
   Text.Anchor = TextAnchor.MiddleRight;
   if (crowd != crowdShown) {
    crowdShown = crowd;
    crowdText = CoopUi.T(crowd >= 150 ? "Dev.PawnLoadHigh" : "Dev.PawnLoad", crowd);
   }
   Label(load, crowdText, crowd >= 150 ? CoopUi.Warn : Widgets.SeparatorLabelColor, GameFont.Tiny);
   Text.Anchor = TextAnchor.MiddleLeft;
  }
  r.yMin += 26f;
  if (filtered.Count == 0) {
   if (!mapRequired || VisibleMap != null)
    Label(new Rect(r.x, r.y + 8f, r.width, 32f), T("Dev.Empty"), Widgets.SeparatorLabelColor);
   return;
  }

  float viewWidth = r.width - (filtered.Count * RowHeight > r.height ? 16f : 0f);
  var view = new Rect(0f, 0f, viewWidth, filtered.Count * RowHeight);
  Widgets.BeginScrollView(r, ref scroll, view);
  int first = Mathf.Max(0, (int)(scroll.y / RowHeight));
  int last = Mathf.Min(filtered.Count, first + Mathf.CeilToInt(r.height / RowHeight) + 1);
  for (int i = first; i < last; i++) {
   var def = filtered[i];
   var row = new Rect(0f, i * RowHeight, view.width, RowHeight - 3f);
   Widgets.DrawBoxSolid(row, RowFill);
   Widgets.DrawHighlightIfMouseover(row);
   float width = Mathf.Min(126f, row.width * 0.38f);
   float labelX = 9f;
   if (def is ThingDef || def is PawnKindDef) {
    Widgets.DefIcon(new Rect(6f, row.y + 3f, 36f, 36f), def);
    labelX = 49f;
   }
   float labelWidth = row.width - labelX - width - 15f - PinSize;
   if (quantity && def is ThingDef rowThing) {
    // A click on the row picks the item: the quantity buttons follow it.
    if (Widgets.ButtonInvisible(new Rect(0f, row.y, row.width - width - 12f - PinSize, row.height))) selectedThing = rowThing;
    if (selectedThing == rowThing) Widgets.DrawHighlightSelected(row);
   }
   string name = def.LabelCap;
   // The game's own actions say what they will ask for; their raw English name only serves the search.
   string? note = (def as DevEntry)?.Note;
   if (note != null) {
    if (note.Length == 0) Label(new Rect(labelX, row.y, labelWidth, row.height), name, Color.white);
    else {
     Label(new Rect(labelX, row.y + 2f, labelWidth, 22f), name, Color.white);
     Label(new Rect(labelX, row.y + 23f, labelWidth, 16f), note, Widgets.SeparatorLabelColor, GameFont.Tiny);
    }
   } else if (string.IsNullOrWhiteSpace(name) || name == def.defName) {
    Label(new Rect(labelX, row.y, labelWidth, row.height), def.defName, Color.white);
   } else {
    Label(new Rect(labelX, row.y + 2f, labelWidth, 22f), name, Color.white);
    Label(new Rect(labelX, row.y + 23f, labelWidth, 16f), def.defName, Widgets.SeparatorLabelColor, GameFont.Tiny);
   }
   var tipArea = new Rect(0f, row.y, row.width - width - 12f - PinSize, row.height);
   if (Mouse.IsOver(tipArea)) TooltipHandler.TipRegion(tipArea, RowTip(def, name));
   if (Button(new Rect(row.xMax - width - 7f, row.y + 6f, width, 30f), action(def),
    enabled: enabled && (available == null || available(def)))) pick(def);
   if (PinOf(def) is { } pin) PinButton(new Rect(row.xMax - width - 9f - PinSize, row.y + 9f, PinSize, PinSize), pin);
  }
  Widgets.EndScrollView();
 }

 /// <summary>The row's tooltip: its full name and, in a few words, what the button will do.</summary>
 static string RowTip(Def def, string name) {
  string hint = def switch {
   DevEntry { Game: true, Kind: "choice" } => T("Dev.Hint.Choice"),
   DevEntry { Game: true } game => CheatNames.Tip(game.defName) is { Length: > 0 } tip ? tip + "\n" + T("Dev.Note." + game.Kind) : T("Dev.Note." + game.Kind),
   DevEntry entry => T("Dev.Hint." + entry.Kind),
   ResearchProjectDef => T("Dev.Hint.Research"),
   IncidentDef => T("Dev.Hint.Event"),
   ThingDef thing => WithDescription(T("Dev.Hint.Thing"), thing.description),
   PawnKindDef kind => WithDescription(T("Dev.Hint.Pawn"), kind.race?.description),
   _ => def.defName
  };
  return name + "\n\n" + hint + (def is DevEntry { Warning: { } warning } ? "\n\n" + warning : "");
 }

 static string WithDescription(string hint, string? description) =>
  string.IsNullOrWhiteSpace(description) ? hint : description + "\n\n" + hint;

 void QuantityBar(Rect r) {
  var input = new Rect(r.xMax - 270f, r.y, 72f, 28f);
  var chosen = selectedThing;
  int maxCount = chosen == null ? DevTools.MaxStacksPerSpawn : DevTools.MaxCountFor(chosen);
  if (quantityLimit != maxCount) {
   quantityLimit = maxCount;
   quantityLimitText = maxCount.ToString("N0", System.Globalization.CultureInfo.InvariantCulture).Replace(',', ' ');
   quantityLabel = CoopUi.T("Dev.Count", quantityLimitText);
   quantityMaxTip = CoopUi.T("Dev.CountMaxTip", quantityLimitText);
  }
  string limit = quantityLimitText, countLabel = quantityLabel;
  Text.Font = GameFont.Small;
  float labelWidth = WidthOf(countLabel) + 2f;
  Label(new Rect(input.x - labelWidth - 8f, r.y, labelWidth, 28f), countLabel, Widgets.SeparatorLabelColor);
  countText = Widgets.TextField(input, countText, 7);
  TooltipHandler.TipRegion(input, T("Dev.CountTip"));
  int[] presets = chosen == null ? new[] { 1 } : DevTools.CountPresets(chosen);
  if (int.TryParse(countText, out int typed) && typed > maxCount) countText = maxCount.ToString();
  for (int i = 0; i < presets.Length; i++) {
   string value = presets[i].ToString();
   if (Button(new Rect(input.xMax + 5f + i * 45f, r.y, 41f, 28f), value, countText == value)) countText = value;
  }
  string maxValue = maxCount.ToString();
  var maxRect = new Rect(input.xMax + 5f + presets.Length * 45f, r.y, 55f, 28f);
  if (Button(maxRect, T("Dev.CountMax"), countText == maxValue)) countText = maxValue;
  TooltipHandler.TipRegion(maxRect, quantityMaxTip);
 }

 void PickThing(Def def) {
  var thing = (ThingDef)def;
  selectedThing = thing;
  int count = int.TryParse(countText, out int quantity) ? Mathf.Clamp(quantity, 1, DevTools.MaxCountFor(thing)) : 1;
  countText = count.ToString();
  Aim(TargetingParameters.ForCell(), "Dev.PickCell", (t, map) => DevTools.SpawnThing(thing, count, t.Cell, map));
 }


 void PickEffect(Def def) {
  var entry = (DevEntry)def;
  int radius = Radii[radiusIndex];
  Aim(TargetingParameters.ForCell(), "Dev.PickCell", (t, map) => DevTools.Effect(entry.Kind, entry.defName, t.Cell, map, radius));
 }

 void PickMind(Def def) {
  var entry = (DevEntry)def;
  Aim(TargetingParameters.ForPawns(), "Dev.PickPawn", (t, _) => { if (t.Thing is Pawn pawn) DevTools.Mind(entry.Kind, entry.defName, pawn); });
 }

 void PickPawn(Def def) {
  int chosenFaction = faction;
  Aim(TargetingParameters.ForCell(), "Dev.PickCell", (t, map) => DevTools.SpawnPawn((PawnKindDef)def, chosenFaction, t.Cell, map));
 }

 void MapTools(Rect r) {
  var map = VisibleMap;
  bool enabled = map != null && CanRun;
  Hint(new Rect(r.x, r.y, r.width, 36f), T(map == null ? "Dev.NeedVisibleMap" : "Dev.MapHint"));
  const float gap = 12f;
  float width = (r.width - gap) / 2f;
  var pawns = new Rect(r.x, r.y + 38f, width, r.height - 38f);
  var world = new Rect(pawns.xMax + gap, pawns.y, width, pawns.height);
  foreach (var (card, key) in new[] { (pawns, "Dev.Tab.Pawns"), (world, "Dev.Tab.Map") }) {
   var frame = new Rect(card.x, card.y, card.width, 286f);
   CoopUi.Panel(frame);
   CoopUi.CardTitle(frame, T(key));
  }
  var pawnRows = new Rect(pawns.x + 10f, pawns.y + 4f, pawns.width - 20f, pawns.height);
  var worldRows = new Rect(world.x + 10f, world.y + 4f, world.width - 20f, world.height);

  Tool(pawnRows, 33f, "heal", "Dev.HealTip", enabled);
  Tool(pawnRows, 75f, "tend", "Dev.TendBleedingTip", enabled);
  Tool(pawnRows, 117f, "needs", "Dev.NeedsTip", enabled);
  Tool(pawnRows, 159f, "wound", "Dev.WoundTip", enabled);
  Tool(pawnRows, 201f, "disease", "Dev.DiseaseTip", enabled && DevTools.Diseases.Count > 0);
  Tool(pawnRows, 243f, "resurrect", "Dev.ResurrectTip", enabled);

  Tool(worldRows, 33f, "repair", "Dev.RepairTip", enabled);
  Tool(worldRows, 75f, "teleport", "Dev.TeleportTip", enabled);
  Tool(worldRows, 117f, "ignite", "Dev.IgniteTip", enabled);
  Tool(worldRows, 159f, "extinguish", "Dev.FireTip", enabled);
  Tool(worldRows, 201f, "grow", "Dev.GrowPlantsTip", enabled);
  Tool(worldRows, 243f, "weather", "Dev.WeatherTip", enabled);

  TooltipHandler.TipRegion(new Rect(r.x, r.y + 331f, r.width, 35f), T("Dev.AreaOpenTip"));
  TooltipHandler.TipRegion(new Rect(pawns.x, r.y + 389f, width, 35f), T("Dev.KillTip"));
  TooltipHandler.TipRegion(new Rect(world.x, r.y + 389f, width, 35f), T("Dev.DestroyTip"));
  if (Button(new Rect(r.x, r.y + 331f, r.width - PinSize - 4f, 35f), T("Dev.AreaOpen"), enabled: enabled))
   RunTool("area");
  PinButton(new Rect(r.xMax - PinSize, r.y + 336f, PinSize, PinSize), "tool|area");
  Separator(r, 377f);
  if (Button(new Rect(pawns.x, r.y + 389f, width - PinSize - 4f, 35f), T("Dev.Kill"), enabled: enabled, danger: true))
   RunTool("kill");
  PinButton(new Rect(pawns.xMax - PinSize, r.y + 394f, PinSize, PinSize), "tool|kill");
  if (Button(new Rect(world.x, r.y + 389f, width - PinSize - 4f, 35f), T("Dev.Destroy"), enabled: enabled, danger: true))
   RunTool("destroy");
  PinButton(new Rect(world.xMax - PinSize, r.y + 394f, PinSize, PinSize), "tool|destroy");
 }

 void ChooseAreaAction() {
  var choices = ((DevTools.AreaAction[])Enum.GetValues(typeof(DevTools.AreaAction)))
   .Select(action => new FloatMenuOption(DevTools.AreaLabel(action), () =>
    Aim(TargetingParameters.ForCell(), "Dev.AreaFirst", (target, map) => PickAreaEnd(action, map, target.Cell), repeat: false))).ToList();
  Find.WindowStack.Add(new FloatMenu(choices));
 }

 void PickAreaEnd(DevTools.AreaAction action, Map map, IntVec3 first) => PickCorner(map, first, area => {
  int count = DevTools.CountArea(action, map, area);
  if (count == 0) {
   Messages.Message(T("Dev.AreaEmpty"), MessageTypeDefOf.RejectInput, false);
   return;
  }
  string confirmation = CoopUi.T("Dev.AreaConfirm", DevTools.AreaLabel(action), count);
  Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(confirmation, () => DevTools.RunArea(action, map, area), true));
 });

 /// <summary>The second corner of a rectangle, with its outline following the mouse.</summary>
 void PickCorner(Map map, IntVec3 first, Action<CellRect> picked) {
  IntVec3 lastPreviewCell = IntVec3.Invalid;
  var previewCells = new List<IntVec3>();
  Aim(TargetingParameters.ForCell(), "Dev.AreaSecond", (target, currentMap) => {
   if (currentMap != map || !DevTools.TryArea(map, first, target.Cell, out var area)) {
    Messages.Message(T("Dev.AreaInvalid"), MessageTypeDefOf.RejectInput, false);
    return;
   }
   picked(area);
  }, target => {
   if (VisibleMap != map || !target.IsValid || !target.Cell.InBounds(map)) return;
   if (target.Cell != lastPreviewCell) {
    lastPreviewCell = target.Cell;
    previewCells.Clear();
    var rect = CellRect.FromLimits(first, target.Cell);
    // A big area is drawn as its outline only: thousands of cells every frame would stall the game.
    previewCells.AddRange(rect.Area > 2500 ? rect.EdgeCells : rect.Cells);
    targetingDetail = CoopUi.T("Dev.AreaSize", rect.Width, rect.Height, rect.Area);
    targetingDetailColor = Color.white;
   }
   if (previewCells.Count > 0) GenDraw.DrawFieldEdges(previewCells, Color.white);
  }, repeat: false);
 }

 void ChooseWound() {
  var choices = new[] { 5, 15, 30 }.Select(amount =>
   new FloatMenuOption(CoopUi.T("Dev.DamageAmount", amount), () =>
    Aim(TargetingParameters.ForPawns(), "Dev.PickPawn", (target, _) => {
     if (target.Thing is Pawn pawn) DevTools.OnTarget("wound", pawn, amount);
    })));
  Find.WindowStack.Add(new FloatMenu(choices.ToList()));
 }

 void ChooseDisease() {
  var choices = DevTools.Diseases.Select(disease => new FloatMenuOption(disease.LabelCap, () =>
   Aim(TargetingParameters.ForPawns(), "Dev.PickPawn", (target, _) => {
    if (target.Thing is Pawn pawn) DevTools.GiveDisease(disease, pawn);
   })));
  Find.WindowStack.Add(new FloatMenu(choices.ToList()));
 }

 static void ChooseWeather(Map map) {
  var choices = DefDatabase<WeatherDef>.AllDefs.OrderBy(d => d.label ?? d.defName)
   .Select(weather => new FloatMenuOption(weather.LabelCap, () => DevTools.SetWeather(weather, map)));
  Find.WindowStack.Add(new FloatMenu(choices.ToList()));
 }

 void PickCorpse() {
  var parms = new TargetingParameters {
   canTargetItems = true, mapObjectTargetsMustBeAutoAttackable = false,
   validator = target => target.Thing is Corpse
  };
  Aim(parms, "Dev.PickCorpse", (t, _) => {
   if (t.Thing is Corpse corpse) DevTools.OnTarget("resurrect", corpse);
  });
 }

 void PickTeleport() =>
  Aim(TargetingParameters.ForPawns(), "Dev.PickPawn", (t, map) => {
   if (t.Thing is Pawn pawn)
    Aim(TargetingParameters.ForCell(), "Dev.PickCell", (to, destination) => {
     if (map == destination && pawn.MapHeld == destination) DevTools.Teleport(pawn, to.Cell);
    }, repeat: false);
  }, repeat: false);

 void TargetThing(string action, bool pawn, bool confirm = false) {
  var parms = pawn ? TargetingParameters.ForPawns() : new TargetingParameters {
   canTargetPawns = action == "destroy", canTargetBuildings = true, canTargetItems = true, canTargetPlants = true,
   mapObjectTargetsMustBeAutoAttackable = false
  };
  Aim(parms, pawn ? "Dev.PickPawn" : "Dev.PickThing", (t, _) => {
   if (t.Thing is not Thing thing) return;
   if (confirm) Confirm(thing.LabelCap, () => DevTools.OnTarget(action, thing), action == "kill" ? "Dev.ConfirmKill" : "Dev.ConfirmDestroy");
   else DevTools.OnTarget(action, thing);
  }, repeat: !confirm);
 }

 void Aim(TargetingParameters parms, string hint, Action<LocalTargetInfo, Map> picked, Action<LocalTargetInfo>? highlight = null, bool repeat = true) {
  var map = VisibleMap;
  if (map == null) return;
  if (!Find.WindowStack.Windows.Contains(this)) Find.WindowStack.Add(this);
  expanded ??= windowRect;
  targetingHint = T(hint);
  targetingDetail = repeat ? T("Dev.RepeatHint") : "";
  targetingDetailColor = Color.white;
  closeOnCancel = false;
  windowRect = new Rect(12f, 46f, Mathf.Min(510f, UI.screenWidth - 24f), 78f);
  Action<LocalTargetInfo> apply = t => {
   if (VisibleMap == map && t.Cell.InBounds(map)) {
    picked(t, map);
    if (repeat) rearm = () => Aim(parms, hint, picked, highlight, repeat);
   }
  };
  if (highlight == null) Find.Targeter.BeginTargeting(parms, apply);
  else Find.Targeter.BeginTargeting(parms, apply, highlight, targetValidator: null);
 }

 List<DiagReport.Line> report = new List<DiagReport.Line>();
 float[] reportHeights = Array.Empty<float>();
 float reportAt = -10f, reportWidth, reportTotal;
 Vector2 reportScroll;

 /// <summary>The whole report, refreshed every two seconds, with buttons to copy or save it.</summary>
 void Diagnostics(Rect r) {
  string? objectInfo = inspected != null && !inspected.Destroyed
   ? inspected.def.defName + "  #" + inspected.thingIDNumber + "  ·  " + inspected.PositionHeld
    + "  ·  " + T("Dev.MapId") + " " + (inspected.MapHeld?.uniqueID.ToString() ?? "—")
   : null;
  float w = (r.width - 18f) / 4f;
  var tipKeys = new[] { "Dev.CopyReportTip", "Dev.SaveReportTip", "OpenLogsTip", "Dev.InspectTip" };
  for (int i = 0; i < tipKeys.Length; i++) TooltipHandler.TipRegion(new Rect(r.x + i * (w + 6f), r.y, w, 32f), T(tipKeys[i]));
  if (Button(new Rect(r.x, r.y, w, 32f), T(copied ? "Dev.ReportCopied" : "Dev.CopyReport"))) {
   GUIUtility.systemCopyBuffer = DiagReport.AsText(DiagReport.Build(objectInfo));
   copied = true;
  }
  if (Button(new Rect(r.x + w + 6f, r.y, w, 32f), T("Report.Save"))) {
   try {
    string file = System.IO.Path.Combine(CoopLog.Folder, "RimCoop report " + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss", System.Globalization.CultureInfo.InvariantCulture) + ".txt");
    System.IO.File.WriteAllText(file, DiagReport.AsText(DiagReport.Build(objectInfo)));
    Messages.Message(CoopUi.T("Report.Saved", System.IO.Path.GetFileName(file)), RimWorld.MessageTypeDefOf.SilentInput, false);
   } catch (Exception e) { Log.Warning("[RimCoop] Could not save the report: " + e.Message); }
  }
  if (Button(new Rect(r.x + 2f * (w + 6f), r.y, w, 32f), T("OpenLogs"))) CoopLog.OpenFolder();
  if (Button(new Rect(r.x + 3f * (w + 6f), r.y, w, 32f), T("Dev.Inspect"), enabled: VisibleMap != null)) {
   copied = false;
   Aim(new TargetingParameters {
    canTargetPawns = true, canTargetBuildings = true, canTargetItems = true, canTargetPlants = true,
    mapObjectTargetsMustBeAutoAttackable = false
   }, "Dev.PickThing", (target, _) => { inspected = target.Thing; reportAt = -10f; }, repeat: false);
  }

  var area = new Rect(r.x, r.y + 40f, r.width, r.height - 40f);
  Widgets.DrawBoxSolid(area, RowFill);
  var inner = area.ContractedBy(8f);
  float width = inner.width - 16f;
  var font = Text.Font; var anchor = Text.Anchor; var wrap = Text.WordWrap;
  Text.Anchor = TextAnchor.UpperLeft; Text.WordWrap = true;
  if (Time.realtimeSinceStartup - reportAt > 2f || Math.Abs(width - reportWidth) > 1f) {
   reportAt = Time.realtimeSinceStartup; reportWidth = width;
   report = DiagReport.Build(objectInfo);
   reportHeights = new float[report.Count];
   reportTotal = 0f;
   Text.Font = GameFont.Small;
   for (int i = 0; i < report.Count; i++) {
    reportHeights[i] = report[i].Head ? 34f : Text.CalcHeight(report[i].Text, width) + 2f;
    reportTotal += reportHeights[i];
   }
  }
  Widgets.BeginScrollView(inner, ref reportScroll, new Rect(0f, 0f, width, reportTotal));
  float y = 0f;
  for (int i = 0; i < report.Count; i++) {
   float h = reportHeights[i];
   if (y + h >= reportScroll.y && y <= reportScroll.y + inner.height) {
    Text.Font = GameFont.Small;
    GUI.color = report[i].Color;
    Widgets.Label(new Rect(0f, report[i].Head ? y + 8f : y, width, h), report[i].Text);
    if (report[i].Head) { GUI.color = new Color(1f, 1f, 1f, 0.12f); Widgets.DrawLineHorizontal(0f, y + 31f, width); }
    GUI.color = Color.white;
   }
   y += h;
  }
  Widgets.EndScrollView();
  Text.Font = font; Text.Anchor = anchor; Text.WordWrap = wrap;
 }

 void ScrollPage(Rect r, float height, Action<Rect> draw) {
  if (r.height >= height) { draw(r); return; }
  var inner = new Rect(0f, 0f, r.width - 16f, height);
  Widgets.BeginScrollView(r, ref scroll, inner);
  draw(inner);
  Widgets.EndScrollView();
 }

 static void Metric(Rect r, string key, string value) {
  Widgets.DrawAltRect(r);
  Label(new Rect(r.x + 9f, r.y, r.width * 0.46f - 10f, r.height), key, Widgets.SeparatorLabelColor);
  Label(new Rect(r.x + r.width * 0.46f, r.y, r.width * 0.54f - 10f, r.height), value, Color.white);
 }

 void Tool(Rect r, float y, string tool, string tip, bool enabled) {
  var row = new Rect(r.x, r.y + y, r.width - PinSize - 4f, 35f);
  if (Button(row, T(Tools[tool]), enabled: enabled)) RunTool(tool);
  TooltipHandler.TipRegion(row, T(tip));
  PinButton(new Rect(row.xMax + 4f, row.y + 5f, PinSize, PinSize), "tool|" + tool);
 }

 static void Confirm(string label, Action run, string key = "Dev.Confirm") =>
  Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(CoopUi.T(key, label), run, true));

 static Rect Below(Rect r, float height) { r.yMin += height; return r; }

 static void Separator(Rect r, float y) =>
  Widgets.DrawLine(new Vector2(r.x, r.y + y), new Vector2(r.xMax, r.y + y), Widgets.SeparatorLineColor, 1f);

 static void Hint(Rect r, string value) {
  Text.WordWrap = true;
  Text.Font = GameFont.Tiny;
  GUI.color = Widgets.SeparatorLabelColor;
  Widgets.Label(r, value);
  GUI.color = Color.white;
  Text.WordWrap = false;
 }

 static void Label(Rect r, string value, Color color, GameFont font = GameFont.Small) {
  Text.Font = font;
  GUI.color = color;
  Widgets.Label(r, value.Truncate(r.width));
  GUI.color = Color.white;
 }

 static bool Button(Rect r, string text, bool selected = false, bool enabled = true, bool danger = false) {
  Text.Font = GameFont.Small;
  if (WidthOf(text) > r.width - 16f) TooltipHandler.TipRegion(r, text);
  if (danger) {
   GUI.color = enabled ? CoopUi.Bad : Widgets.SeparatorLabelColor;
   Widgets.DrawButtonGraphic(r);
  }
  GUI.color = enabled ? Color.white : Widgets.SeparatorLabelColor;
  bool clicked = Widgets.ButtonText(r, text.Truncate(r.width - 16f), drawBackground: !danger,
   active: enabled, overrideTextAnchor: TextAnchor.MiddleCenter);
  GUI.color = Color.white;
  if (selected) Widgets.DrawHighlightSelected(r.ContractedBy(3f));
  return clicked;
 }
}
}
