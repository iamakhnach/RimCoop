using System;
using System.Collections.Generic;
using System.Linq;
using RimCoop.Core;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace RimCoop {
internal sealed class DevToolsWindow : Window {
 enum Page { General, Things, Pawns, Map, Events, Research, Diagnostics }

 static readonly Page[] Pages = (Page[])Enum.GetValues(typeof(Page));
 static readonly string[] Factions = { "Dev.FactionColony", "Dev.FactionHostile", "Dev.FactionNone" };
 static readonly ThingCategory[] Categories = { ThingCategory.Item, ThingCategory.Building, ThingCategory.Plant };
 static readonly Color Surface = new Color(0.086f, 0.115f, 0.135f);
 static readonly Color Panel = new Color(0.115f, 0.153f, 0.179f);
 static readonly Color Control = new Color(0.163f, 0.219f, 0.251f);
 static readonly Color Line = new Color(0.208f, 0.280f, 0.313f);
 static readonly Color Selected = new Color(0.120f, 0.286f, 0.285f);
 static readonly Color Accent = new Color(0.44f, 0.88f, 0.77f);
 static readonly Color Muted = new Color(0.65f, 0.73f, 0.76f);

 const float RowHeight = 45f;
 readonly string[] queries = new string[Pages.Length];
 Page page;
 string countText = "1";
 int faction = DevTools.FactionColony;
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
 Thing? inspected;
 bool copied;

 public override Vector2 InitialSize => new Vector2(Mathf.Min(900f, UI.screenWidth - 24f), Mathf.Min(660f, UI.screenHeight - 44f));

 internal static void Open() {
  if (DevTools.CanUse && Find.WindowStack.WindowOfType<DevToolsWindow>() == null)
   Find.WindowStack.Add(new DevToolsWindow());
 }

 internal DevToolsWindow() {
  doCloseX = true;
  draggable = true;
  closeOnClickedOutside = false;
  absorbInputAroundWindow = false;
  forcePause = false;
  preventCameraMotion = false;
 }

 public override void WindowUpdate() {
  base.WindowUpdate();
  if (expanded.HasValue && !Find.Targeter.IsTargeting) {
   windowRect = expanded.Value;
   expanded = null;
   closeOnCancel = true;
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
  try {
   Text.Anchor = TextAnchor.MiddleLeft;
   Text.WordWrap = false;
   GUI.color = Color.white;
   Widgets.DrawBoxSolid(r, Surface);
   Widgets.DrawBoxSolid(new Rect(r.x, r.y, r.width, 2f), Accent);
   if (expanded.HasValue) {
    Label(new Rect(12f, 5f, r.width - 45f, r.height - 10f), targetingHint, Accent);
    return;
   }

   Header(new Rect(r.x + 16f, r.y + 8f, r.width - 32f, 62f));
   float navWidth = Mathf.Clamp(r.width * 0.24f, 126f, 184f);
   var nav = new Rect(r.x + 10f, r.y + 76f, navWidth, r.height - 86f);
   var body = new Rect(nav.xMax + 12f, nav.y, r.xMax - nav.xMax - 24f, nav.height);
   Navigation(nav);
   Label(new Rect(body.x, body.y + 1f, body.width, 32f), PageLabel(page), Color.white, GameFont.Medium);
   Widgets.DrawBoxSolid(new Rect(body.x, body.y + 39f, body.width, 1f), Line);
   body.yMin += 50f;
   DrawPage(body);
  } finally {
   Text.Font = oldFont;
   Text.Anchor = oldAnchor;
   Text.WordWrap = oldWrap;
   GUI.color = oldColor;
  }
 }

 static string T(string key) => CoopUi.T(key);
 static string PageLabel(Page p) => T("Dev.Tab." + p);
 static string Role => T(Session.LockstepIsGuest ? "Dev.RoleGuest" : Session.Hosting ? "Dev.RoleHost" : "Dev.RoleSolo");
 static string Access => Session.LockstepIsGuest ? T("Dev.HostControls") : DevTools.AccessLabel(RimCoopSettings.Current.devTools);
 static Map? VisibleMap => WorldRendererUtility.WorldRendered ? null : Find.CurrentMap;
 static bool CanRun => DevTools.CanUse && (!Session.LockstepIsGuest || Session.LockstepInputActive);

 static void Header(Rect r) {
  Label(new Rect(r.x, r.y, r.width - 24f, 33f), T("Dev.Title"), Color.white, GameFont.Medium);
  string status = Session.InCoopSession ? Role + "  ·  " + Access : Role;
  Label(new Rect(r.x, r.y + 35f, r.width, 22f), status, Accent);
 }

 void Navigation(Rect r) {
  Widgets.DrawBoxSolid(r, Panel);
  float height = Mathf.Min(40f, (r.height - 14f) / Pages.Length);
  for (int i = 0; i < Pages.Length; i++) {
   var item = new Rect(r.x + 7f, r.y + 7f + i * height, r.width - 14f, height - 3f);
   if (Button(item, PageLabel(Pages[i]), page == Pages[i], left: true)) OpenPage(Pages[i]);
  }
 }

 void OpenPage(Page next) {
  if (next == page) return;
  page = next;
  scroll = Vector2.zero;
  copied = false;
  GUI.FocusControl(null);
 }

 void DrawPage(Rect r) {
  switch (page) {
   case Page.General: ScrollPage(r, 410f, Overview); break;
   case Page.Things:
    CategoriesBar(r);
    Catalog(Below(r, 39f), DevTools.Things, PickThing, _ => T("Dev.Place"), VisibleMap != null && CanRun, true);
    break;
   case Page.Pawns:
    FactionBar(r);
    Catalog(Below(r, 39f), DevTools.Kinds, PickPawn, _ => T("Dev.Place"), VisibleMap != null && CanRun);
    break;
   case Page.Map: ScrollPage(r, 324f, MapTools); break;
   case Page.Events:
    var map = VisibleMap;
    if (eventsMap != map) {
     eventsMap = map;
     availableEvents = map == null ? Array.Empty<IncidentDef>() : DevTools.IncidentsFor(map);
    }
    Catalog(r, availableEvents, def => {
     if (map != null) Confirm(def.LabelCap, () => DevTools.RunIncident((IncidentDef)def, map));
    }, _ => T("Dev.Trigger"), map != null && CanRun);
    break;
   case Page.Research:
    ResearchBar(r);
    Catalog(Below(r, 43f), DevTools.Research, def => Confirm(def.LabelCap, () => DevTools.FinishResearch((ResearchProjectDef)def)),
     def => ((ResearchProjectDef)def).IsFinished ? T("Dev.Finished") : T("Dev.Complete"),
     CanRun, available: def => !((ResearchProjectDef)def).IsFinished);
    break;
   case Page.Diagnostics: ScrollPage(r, 310f, Diagnostics); break;
  }
 }

 void Overview(Rect r) {
  var god = new Rect(r.x, r.y, r.width, 96f);
  Widgets.DrawBoxSolid(god, Panel);
  var body = god.ContractedBy(12f);
  float actionWidth = Mathf.Min(158f, body.width * 0.34f);
  Label(new Rect(body.x, body.y, body.width - actionWidth - 10f, 31f), T("Dev.GodMode"), Color.white);
  bool on = DebugSettings.godMode;
  if (Button(new Rect(body.xMax - actionWidth, body.y, actionWidth, 31f), T(on ? "Dev.Disable" : "Dev.Enable"), on, CanRun))
   DevTools.SetGodMode(!on);
  Hint(new Rect(body.x, body.y + 35f, body.width, 40f), T("Dev.GodModeTip"));

  Shortcut(new Rect(r.x, r.y + 108f, r.width, 66f), Page.Things, T("Dev.ThingsHint"));
  Shortcut(new Rect(r.x, r.y + 182f, r.width, 66f), Page.Map, T("Dev.MapShortcutHint"));
  Shortcut(new Rect(r.x, r.y + 256f, r.width, 66f), Page.Research, T("Dev.ResearchHint"));
  Shortcut(new Rect(r.x, r.y + 330f, r.width, 66f), Page.Diagnostics, T("Dev.DiagnosticsHint"));
 }

 void Shortcut(Rect r, Page destination, string hint) {
  Widgets.DrawBoxSolid(r, Panel);
  Widgets.DrawHighlightIfMouseover(r);
  Label(new Rect(r.x + 12f, r.y + 5f, r.width - 42f, 26f), PageLabel(destination), Accent);
  Label(new Rect(r.x + 12f, r.y + 32f, r.width - 42f, 24f), hint, Muted, GameFont.Tiny);
  Label(new Rect(r.xMax - 24f, r.y + 20f, 20f, 24f), "›", Accent, GameFont.Medium);
  if (Widgets.ButtonInvisible(r)) OpenPage(destination);
 }

 void ResearchBar(Rect r) {
  var project = Find.ResearchManager.GetProject();
  float half = (r.width - 8f) / 2f;
  var current = new Rect(r.x, r.y, half, 34f);
  if (Button(current, T("Dev.FinishResearch"), enabled: CanRun && project != null))
   DevTools.FinishResearch(project!);
  if (project != null) TooltipHandler.TipRegion(current, project.LabelCap);
  if (Button(new Rect(current.xMax + 8f, r.y, half, 34f), T("Dev.AllResearch"), enabled: CanRun))
   Confirm(T("Dev.AllResearch"), () => DevTools.FinishResearch(true));
 }

 void CategoriesBar(Rect r) {
  int next = Segments(r, category, Categories.Length + 1, i => T(i == 0 ? "Dev.All" : "Dev.Category." + Categories[i - 1]));
  if (category != next) scroll = Vector2.zero;
  category = next;
 }

 void FactionBar(Rect r) => faction = Segments(r, faction, Factions.Length, i => T(Factions[i]));

 static int Segments(Rect r, int selected, int count, Func<int, string> label) {
  float width = (r.width - (count - 1) * 5f) / count;
  for (int i = 0; i < count; i++)
   if (Button(new Rect(r.x + i * (width + 5f), r.y, width, 30f), label(i), i == selected)) return i;
  return selected;
 }

 void Catalog(Rect r, IEnumerable<Def> source, Action<Def> pick, Func<Def, string> action, bool enabled,
  bool quantity = false, Func<Def, bool>? available = null) {
  int index = (int)page;
  var searchRect = new Rect(r.x, r.y, r.width - 34f, 30f);
  Text.Font = GameFont.Small;
  string query = Widgets.TextField(searchRect, queries[index] ?? "", 120);
  if (query.Length == 0) Label(searchRect.ContractedBy(7f, 0f), T("Dev.Search"), Muted);
  if (Button(new Rect(searchRect.xMax + 4f, r.y, 30f, 30f), "×", enabled: query.Length > 0)) query = "";
  queries[index] = query;

  r.yMin += 38f;
  if (quantity) {
   QuantityBar(r);
   r.yMin += 35f;
  }

  string term = query.Trim();
  int categoryFilter = page == Page.Things ? category : 0;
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

  bool mapRequired = page == Page.Things || page == Page.Pawns || page == Page.Events;
  string status = mapRequired && VisibleMap == null ? T("Dev.NeedVisibleMap")
   : !CanRun ? T("Dev.Unavailable") : CoopUi.T("Dev.Results", filtered.Count);
  Label(new Rect(r.x, r.y, r.width, 23f), status, Muted, GameFont.Tiny);
  r.yMin += 26f;
  if (filtered.Count == 0) {
   if (!mapRequired || VisibleMap != null)
    Label(new Rect(r.x, r.y + 8f, r.width, 32f), T("Dev.Empty"), Muted);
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
   if (i % 2 == 0) Widgets.DrawBoxSolid(row, Panel);
   Widgets.DrawHighlightIfMouseover(row);
   float width = Mathf.Min(126f, row.width * 0.38f);
   Label(new Rect(9f, row.y + 2f, row.width - width - 24f, 22f), def.LabelCap, Color.white);
   Label(new Rect(9f, row.y + 23f, row.width - width - 24f, 16f), def.defName, Muted, GameFont.Tiny);
   TooltipHandler.TipRegion(new Rect(0f, row.y, row.width - width - 12f, row.height), def.LabelCap + "\n" + def.defName);
   if (Button(new Rect(row.xMax - width - 7f, row.y + 6f, width, 30f), action(def),
    enabled: enabled && (available == null || available(def)))) pick(def);
  }
  Widgets.EndScrollView();
 }

 void QuantityBar(Rect r) {
  Label(new Rect(r.x, r.y, r.width - 199f, 28f), T("Dev.Count"), Muted);
  Text.Font = GameFont.Small;
  var input = new Rect(r.xMax - 196f, r.y, 58f, 28f);
  countText = Widgets.TextField(input, countText, 5);
  TooltipHandler.TipRegion(input, T("Dev.CountTip"));
  int[] presets = { 1, 75, 300 };
  for (int i = 0; i < presets.Length; i++) {
   string value = presets[i].ToString();
   if (Button(new Rect(input.xMax + 5f + i * 45f, r.y, 41f, 28f), value, countText == value)) countText = value;
  }
 }

 void PickThing(Def def) {
  int count = int.TryParse(countText, out int quantity) ? Mathf.Clamp(quantity, 1, 10000) : 1;
  countText = count.ToString();
  Aim(TargetingParameters.ForCell(), "Dev.PickCell", (t, map) => DevTools.SpawnThing((ThingDef)def, count, t.Cell, map));
 }

 void PickPawn(Def def) {
  int chosenFaction = faction;
  Aim(TargetingParameters.ForCell(), "Dev.PickCell", (t, map) => DevTools.SpawnPawn((PawnKindDef)def, chosenFaction, t.Cell, map));
 }

 void MapTools(Rect r) {
  bool enabled = VisibleMap != null && CanRun;
  Hint(new Rect(r.x, r.y, r.width, 43f), T(VisibleMap == null ? "Dev.NeedVisibleMap" : "Dev.MapHint"));
  Tool(r, 47f, "Dev.RestoreNeeds", "Dev.NeedsTip", enabled, () => TargetThing("needs", true));
  Tool(r, 89f, "Dev.Heal", "Dev.PickPawn", enabled, () => TargetThing("heal", true));
  Tool(r, 131f, "Dev.Repair", "Dev.PickThing", enabled, () => TargetThing("repair", false));
  Tool(r, 173f, "Dev.Extinguish", "Dev.FireTip", enabled, () =>
   Aim(TargetingParameters.ForCell(), "Dev.PickCell", (t, map) => DevTools.Extinguish(t.Cell, map)));
  Tool(r, 215f, "Dev.Teleport", "Dev.PickPawn", enabled, () =>
   Aim(TargetingParameters.ForPawns(), "Dev.PickPawn", (t, map) => {
    if (t.Thing is Pawn pawn)
     Aim(TargetingParameters.ForCell(), "Dev.PickCell", (to, destination) => {
      if (map == destination && pawn.MapHeld == destination) DevTools.Teleport(pawn, to.Cell);
     });
   }));
  var kill = new Rect(r.x, r.y + 270f, (r.width - 8f) / 2f, 35f);
  if (Button(kill, T("Dev.Kill"), enabled: enabled, danger: true)) TargetThing("kill", true, true);
  if (Button(new Rect(kill.xMax + 8f, kill.y, kill.width, kill.height), T("Dev.Destroy"), enabled: enabled, danger: true))
   TargetThing("destroy", false, true);
 }

 void TargetThing(string action, bool pawn, bool confirm = false) {
  var parms = pawn ? TargetingParameters.ForPawns() : new TargetingParameters {
   canTargetPawns = action == "destroy", canTargetBuildings = true, canTargetItems = true, canTargetPlants = true,
   mapObjectTargetsMustBeAutoAttackable = false
  };
  Aim(parms, pawn ? "Dev.PickPawn" : "Dev.PickThing", (t, map) => {
   if (t.Thing is not Thing thing) return;
   if (confirm) Confirm(thing.LabelCap, () => DevTools.OnTarget(action, thing), action == "kill" ? "Dev.ConfirmKill" : "Dev.ConfirmDestroy");
   else DevTools.OnTarget(action, thing);
  });
 }

 void Aim(TargetingParameters parms, string hint, Action<LocalTargetInfo, Map> picked) {
  var map = VisibleMap;
  if (map == null) return;
  expanded ??= windowRect;
  targetingHint = T(hint);
  closeOnCancel = false;
  windowRect = new Rect(12f, 46f, Mathf.Min(510f, UI.screenWidth - 24f), 78f);
  Find.Targeter.BeginTargeting(parms, t => {
   if (VisibleMap == map && t.Cell.InBounds(map)) picked(t, map);
  });
 }

 void Diagnostics(Rect r) {
  var map = Find.CurrentMap;
  string version = VersionControl.CurrentVersionStringWithRev;
  string tick = Find.TickManager.TicksGame.ToString();
  string mapId = map == null ? "—" : map.uniqueID.ToString();
  string mods = LoadedModManager.RunningModsListForReading.Count.ToString();
  Metric(new Rect(r.x, r.y, r.width, 31f), T("Dev.Tick"), tick);
  Metric(new Rect(r.x, r.y + 34f, r.width, 31f), T("Dev.MapId"), mapId);
  Metric(new Rect(r.x, r.y + 68f, r.width, 31f), T("Dev.Mods"), mods);
  Metric(new Rect(r.x, r.y + 102f, r.width, 31f), "RimWorld", version);
  var (desyncs, resyncs) = CoopLog.SyncCounts;
  string sync = Session.InCoopSession ? CoopUi.T("Dev.SyncCounts", desyncs, resyncs) : "—";
  Metric(new Rect(r.x, r.y + 136f, r.width, 31f), T("Dev.Sync"), sync);

  var inspect = new Rect(r.x, r.y + 179f, r.width, 34f);
  if (Button(inspect, T("Dev.Inspect"), enabled: VisibleMap != null)) {
   copied = false;
   Aim(new TargetingParameters {
    canTargetPawns = true, canTargetBuildings = true, canTargetItems = true, canTargetPlants = true,
    mapObjectTargetsMustBeAutoAttackable = false
   }, "Dev.PickThing", (target, _) => inspected = target.Thing);
  }

  string? objectInfo = inspected != null && !inspected.Destroyed
   ? inspected.def.defName + "  #" + inspected.thingIDNumber + "  ·  " + inspected.PositionHeld
    + "  ·  " + T("Dev.MapId") + " " + (inspected.MapHeld?.uniqueID.ToString() ?? "—")
   : null;
  var details = new Rect(r.x, r.y + 216f, r.width, 24f);
  Label(details, objectInfo ?? T("Dev.InspectHint"), Muted, GameFont.Tiny);
  if (objectInfo != null) TooltipHandler.TipRegion(details, objectInfo);

  if (Button(new Rect(r.x, r.y + 253f, r.width, 36f), T(copied ? "Dev.ReportCopied" : "Dev.CopyReport"))) {
   GUIUtility.systemCopyBuffer = string.Join("\n", new[] {
    "RimCoop — " + Role, "RimWorld " + version, "RimCoop " + T("Dev.Protocol") + " " + Wire.Version,
    T("Dev.Tick") + " " + tick, T("Dev.MapId") + " " + mapId, T("Dev.Mods") + " " + mods,
    T("Dev.Sync") + " " + sync, objectInfo ?? ""
   }).TrimEnd();
   copied = true;
  }
 }

 void ScrollPage(Rect r, float height, Action<Rect> draw) {
  if (r.height >= height) { draw(r); return; }
  var inner = new Rect(0f, 0f, r.width - 16f, height);
  Widgets.BeginScrollView(r, ref scroll, inner);
  draw(inner);
  Widgets.EndScrollView();
 }

 static void Metric(Rect r, string key, string value) {
  Widgets.DrawBoxSolid(r, Panel);
  Label(new Rect(r.x + 9f, r.y, r.width * 0.46f - 10f, r.height), key, Muted);
  Label(new Rect(r.x + r.width * 0.46f, r.y, r.width * 0.54f - 10f, r.height), value, Accent);
 }

 static void Tool(Rect r, float y, string title, string tip, bool enabled, Action action) {
  var row = new Rect(r.x, r.y + y, r.width, 35f);
  if (Button(row, T(title), enabled: enabled, left: true)) action();
  TooltipHandler.TipRegion(row, T(tip));
 }

 static void Confirm(string label, Action run, string key = "Dev.Confirm") =>
  Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(CoopUi.T(key, label), run, true));

 static Rect Below(Rect r, float height) { r.yMin += height; return r; }

 static void Hint(Rect r, string value) {
  Text.WordWrap = true;
  Text.Font = GameFont.Tiny;
  GUI.color = Muted;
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

 static bool Button(Rect r, string text, bool selected = false, bool enabled = true, bool left = false, bool danger = false) {
  bool hover = enabled && Mouse.IsOver(r);
  Widgets.DrawBoxSolid(r, !enabled ? Panel : selected ? Selected : hover ? Line : left ? Panel : Control);
  if (selected) Widgets.DrawBoxSolid(new Rect(r.x, r.y, 2f, r.height), Accent);
  Text.Anchor = left ? TextAnchor.MiddleLeft : TextAnchor.MiddleCenter;
  Label(r.ContractedBy(8f, 0f), text, !enabled ? Muted : danger ? CoopUi.Bad : selected ? Accent : Color.white);
  Text.Anchor = TextAnchor.MiddleLeft;
  if (Text.CalcSize(text).x > r.width - 16f) TooltipHandler.TipRegion(r, text);
  return enabled && Widgets.ButtonInvisible(r, doMouseoverSound: true);
 }
}
}
