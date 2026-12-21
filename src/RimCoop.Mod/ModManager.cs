using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// What RimCoop adds to the game's mod window: a search over names, authors, ids and descriptions that says what
/// answered, filters, sorting of the disabled list, actions on several selected mods and preview pictures in the rows.
/// The enabled list is never re-sorted: its order is the load order.
/// </summary>
internal static class ModManager {
 static readonly FieldInfo? Dirty = AccessTools.Field(typeof(Page_ModsConfig), "modListsDirty");
 static readonly FieldInfo? Filter = AccessTools.Field(typeof(Page_ModsConfig), "filter");
 static readonly FieldInfo? Selected = AccessTools.Field(typeof(Page_ModsConfig), "selectedMods");
 static readonly FieldInfo? Primary = AccessTools.Field(typeof(Page_ModsConfig), "primarySelectedMod");
 static readonly FieldInfo? ActiveAll = AccessTools.Field(typeof(Page_ModsConfig), "activeModListOrderCached");
 static readonly FieldInfo? InactiveAll = AccessTools.Field(typeof(Page_ModsConfig), "inactiveModListOrderCached");
 static readonly FieldInfo? ActiveShown = AccessTools.Field(typeof(Page_ModsConfig), "filteredActiveModListOrderCached");
 static readonly FieldInfo? InactiveShown = AccessTools.Field(typeof(Page_ModsConfig), "filteredInactiveModListOrderCached");
 static readonly FieldInfo? Warnings = AccessTools.Field(typeof(Page_ModsConfig), "modWarningsCached");
 static readonly MethodInfo? TryEnable = AccessTools.Method(typeof(Page_ModsConfig), "TrySetModActive");
 static readonly MethodInfo? Unsubscribe = AccessTools.Method(typeof(Page_ModsConfig), "UnsubscribeMods");

 static string T(string key) => CoopUi.T("ModList." + key);
 static string T(string key, NamedArgument a) => CoopUi.T("ModList." + key, a);

 internal static bool Needed(ModMetaData m) => m.IsCoreMod || Is(m, "brrainz.harmony") || Is(m, "stickeers.rimcoop");
 static bool Is(ModMetaData m, string id) => string.Equals(m.PackageIdNonUnique, id, StringComparison.OrdinalIgnoreCase);

 // ---- search, filters, sorting ----

 static readonly Dictionary<ModMetaData, ModSearchDoc> docs = new Dictionary<ModMetaData, ModSearchDoc>();
 static readonly Dictionary<ModMetaData, ModSearchHit> hits = new Dictionary<ModMetaData, ModSearchHit>();
 static readonly Dictionary<ModMetaData, bool> code = new Dictionary<ModMetaData, bool>();

 enum Show { Favorite, Workshop, Local, Official, Problems, Duplicates, OtherVersion, Recent, WithCode, WithoutCode, Marked, Unmarked }
 static readonly HashSet<Show> filters = new HashSet<Show>();
 enum Order { Default, Name, Author, Added, Updated }
 static Order Sorting => (Order)Mathf.Clamp(RimCoopSettings.Current.modSort, 0, (int)Order.Updated);

 static readonly Show[] chips = { Show.Favorite, Show.Workshop, Show.Local, Show.Problems, Show.Duplicates, Show.Recent, Show.Marked };
 // Ids installed more than once: a local copy beside the Workshop one.
 static readonly HashSet<string> twice = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
 static readonly Dictionary<Show, int> counts = new Dictionary<Show, int>();
 static int total;

 static void Count(List<ModMetaData> all) {
  total = all.Count;
  twice.Clear();
  foreach (var copies in all.GroupBy(m => m.PackageIdNonUnique, StringComparer.OrdinalIgnoreCase)) if (copies.Count() > 1) twice.Add(copies.Key);
  foreach (var show in chips) counts[show] = all.Count(m => Is(m, show));
 }

 static ModSearchDoc Doc(ModMetaData m) {
  if (!docs.TryGetValue(m, out var doc)) docs[m] = doc = new ModSearchDoc(m.Name, m.AuthorsString, m.PackageIdPlayerFacing, m.Description,
   string.Join(" ", m.Dependencies.Select(d => d.displayName + " " + d.packageId)), ModNotes.Tags(m) + " " + ModNotes.Note(m));
  return doc;
 }

 static readonly ModSearchField[] SearchFields = { ModSearchField.Name, ModSearchField.Tag, ModSearchField.Dependency, ModSearchField.Author, ModSearchField.PackageId, ModSearchField.Description };

 internal static string FieldNames(ModSearchField fields) => string.Join(", ",
  SearchFields
   .Where(f => (fields & f) != 0).Select(f => T("Field." + f)));

 static bool HasCode(ModMetaData m) {
  if (code.TryGetValue(m, out bool has)) return has;
  try { has = m.RootDir.EnumerateFiles("*.dll", SearchOption.AllDirectories).Any(f => f.Directory?.Name == "Assemblies"); } catch { has = false; }
  return code[m] = has;
 }

 static DateTime Added(ModMetaData m) { try { return m.RootDir.CreationTimeUtc; } catch { return DateTime.MinValue; } }
 static DateTime Updated(ModMetaData m) {
  try {
   var about = new FileInfo(Path.Combine(m.RootDir.FullName, "About", "About.xml"));
   var dir = m.RootDir.LastWriteTimeUtc;
   return about.Exists && about.LastWriteTimeUtc > dir ? about.LastWriteTimeUtc : dir;
  } catch { return DateTime.MinValue; }
 }

 static bool Problem(ModMetaData m) => !m.VersionCompatible || m.Active && Warnings?.GetValue(null) is Dictionary<string, string> w && w.TryGetValue(m.PackageId, out var text) && !text.NullOrEmpty();

 static bool Is(ModMetaData m, Show show) => show switch {
  Show.Favorite => ModNotes.Favorite(m),
  Show.Workshop => !m.Official && m.Source == ContentSource.SteamWorkshop,
  Show.Local => !m.Official && m.Source != ContentSource.SteamWorkshop,
  Show.Problems => Problem(m),
  Show.Duplicates => twice.Contains(m.PackageIdNonUnique),
  Show.Recent => !m.Official && Added(m) >= DateTime.UtcNow.AddDays(-7),
  Show.Marked => ModHooks.Compat?.Invoke(m) != null,
  _ => false,
 };

 static bool Passes(ModMetaData m) {
  if (filters.Count == 0) return true;
  // Sources add to each other; every other filter narrows.
  bool anySource = filters.Contains(Show.Workshop) || filters.Contains(Show.Local) || filters.Contains(Show.Official);
  if (anySource && !filters.Contains(m.Official ? Show.Official : m.Source == ContentSource.SteamWorkshop ? Show.Workshop : Show.Local)) return false;
  if (filters.Contains(Show.Favorite) && !ModNotes.Favorite(m)) return false;
  if (filters.Contains(Show.Problems) && !Problem(m)) return false;
  if (filters.Contains(Show.Duplicates) && !twice.Contains(m.PackageIdNonUnique)) return false;
  if (filters.Contains(Show.OtherVersion) && m.VersionCompatible) return false;
  if (filters.Contains(Show.Recent) && (m.Official || Added(m) < DateTime.UtcNow.AddDays(-7))) return false;
  if (filters.Contains(Show.WithCode) && !HasCode(m)) return false;
  if (filters.Contains(Show.WithoutCode) && HasCode(m)) return false;
  if (filters.Contains(Show.Marked) && ModHooks.Compat?.Invoke(m) == null) return false;
  if (filters.Contains(Show.Unmarked) && (m.Official || ModHooks.Compat?.Invoke(m) != null)) return false;
  return true;
 }

 /// <summary>Fills the page's two visible lists in place of its own name filter.</summary>
 [HarmonyPatch(typeof(Page_ModsConfig), "ModListsInOrder")]
 static class Lists {
  static void Prefix(Page_ModsConfig __instance, out bool __state) => __state = Dirty?.GetValue(__instance) is bool dirty && dirty;

  static void Postfix(Page_ModsConfig __instance, bool __state) {
   if (!__state) return;
   if (ModClassic.On) { hits.Clear(); return; }
   if (!(ActiveAll?.GetValue(null) is List<ModMetaData> active) || !(InactiveAll?.GetValue(null) is List<ModMetaData> inactive)) return;
   if (!(ActiveShown?.GetValue(null) is List<ModMetaData> activeShown) || !(InactiveShown?.GetValue(null) is List<ModMetaData> inactiveShown)) return;
   var search = new ModSearch(Filter?.GetValue(__instance) as string);
   hits.Clear();
   bool Visible(ModMetaData m) {
    if (!Passes(m)) return false;
    if (search.Empty) return true;
    if (!search.Match(Doc(m), out var hit)) return false;
    if (hit.Fields != ModSearchField.None) hits[m] = hit;
    return true;
   }
   Count(active.Concat(inactive).ToList());
   activeShown.Clear();
   activeShown.AddRange(active.Where(Visible));
   var rest = inactive.Where(Visible);
   var by = StringComparer.CurrentCultureIgnoreCase;
   // While searching the best answers come first.
   if (hits.Count > 0) rest = rest.OrderByDescending(m => hits.TryGetValue(m, out var h) ? h.Score : 0);
   else if (Sorting == Order.Name) rest = rest.OrderBy(m => m.Name, by);
   else if (Sorting == Order.Author) rest = rest.OrderBy(m => m.AuthorsString, by).ThenBy(m => m.Name, by);
   else if (Sorting == Order.Added) rest = rest.OrderByDescending(Added);
   else if (Sorting == Order.Updated) rest = rest.OrderByDescending(Updated);
   var sorted = rest.ToList();
   inactiveShown.Clear();
   inactiveShown.AddRange(sorted);
   // A mod the lists no longer show must not be changed by a group action.
   if (Selected?.GetValue(__instance) is List<ModMetaData> selected) selected.RemoveAll(m => !activeShown.Contains(m) && !inactiveShown.Contains(m));
  }
 }

 /// <summary>Shift selection counts rows of the list as it is shown.</summary>
 [HarmonyPatch(typeof(Page_ModsConfig), "GetModIndex")]
 static class Index {
  static void Postfix(ModMetaData mod, ref int __result) {
   if (mod != null && !mod.Active && InactiveShown?.GetValue(null) is List<ModMetaData> shown) __result = shown.IndexOf(mod);
  }
 }

 /// <summary>
 /// Several mods are chosen only while Ctrl or Command (one by one) or Shift (a run) is down at the click itself.
 /// The game asks the keyboard's state, where a Mac keeps a key "held" after switching desktops or away from the
 /// game, and every click then added to the group. The calls are replaced where they are made: the game's two
 /// properties are small enough for Mono to inline, and a patch on them is never reached.
 /// </summary>
 [HarmonyPatch]
 static class KeysAtClick {
  static IEnumerable<MethodBase> TargetMethods() => new[] { "DoModRow", "DoWindowContents" }.Select(n => (MethodBase)AccessTools.Method(typeof(Page_ModsConfig), n));
  static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) {
   var control = AccessTools.PropertyGetter(typeof(Page_ModsConfig), "ControlIsHeld");
   var shift = AccessTools.PropertyGetter(typeof(Page_ModsConfig), "ShiftIsHeld");
   foreach (var instruction in code) {
    var ours = instruction.operand is MethodInfo called ? called == control ? nameof(Control) : called == shift ? nameof(Shift) : null : null;
    if (ours != null) {
     instruction.opcode = OpCodes.Call;
     instruction.operand = AccessTools.Method(typeof(KeysAtClick), ours);
    }
    yield return instruction;
   }
  }
  static bool Control(Page_ModsConfig page) => Event.current is { } e && (e.control || e.command);
  static bool Shift(Page_ModsConfig page) => Event.current is { } e && e.shift;
 }

 [HarmonyPatch(typeof(Page_ModsConfig), "PreOpen")]
 static class Opened {
  static readonly FieldInfo Drawing = AccessTools.Field(typeof(Window), "windowDrawing");
  static void Prefix(Page_ModsConfig __instance) {
   filters.Clear(); hits.Clear(); docs.Clear(); code.Clear();
   if (Drawing?.GetValue(__instance) is IWindowDrawing game && game is not ModFrame) Drawing.SetValue(__instance, new ModFrame(game));
  }
 }

 [HarmonyPatch(typeof(Page_ModsConfig), "PostClose")]
 static class Closed {
  static void Postfix() { docs.Clear(); ModThumbnails.Clear(); }
 }

 static void Changed(Page_ModsConfig page) => Dirty?.SetValue(page, true);

 /// <summary>Reads the installed mods again, for what Steam has downloaded since the window was opened.</summary>
 internal static void Refresh(Page_ModsConfig page) {
  int before = ModLister.AllInstalledMods.Count();
  string? chosen = (Primary?.GetValue(page) as ModMetaData)?.PackageId;
  AccessTools.Method(typeof(Verse.Steam.WorkshopItems), "RebuildItemsList")?.Invoke(null, null);
  ModLister.RebuildModList();
  (Selected?.GetValue(page) as List<ModMetaData>)?.Clear();
  Primary?.SetValue(page, ModLister.AllInstalledMods.FirstOrDefault(m => m.PackageId == chosen) ?? ModLister.AllInstalledMods.FirstOrDefault(m => m.Active));
  docs.Clear(); hits.Clear(); code.Clear(); ModThumbnails.Clear();
  Changed(page);
  AccessTools.Method(typeof(Page_ModsConfig), "RecacheSelectedModInfo")?.Invoke(page, null);
  int added = ModLister.AllInstalledMods.Count() - before;
  Messages.Message(added > 0 ? T("Refreshed", added.ToString()) : T("RefreshedNone"), MessageTypeDefOf.NeutralEvent, false);
 }

 /// <summary>A header button as wide as its words, placed left of "right"; moves "right" past it.</summary>
 internal static Rect HeaderButton(ref float right, float top, string label) {
  var font = Verse.Text.Font;
  Verse.Text.Font = GameFont.Small;
  float width = Verse.Text.CalcSize(label).x + 28f;
  Verse.Text.Font = font;
  right -= width;
  var r = new Rect(right, top, width, 34f);
  right -= 6f;
  return r;
 }

 /// <summary>The look of the lists and the actions on many mods, each a menu at the right of the header.</summary>
 internal static void Toolbar(Page_ModsConfig page, ref float right, float top, Action disableAll) {
  var actions = HeaderButton(ref right, top, T("Actions"));
  if (ModTheme.Flat(actions, T("Actions"))) {
   void Take(FieldInfo? list) {
    if (!(Selected?.GetValue(page) is List<ModMetaData> selected) || !(list?.GetValue(null) is List<ModMetaData> shown) || shown.Count == 0) return;
    selected.Clear();
    selected.AddRange(shown.Where(m => !m.Official));
    if (selected.Count > 0) Primary?.SetValue(page, selected[0]);
   }
   var start = ModLastStart.Previous;
   Find.WindowStack.Add(new FloatMenu(new List<FloatMenuOption> {
    // Disabled when every remembered start had the list that is shown now.
    new FloatMenuOption(start is { } s ? T("Restore", s.When) : T("RestoreNone"), start == null ? null : () => ModLastStart.Restore(page)),
    new FloatMenuOption(T("SelectDisabled"), () => Take(InactiveShown)),
    new FloatMenuOption(T("SelectEnabled"), () => Take(ActiveShown)),
    new FloatMenuOption(T("SelectNone"), () => (Selected?.GetValue(page) as List<ModMetaData>)?.Clear()),
    new FloatMenuOption(T("DisableAll"), disableAll),
   }));
  }
  TooltipHandler.TipRegion(actions, T("SelectTip"));

  var view = HeaderButton(ref right, top, T("View"));
  if (ModTheme.Flat(view, T("View"))) {
   var menu = new List<FloatMenuOption>();
   foreach (Order order in Enum.GetValues(typeof(Order))) {
    var chosen = order;
    menu.Add(new FloatMenuOption(Mark(order == Sorting) + T("Order." + order), () => { RimCoopSettings.Current.modSort = (int)chosen; Save(); Changed(page); }));
   }
   bool previews = RimCoopSettings.Current.modPreviews;
   menu.Add(new FloatMenuOption(T(previews ? "PreviewsOn" : "PreviewsOff"), () => { RimCoopSettings.Current.modPreviews = !previews; Save(); }));
   menu.Add(new FloatMenuOption(Mark(Compact) + T("Compact"), () => { RimCoopSettings.Current.modCompact = !Compact; Save(); }));
   for (int style = 0; style < 3; style++) {
    int chosen = style;
    menu.Add(new FloatMenuOption(Mark(style == ModClassic.Style) + ModClassic.StyleLabel(style), () => ModClassic.SetStyle(chosen)));
   }
   Find.WindowStack.Add(new FloatMenu(menu));
  }
  TooltipHandler.TipRegion(view, T("SortTip"));
 }

 /// <summary>The filters as a row of buttons with their counts; the rarer ones are behind the last one.</summary>
 internal static void Chips(Page_ModsConfig page, Rect r) {
  float x = r.x;
  bool Chip(string label, bool on) {
   float width = Verse.Text.CalcSize(label).x + 28f;
   var box = new Rect(x, r.y, width, r.height);
   x += width + 6f;
   return box.xMax <= r.xMax && ModTheme.Flat(box, label, on, true, on ? null : ModTheme.Muted, r.height / 2f);
  }
  Verse.Text.Font = GameFont.Small;
  if (Chip(T("All", total.ToString()), filters.Count == 0)) { filters.Clear(); Changed(page); }
  foreach (var show in chips) {
   counts.TryGetValue(show, out int count);
   // A filter that would show nothing is not offered.
   if (show == Show.Marked && ModHooks.Compat == null || count == 0 && !filters.Contains(show)) continue;
   if (Chip(T("Chip." + show, count.ToString()), filters.Contains(show))) { if (!filters.Remove(show)) filters.Add(show); Changed(page); }
  }
  int other = filters.Count(f => !chips.Contains(f));
  if (Chip(other == 0 ? T("More") : T("MoreOn", other.ToString()), other > 0)) {
   var menu = new List<FloatMenuOption>();
   foreach (Show show in Enum.GetValues(typeof(Show))) {
    if (chips.Contains(show) || show == Show.Unmarked && ModHooks.Compat == null) continue;
    var chosen = show;
    menu.Add(new FloatMenuOption(Mark(filters.Contains(show)) + T("Show." + show), () => { if (!filters.Remove(chosen)) filters.Add(chosen); Changed(page); }));
   }
   Find.WindowStack.Add(new FloatMenu(menu));
  }
 }

 static string Mark(bool on) => on ? "✓ " : "    ";
 static void Save() { try { RimCoopSettings.Current.Write(); } catch (Exception e) { Log.Warning("[RimCoop] Could not save the mod window settings: " + e.Message); } }

 // ---- rows ----

 // The game keeps 28 points for its folder or star icon, which the cards leave out.
 const float PlainRow = 26f, CardRow = 60f, CompactRow = 32f, CompactThumb = 46f, ThumbWidth = 86f, NumberWidth = 26f, GameIcon = 28f;
 static bool Compact => RimCoopSettings.Current.modCompact;
 static float RowHeight() => ModClassic.On ? PlainRow : Compact ? CompactRow : CardRow;

 [HarmonyPatch]
 static class Heights {
  static IEnumerable<MethodBase> TargetMethods() => new[] { "DoWindowContents", "DoModList", "DoDraggedMods" }.Select(n => (MethodBase)AccessTools.Method(typeof(Page_ModsConfig), n));
  static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) {
   foreach (var instruction in code) {
    if (instruction.opcode == OpCodes.Ldc_R4 && instruction.operand is float value && value == PlainRow) {
     instruction.opcode = OpCodes.Call;
     instruction.operand = AccessTools.Method(typeof(ModManager), nameof(RowHeight));
    }
    yield return instruction;
   }
  }
 }

 /// <summary>The colour of the stripe at a card's edge: what matters about the mod at a glance.</summary>
 static Color? Stripe(ModMetaData mod) {
  if (!mod.VersionCompatible) return ModTheme.Red;
  if (Problem(mod)) return ModTheme.Amber;
  if (ModHooks.Compat?.Invoke(mod) is (var status, var color) && (status == ModCompatStatus.Native || status == ModCompatStatus.Limited || status == ModCompatStatus.CodeOnly)) return color;
  return null;
 }

 static string Under(ModMetaData mod) {
  if (!mod.VersionCompatible && mod.SupportedVersionsReadOnly.Count > 0)
   return T("OnlyFor", string.Join(", ", mod.SupportedVersionsReadOnly.Select(v => v.Major + "." + v.Minor))) + " · " + mod.AuthorsString;
  return mod.AuthorsString;
 }

 /// <summary>A row is a card: stripe, load number, picture, then the game's name line with the author under it.</summary>
 [HarmonyPatch(typeof(Page_ModsConfig), "DoModRow")]
 static class Row {
  const float TagWidth = 74f, BadgeColumn = 46f, SourceIcon = 24f;
  // The card being drawn, for the marks the game puts under the name.
  static Rect drawing;
  // Where this card's source icon goes (Steam or a folder): before the author, or at the end of a compact card.
  static Rect source;

  static void Prefix(Page_ModsConfig __instance, ref Rect r, ModMetaData mod, out (Rect Card, float Text) __state) {
   __state = (r, r.x);
   if (mod == null) return;
   if (ModClassic.On) { if (ModHooks.RowBadge != null) r.width -= BadgeColumn; return; }
   var card = drawing = new Rect(r.x, r.y + 2f, r.width, r.height - 4f);
   ModTheme.Fill(card, ModTheme.Card);
   var stripe = Stripe(mod);
   if (stripe != null) Widgets.DrawBoxSolid(new Rect(card.x, card.y + 6f, 3f, card.height - 12f), stripe.Value);
   // The tag's column is the same on every card: names end before it and nothing pushes it around.
   if (ModHooks.RowBadge != null) r.width -= BadgeColumn;
   r.xMin += 6f;
   if (mod.Active && ActiveAll?.GetValue(null) is List<ModMetaData> order) {
    var font = Verse.Text.Font; var anchor = Verse.Text.Anchor; var color = GUI.color;
    Verse.Text.Font = GameFont.Tiny; Verse.Text.Anchor = TextAnchor.MiddleCenter; GUI.color = ModTheme.Muted;
    Widgets.Label(new Rect(r.x, r.y, NumberWidth, r.height), (order.IndexOf(mod) + 1).ToString());
    Verse.Text.Font = font; Verse.Text.Anchor = anchor; GUI.color = color;
    r.xMin += NumberWidth;
   }
   if (RimCoopSettings.Current.modPreviews) {
    var thumb = Compact ? new Rect(r.x, r.y + 3f, CompactThumb, r.height - 6f) : new Rect(r.x, r.y + 6f, ThumbWidth, r.height - 12f);
    ModThumbnails.Draw(thumb, mod);
    if (ModNotes.Favorite(mod)) Star(new Rect(thumb.x, thumb.y, 18f, 18f));
    if (Widgets.ButtonInvisible(thumb)) ClickPicture(__instance, mod);
    r.xMin += thumb.width + 8f;
   } else if (ModNotes.Favorite(mod)) { Star(new Rect(r.x, r.y + (r.height - 18f) / 2f, 18f, 18f)); r.xMin += 22f; }
   __state.Text = r.x;
   float right = card.xMax - (ModHooks.RowBadge != null ? BadgeColumn : 4f);
   source = Compact ? new Rect(right - SourceIcon - 2f, card.center.y - SourceIcon / 2f, SourceIcon, SourceIcon)
    : new Rect(r.x, card.y + 30f, SourceIcon, SourceIcon);
   if (!Compact) __state.Text += SourceIcon + 4f;
   else r.width -= SourceIcon + 4f;
   r.xMin -= GameIcon;
   // A compact card has one line, so the search's tag stands beside the name.
   if (Compact && hits.ContainsKey(mod)) { r.width -= TagWidth; source.x -= TagWidth; }
  }

  static void Star(Rect r) {
   var font = Verse.Text.Font; var anchor = Verse.Text.Anchor; var color = GUI.color;
   ModTheme.Fill(r, ModTheme.Amber, 4f);
   Verse.Text.Font = GameFont.Small; Verse.Text.Anchor = TextAnchor.MiddleCenter; GUI.color = ModTheme.OnAmber;
   Widgets.Label(r, "★");
   Verse.Text.Font = font; Verse.Text.Anchor = anchor; GUI.color = color;
  }

  // The picture is outside the game's clickable line: it selects the same way.
  static void ClickPicture(Page_ModsConfig page, ModMetaData mod) {
   var e = Event.current;
   if ((e.control || e.command) && Selected?.GetValue(page) is List<ModMetaData> selected && selected.All(m => m.Active == mod.Active)) {
    if (!selected.Remove(mod)) { selected.Add(mod); Primary?.SetValue(page, mod); }
    else if (selected.Count > 0) Primary?.SetValue(page, selected[0]);
    else selected.Add(mod);
    return;
   }
   AccessTools.Method(typeof(Page_ModsConfig), "SelectMod")?.Invoke(page, new object[] { mod });
  }

  static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) {
   foreach (var instruction in code) {
    if (instruction.operand is MethodInfo called) {
     if (called == AccessTools.Method(typeof(Widgets), nameof(Widgets.Label), new[] { typeof(Rect), typeof(string) })) instruction.operand = AccessTools.Method(typeof(Row), nameof(Name));
     else if (called.DeclaringType == typeof(Widgets) && called.Name == "LabelWithIcon") instruction.operand = AccessTools.Method(typeof(Row), nameof(NameWithIcon));
     else if (called.DeclaringType == typeof(ContentSourceUtility) && called.Name == "DrawContentSource") instruction.operand = AccessTools.Method(typeof(Row), nameof(NoIcon));
     else if (called.DeclaringType == typeof(Widgets) && called.Name == "DrawLightHighlight") instruction.operand = AccessTools.Method(typeof(Row), nameof(NoStripes));
     else if (called.DeclaringType == typeof(Widgets) && called.Name == "DrawHighlightSelected") instruction.operand = AccessTools.Method(typeof(Row), nameof(Chosen));
     else if (called.DeclaringType == typeof(Widgets) && called.Name == "DrawHighlightIfMouseover") instruction.operand = AccessTools.Method(typeof(Row), nameof(Pointed));
    }
    yield return instruction;
   }
  }

  // The game's name line moves to the upper half of the card; names of disabled mods stay readable.
  static Rect Upper(Rect r) {
   if (GUI.color == Color.grey) GUI.color = new Color(0.78f, 0.76f, 0.72f);
   else if (GUI.color == Color.white) GUI.color = ModTheme.Text;
   return Compact ? new Rect(r.x, r.y + (r.height - 24f) / 2f, r.width, 24f) : new Rect(r.x, r.y + 7f, r.width, 26f);
  }
  static int NameSize => Compact ? 16 : 18;
  // Larger than the game's small print; the name is cut again to fit at this size.
  static void Large(Rect r, string label, Action<string> draw) {
   var style = Verse.Text.CurFontStyle;
   int size = style.fontSize; bool wrap = Verse.Text.WordWrap;
   style.fontSize = NameSize; Verse.Text.WordWrap = false;
   while (label.Length > 4 && Verse.Text.CalcSize(label).x > r.width) label = label.Substring(0, label.Length - 4).TrimEnd('.', ' ') + "...";
   draw(label);
   style.fontSize = size; Verse.Text.WordWrap = wrap;
  }
  static void Name(Rect r, string label) { if (ModClassic.On) { Widgets.Label(r, label); return; } var line = Upper(r); Large(line, label, text => Widgets.Label(line, text)); }
  static void NameWithIcon(Rect r, string label, Texture2D icon, float scale) { if (ModClassic.On) { Widgets.LabelWithIcon(r, label, icon, scale); return; } var line = Upper(r); Large(new Rect(line.x, line.y, line.width - 22f, line.height), label, text => Widgets.LabelWithIcon(line, text, icon, scale)); }
  // The game's own icon (its tooltip and click stay), moved from the left edge to its place on the card.
  static void NoIcon(Rect r, ContentSource from, Action clicked) {
   if (ModClassic.On) ContentSourceUtility.DrawContentSource(r, from, clicked);
   else ContentSourceUtility.DrawContentSource(source, from, clicked);
  }
  static void NoStripes(Rect r) { if (ModClassic.On) Widgets.DrawLightHighlight(r); }
  static void Chosen(Rect r) { if (ModClassic.On) Widgets.DrawHighlightSelected(r); else ModTheme.Fill(drawing, new Color(ModTheme.Amber.r, ModTheme.Amber.g, ModTheme.Amber.b, 0.2f)); }
  static void Pointed(Rect r) { if (ModClassic.On) Widgets.DrawHighlightIfMouseover(r); else if (Mouse.IsOver(drawing)) ModTheme.Fill(drawing, new Color(1f, 1f, 1f, 0.05f)); }

  static void Postfix((Rect Card, float Text) __state, ModMetaData mod) {
   if (mod == null) return;
   var row = __state.Card;
   if (ModClassic.On) { ModHooks.RowBadge?.Invoke(new Rect(row.x, row.y, row.width - 6f, row.height), mod); return; }
   var font = Verse.Text.Font; var anchor = Verse.Text.Anchor; var color = GUI.color; bool wrap = Verse.Text.WordWrap;
   bool hit = hits.TryGetValue(mod, out var found);
   Verse.Text.Font = GameFont.Small; Verse.Text.Anchor = TextAnchor.MiddleLeft; Verse.Text.WordWrap = false;
   GUI.color = ModTheme.Muted;
   float end = row.xMax - (ModHooks.RowBadge != null ? BadgeColumn : 4f);
   var under = new Rect(__state.Text, row.y + 31f, end - __state.Text - (hit ? TagWidth : 0f), 22f);
   if (Compact) {
    under = new Rect(row.x, row.y, end - row.x, row.height);
    TooltipHandler.TipRegion(under, Under(mod));
   } else Widgets.Label(under, Under(mod).Truncate(under.width));
   if (hit) {
    // The strongest answer is named in the row, all of them in the tooltip.
    var first = SearchFields.First(f => (found.Fields & f) != 0);
    Verse.Text.Anchor = TextAnchor.MiddleRight;
    GUI.color = ModTheme.Amber;
    Widgets.Label(new Rect(end - TagWidth, under.y, TagWidth, under.height), (found.Inexact ? "≈ " : "") + T("Tag." + first));
    TooltipHandler.TipRegion(row, () => {
     string tip = T("FoundBy", FieldNames(found.Fields));
     if ((found.Fields & ModSearchField.Author) != 0) tip += "\n" + T("Field.Author") + ": " + mod.AuthorsString;
     if (found.Snippet.Length > 0) tip += "\n\n" + found.Snippet;
     if (found.Inexact) tip += "\n\n" + T("Inexact");
     return tip;
    }, mod.GetHashCode() ^ 0x52434D53);
   }
   Verse.Text.Font = font; Verse.Text.Anchor = anchor; GUI.color = color; Verse.Text.WordWrap = wrap;
   ModHooks.RowBadge?.Invoke(new Rect(row.x, row.y, row.width - 6f, row.height), mod);
  }
 }

 // ---- the chosen mod ----

 /// <summary>
 /// The panel of the chosen mod, drawn anew: picture, name, author, badges, what is missing, the description, and
 /// the actions that are possible. Developer mode keeps the game's panel, which has the upload to the Workshop.
 /// </summary>
 [HarmonyPatch(typeof(Page_ModsConfig), "DoModInfo")]
 static class Details {
  static Vector2 scroll;
  static ModMetaData? shown;

  // Before other mods' panels: one that redraws the whole panel (as some authors' own pages do) would draw
  // over this window's layout, so it is skipped. RimCoop's verdict card takes its room before this.
  [HarmonyPriority(Priority.HigherThanNormal)]
  static bool Prefix(Page_ModsConfig __instance, Rect r, ModMetaData mod) {
   if (mod == null || ModClassic.On || ModClassic.Capturing) return true;
   if (mod != shown) { shown = mod; scroll = Vector2.zero; }
   var font = Verse.Text.Font; var anchor = Verse.Text.Anchor; var color = GUI.color; bool wrap = Verse.Text.WordWrap;
   Verse.Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white;
   Draw(__instance, r, mod);
   Verse.Text.Font = font; Verse.Text.Anchor = anchor; GUI.color = color; Verse.Text.WordWrap = wrap;
   return false;
  }

  static void Draw(Page_ModsConfig page, Rect r, ModMetaData mod) {
   float y = r.y;
   var picture = mod.PreviewImage;
   if (picture != null && picture.width > 0) {
    var box = new Rect(r.x, y, r.width, Mathf.Min(r.width * picture.height / picture.width, r.height * 0.3f));
    ModTheme.Fill(box, ModTheme.Head);
    GUI.color = Color.white;
    GUI.DrawTexture(box, picture, ScaleMode.ScaleToFit);
    y = box.yMax + 8f;
   }
   Verse.Text.Font = GameFont.Medium; Verse.Text.WordWrap = true; GUI.color = ModTheme.Text;
   float height = Verse.Text.CalcHeight(mod.Name, r.width);
   Widgets.Label(new Rect(r.x, y, r.width, height), mod.Name);
   y += height;
   Verse.Text.Font = GameFont.Small; GUI.color = ModTheme.Amber;
   string authors = mod.AuthorsString;
   if (!authors.NullOrEmpty()) { height = Verse.Text.CalcHeight(authors, r.width); Widgets.Label(new Rect(r.x, y, r.width, height), authors); y += height + 6f; }

   // Badges: where the mod is from, whether it is for this game, its own version.
   Verse.Text.Font = GameFont.Tiny; Verse.Text.WordWrap = false;
   float x = r.x;
   void Badge(string text, Color ink) {
    float width = Verse.Text.CalcSize(text).x + 18f;
    if (x + width > r.xMax && x > r.x) { x = r.x; y += 26f; }
    var box = new Rect(x, y, width, 22f);
    ModTheme.Fill(box, ModTheme.Card, 11f);
    Verse.Text.Anchor = TextAnchor.MiddleCenter; GUI.color = ink;
    Widgets.Label(box, text);
    Verse.Text.Anchor = TextAnchor.UpperLeft;
    x += width + 6f;
   }
   Badge(T(mod.Official ? "Source.Game" : mod.Source == ContentSource.SteamWorkshop ? "Source.Workshop" : "Source.Local"), ModTheme.Muted);
   var versions = string.Join(", ", mod.SupportedVersionsReadOnly.Select(v => v.Major + "." + v.Minor));
   if (!mod.Official && versions.Length > 0)
    Badge(mod.VersionCompatible ? "RimWorld " + VersionControl.CurrentMajor + "." + VersionControl.CurrentMinor : T("OnlyFor", versions), mod.VersionCompatible ? CoopUi.Good : ModTheme.Red);
   if (!mod.ModVersion.NullOrEmpty()) Badge("v " + mod.ModVersion, ModTheme.Muted);
   y += 26f;
   var id = new Rect(r.x, y, r.width, 18f);
   GUI.color = Mouse.IsOver(id) ? ModTheme.Text : ModTheme.Muted;
   Widgets.Label(id, mod.PackageId.Truncate(r.width));
   TooltipHandler.TipRegion(id, T("CopyId"));
   if (Widgets.ButtonInvisible(id)) GUIUtility.systemCopyBuffer = mod.PackageId;
   y += 24f;

   // The player's own marks.
   Verse.Text.Font = GameFont.Small; Verse.Text.WordWrap = false;
   bool favorite = ModNotes.Favorite(mod);
   float half = (r.width - 6f) / 2f;
   if (ModTheme.Flat(new Rect(r.x, y, half, 28f), T(favorite ? "Unfavorite" : "Favorite"), favorite)) { ModNotes.Toggle(mod); Changed(page); }
   if (ModTheme.Flat(new Rect(r.x + half + 6f, y, half, 28f), T("EditNotes"))) Find.WindowStack.Add(new ModNotes.Editor(mod, () => { docs.Remove(mod); Changed(page); }));
   y += 34f;
   string tags = ModNotes.Tags(mod), note = ModNotes.Note(mod);
   if (tags.Length + note.Length > 0) {
    string mine = (tags.Length > 0 ? "# " + tags : "") + (tags.Length > 0 && note.Length > 0 ? "\n" : "") + note;
    Verse.Text.Anchor = TextAnchor.UpperLeft; Verse.Text.WordWrap = true;
    float tall = Mathf.Min(Verse.Text.CalcHeight(mine, r.width - 16f) + 10f, 76f);
    var box = new Rect(r.x, y, r.width, tall);
    ModTheme.Fill(box, ModTheme.Card);
    GUI.color = ModTheme.Amber;
    Widgets.Label(box.ContractedBy(8f, 5f), mine);
    TooltipHandler.TipRegion(box, mine);
    y += tall + 4f;
   }
   Verse.Text.Font = GameFont.Small;

   // What stands in the way: the game's warnings, then what the mod needs and lacks (a click acts, as in the game).
   Verse.Text.WordWrap = true;
   if (Warnings?.GetValue(null) is Dictionary<string, string> all && mod.Active && all.TryGetValue(mod.PackageId, out var warning) && !warning.NullOrEmpty()) {
    height = Mathf.Min(Verse.Text.CalcHeight(warning, r.width - 16f) + 10f, 90f);
    var box = new Rect(r.x, y, r.width, height);
    ModTheme.Fill(box, new Color(ModTheme.Amber.r, ModTheme.Amber.g, ModTheme.Amber.b, 0.14f));
    GUI.color = ModTheme.Amber;
    Widgets.Label(box.ContractedBy(8f, 5f), warning);
    TooltipHandler.TipRegion(box, warning);
    y += height + 4f;
   }
   foreach (var need in mod.GetRequirements().Where(n => !n.IsSatisfied).Take(4)) {
    var box = new Rect(r.x, y, r.width, 26f);
    ModTheme.Fill(box, Mouse.IsOver(box) ? ModTheme.Hover : ModTheme.Card);
    GUI.color = ModTheme.Red; Verse.Text.Anchor = TextAnchor.MiddleLeft; Verse.Text.WordWrap = false;
    Widgets.Label(box.ContractedBy(8f, 0f), (need.RequirementTypeLabel + " " + (need.displayName ?? need.packageId)).Truncate(box.width - 16f));
    Verse.Text.Anchor = TextAnchor.UpperLeft;
    TooltipHandler.TipRegion(box, need.Tooltip);
    if (Widgets.ButtonInvisible(box)) need.OnClicked(page);
    y += 30f;
   }

   // The actions stand at the bottom; the description has what is left between.
   bool needed = Needed(mod), workshop = mod.Source == ContentSource.SteamWorkshop && !mod.Official;
   bool main = !mod.Active || !needed;
   // A local copy of an uploaded mod leads to its Workshop page too, as in the game.
   string url = workshop || (mod.OnSteamWorkshop && !mod.Official) ? "https://steamcommunity.com/sharedfiles/filedetails/?id=" + mod.GetPublishedFileId().m_PublishedFileId : mod.Url;
   var lacking = new List<ulong>(); var unknown = new List<string>();
   if (main && mod.Dependencies.Count > 0)
    (lacking, unknown) = ModDependencies.Missing(mod, ModLister.AllInstalledMods.GroupBy(m => m.PackageIdNonUnique, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase));
   bool needs = lacking.Count + unknown.Count > 0;
   float bottom = r.yMax - (main ? 74f : 32f);

   Verse.Text.Font = GameFont.Small; Verse.Text.WordWrap = true; GUI.color = new Color(0.8f, 0.79f, 0.75f);
   var view = new Rect(r.x, y + 4f, r.width, bottom - (needs ? 38f : 0f) - y - 12f);
   if (view.height > 20f) {
    string text = mod.Description ?? "";
    if (text.Trim().Length == 0) { text = T("NoDescription"); GUI.color = ModTheme.Muted; }
    var inner = new Rect(0f, 0f, view.width - 18f, Verse.Text.CalcHeight(text, view.width - 18f));
    Widgets.BeginScrollView(view, ref scroll, inner);
    Widgets.Label(inner, text);
    Widgets.EndScrollView();
   }
   GUI.color = Color.white;

   if (main) {
    var box = new Rect(r.x, bottom, r.width, 36f);
    if (needs) {
     var fetch = new Rect(box.x, box.y - 38f, box.width, 32f);
     if (ModTheme.Flat(fetch, lacking.Count > 0 ? T("Fetch", lacking.Count.ToString()) : T("FetchNone"), false, lacking.Count > 0 && Verse.Steam.SteamManager.Initialized, ModTheme.Amber)) ModDependencies.Fetch(lacking);
     if (unknown.Count > 0) TooltipHandler.TipRegion(fetch, T("FetchUnknown", string.Join(", ", unknown)));
    }
    if (mod.Active) { if (ModTheme.Flat(box, T("DisableOne"), true)) { mod.Active = false; Changed(page); } }
    else if (ModTheme.Flat(box, T("EnableOne"), true)) Enable(page, new List<ModMetaData> { mod }, true);
   }
   var row = new List<(string Label, Color? Ink, Action Act)>();
   if (!url.NullOrEmpty() && url.StartsWith("https://", StringComparison.Ordinal)) row.Add((T("Page"), null, () => Application.OpenURL(url)));
   if (!mod.Official) row.Add((T("Folder"), null, () => Application.OpenURL(new Uri(mod.RootDir.FullName).AbsoluteUri)));
   if (workshop && !needed) row.Add((T("UnsubscribeOne"), ModTheme.Red, () => Unsubscribe?.Invoke(page, new object[] { new List<ModMetaData> { mod } })));
   if (!mod.Official) row.Add((T("Translations"), null, () => Find.WindowStack.Add(new ModTranslationWindow(mod))));
   // The game offers the upload only once Steam has said who the item's author is, and asks Steam at the first check.
   // Its own panel checks every frame; this one has to as well, or the first opening of the menu lacks the button.
   if (Prefs.DevMode && Verse.Steam.SteamManager.Initialized) mod.CanToUploadToWorkshop();
   // The game's menu: mod settings, its pages, and what other mods add there.
   bool website = url == mod.Url && !url.NullOrEmpty() && url.StartsWith("https://", StringComparison.Ordinal);
   var menu = ModClassic.Known(mod);
   if (menu is { Count: 1 }) row.Add((menu[0].Label, null, () => menu[0].action?.Invoke()));
   else if (menu == null || menu.Count > 1) row.Add((T("MoreActions"), null, () => ModClassic.MoreActions(page, mod, website)));
   float w = row.Count == 0 ? 0f : (r.width - 6f * (row.Count - 1)) / row.Count;
   for (int i = 0; i < row.Count; i++)
    if (ModTheme.Flat(new Rect(r.x + i * (w + 6f), r.yMax - 32f, w, 32f), row[i].Label, false, true, row[i].Ink)) row[i].Act();
   ModClassic.Peek(page, mod, website);
  }
 }

 // ---- several mods at once ----

 static Vector2 groupScroll;

 /// <summary>The chosen mod's panel shows the group's actions while several mods are selected.</summary>
 internal static bool GroupShown(Page_ModsConfig page) => Selected?.GetValue(page) is List<ModMetaData> selected && selected.Count > 1;

 internal static bool GroupOpen => Find.WindowStack?.WindowOfType<Page_ModsConfig>() is Page_ModsConfig page && GroupShown(page);

 [HarmonyPatch(typeof(Page_ModsConfig), "DoModInfo")]
 static class Group {
  [HarmonyPriority(Priority.High)]
  static bool Prefix(Page_ModsConfig __instance, Rect r) {
   if (ModClassic.On || ModClassic.Capturing || !GroupShown(__instance)) return true;
   DrawGroup(__instance, r);
   return false;
  }
 }

 static void DrawGroup(Page_ModsConfig page, Rect r) {
  if (!(Selected?.GetValue(page) is List<ModMetaData> selected)) return;
  var on = selected.Where(m => m.Active && !Needed(m)).ToList();
  var off = selected.Where(m => !m.Active).ToList();
  var workshop = selected.Where(m => m.Source == ContentSource.SteamWorkshop && !m.Official && !Needed(m)).ToList();

  var font = Text.Font; var wrap = Text.WordWrap;
  Text.Font = GameFont.Medium;
  Widgets.Label(new Rect(r.x, r.y, r.width, 32f), T("Selected", selected.Count.ToString()));
  Text.Font = GameFont.Small;
  float y = r.y + 36f, half = (r.width - 8f) / 2f;
  Rect Cell(int n) => new Rect(r.x + n % 2 * (half + 8f), y + n / 2 * 36f, half, 32f);

  if (CoopUi.PrimaryButton(Cell(0), T("Enable", off.Count.ToString()), off.Count > 0)) Enable(page, off, false);
  if (CoopUi.SecondaryButton(Cell(1), T("EnableDeps"), off.Count > 0)) Enable(page, off, true);
  TooltipHandler.TipRegion(Cell(1), T("EnableDepsTip"));
  if (CoopUi.SecondaryButton(Cell(2), T("Disable", on.Count.ToString()), on.Count > 0)) { foreach (var m in on) m.Active = false; Changed(page); }
  if (workshop.Count > 0) {
   if (CoopUi.DangerButton(Cell(3), T("Unsubscribe", workshop.Count.ToString()))) Unsubscribe?.Invoke(page, new object[] { workshop.ToList() });
  } else CoopUi.SecondaryButton(Cell(3), T("Unsubscribe", "0"), false);
  if (CoopUi.SecondaryButton(Cell(4), T("Copy"))) {
   GUIUtility.systemCopyBuffer = string.Join("\n", selected.Select(m => m.Name + (m.Source == ContentSource.SteamWorkshop
    ? " — https://steamcommunity.com/sharedfiles/filedetails/?id=" + m.GetPublishedFileId().m_PublishedFileId : " (" + m.PackageIdPlayerFacing + ")")));
   Messages.Message(T("Copied", selected.Count.ToString()), MessageTypeDefOf.NeutralEvent, false);
  }
  bool clear = CoopUi.SecondaryButton(Cell(5), T("SelectNone"));
  y += 3f * 36f + 8f;

  // The page's "save and close" button lies over the bottom of this area.
  var area = new Rect(r.x, y, r.width, r.yMax - 46f - y);
  var view = new Rect(0f, 0f, area.width - 16f, selected.Count * 26f);
  Widgets.BeginScrollView(area, ref groupScroll, view);
  ModMetaData? drop = null;
  Text.WordWrap = false;
  for (int i = 0; i < selected.Count; i++) {
   var line = new Rect(0f, i * 26f, view.width, 26f);
   if (line.yMax < groupScroll.y || line.y > groupScroll.y + area.height) continue;
   GUI.color = selected[i].Active ? Color.white : Color.grey;
   Widgets.Label(new Rect(line.x + 4f, line.y + 3f, line.width - 34f, 22f), selected[i].Name.Truncate(line.width - 34f));
   GUI.color = Color.white;
   if (Widgets.ButtonText(new Rect(line.xMax - 26f, line.y + 2f, 24f, 22f), "×")) drop = selected[i];
   Widgets.DrawHighlightIfMouseover(line);
  }
  Widgets.EndScrollView();
  Text.Font = font; Text.WordWrap = wrap;
  if (drop != null) selected.Remove(drop);
  if (clear) selected.Clear();
  // The panel stays on a mod that is still selected.
  if ((drop != null) && selected.Count > 0 && Primary?.GetValue(page) == drop) Primary.SetValue(page, selected[0]);
 }

 static void Enable(Page_ModsConfig page, List<ModMetaData> mods, bool withDependencies) {
  var installed = ModLister.AllInstalledMods.ToList();
  var seen = new HashSet<ModMetaData>();
  var missing = new List<string>();
  bool added = false;
  void One(ModMetaData mod) {
   if (!seen.Add(mod)) return;
   if (withDependencies)
    foreach (var need in mod.Dependencies) {
     if (need.IsSatisfied) continue;
     // Another mod may stand in for the required one (alternativePackageIds).
     var ids = new[] { need.packageId }.Concat(need.alternativePackageIds ?? Enumerable.Empty<string>()).ToList();
     var found = ids.Select(id => installed.FirstOrDefault(m => Is(m, id))).FirstOrDefault(m => m != null);
     if (found == null) missing.Add(need.displayName ?? need.packageId);
     else { if (!found.Active) added = true; One(found); }
    }
   if (!mod.Active) TryEnable?.Invoke(page, new object[] { mod });
  }
  foreach (var mod in mods) One(mod);
  if (added) ModsConfig.TrySortMods();
  if (missing.Count > 0) Messages.Message(T("Missing", string.Join(", ", missing.Distinct())), MessageTypeDefOf.CautionInput, false);
  Changed(page);
 }
}
}
