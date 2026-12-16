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

 enum Show { Workshop, Local, Official, Problems, OtherVersion, Recent, WithCode, WithoutCode, Marked, Unmarked }
 static readonly HashSet<Show> filters = new HashSet<Show>();
 enum Order { Default, Name, Author, Added, Updated }
 static Order Sorting => (Order)Mathf.Clamp(RimCoopSettings.Current.modSort, 0, (int)Order.Updated);

 static ModSearchDoc Doc(ModMetaData m) {
  if (!docs.TryGetValue(m, out var doc)) docs[m] = doc = new ModSearchDoc(m.Name, m.AuthorsString, m.PackageIdPlayerFacing, m.Description);
  return doc;
 }

 internal static string FieldNames(ModSearchField fields) => string.Join(", ",
  new[] { ModSearchField.Name, ModSearchField.Author, ModSearchField.PackageId, ModSearchField.Description }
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

 static bool Passes(ModMetaData m) {
  if (filters.Count == 0) return true;
  // Sources add to each other; every other filter narrows.
  bool anySource = filters.Contains(Show.Workshop) || filters.Contains(Show.Local) || filters.Contains(Show.Official);
  if (anySource && !filters.Contains(m.Official ? Show.Official : m.Source == ContentSource.SteamWorkshop ? Show.Workshop : Show.Local)) return false;
  if (filters.Contains(Show.Problems) && m.VersionCompatible && !(m.Active && Warnings?.GetValue(null) is Dictionary<string, string> w && w.TryGetValue(m.PackageId, out var text) && !text.NullOrEmpty())) return false;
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

 /// <summary>Command selects like Control: the Mac's usual key.</summary>
 [HarmonyPatch(typeof(Page_ModsConfig), "get_ControlIsHeld")]
 static class Command {
  static void Postfix(ref bool __result) => __result |= Input.GetKey(KeyCode.LeftCommand) || Input.GetKey(KeyCode.RightCommand);
 }

 [HarmonyPatch(typeof(Page_ModsConfig), "PreOpen")]
 static class Opened {
  static void Prefix() { filters.Clear(); hits.Clear(); docs.Clear(); code.Clear(); }
 }

 [HarmonyPatch(typeof(Page_ModsConfig), "PostClose")]
 static class Closed {
  static void Postfix() { docs.Clear(); ModThumbnails.Clear(); }
 }

 static void Changed(Page_ModsConfig page) => Dirty?.SetValue(page, true);

 /// <summary>Sorting, filters, previews and selection, in one row above the search.</summary>
 internal static void Toolbar(Page_ModsConfig page, Rect r) {
  float w = (r.width - 3f * 4f) / 4f;
  Rect Cell(int n) => new Rect(r.x + n * (w + 4f), r.y, w, r.height);
  var font = Text.Font; Text.Font = GameFont.Tiny;

  if (Widgets.ButtonText(Cell(0), T("Sort", T("Order." + Sorting)))) {
   var menu = new List<FloatMenuOption>();
   foreach (Order order in Enum.GetValues(typeof(Order))) {
    var chosen = order;
    menu.Add(new FloatMenuOption(Mark(order == Sorting) + T("Order." + order), () => { RimCoopSettings.Current.modSort = (int)chosen; Save(); Changed(page); }));
   }
   Find.WindowStack.Add(new FloatMenu(menu));
  }
  TooltipHandler.TipRegion(Cell(0), T("SortTip"));

  if (Widgets.ButtonText(Cell(1), filters.Count == 0 ? T("Filters") : T("FiltersOn", filters.Count.ToString()))) {
   var menu = new List<FloatMenuOption>();
   if (filters.Count > 0) menu.Add(new FloatMenuOption(T("FiltersClear"), () => { filters.Clear(); Changed(page); }));
   foreach (Show show in Enum.GetValues(typeof(Show))) {
    if ((show == Show.Marked || show == Show.Unmarked) && ModHooks.Compat == null) continue;
    var chosen = show;
    menu.Add(new FloatMenuOption(Mark(filters.Contains(show)) + T("Show." + show), () => { if (!filters.Remove(chosen)) filters.Add(chosen); Changed(page); }));
   }
   Find.WindowStack.Add(new FloatMenu(menu));
  }

  bool previews = RimCoopSettings.Current.modPreviews;
  if (Widgets.ButtonText(Cell(2), T(previews ? "PreviewsOn" : "PreviewsOff"))) { RimCoopSettings.Current.modPreviews = !previews; Save(); }

  if (Widgets.ButtonText(Cell(3), T("Select"))) {
   void Take(FieldInfo? list) {
    if (!(Selected?.GetValue(page) is List<ModMetaData> selected) || !(list?.GetValue(null) is List<ModMetaData> shown) || shown.Count == 0) return;
    selected.Clear();
    selected.AddRange(shown.Where(m => !m.Official));
    if (selected.Count > 0) Primary?.SetValue(page, selected[0]);
   }
   Find.WindowStack.Add(new FloatMenu(new List<FloatMenuOption> {
    new FloatMenuOption(T("SelectDisabled"), () => Take(InactiveShown)),
    new FloatMenuOption(T("SelectEnabled"), () => Take(ActiveShown)),
    new FloatMenuOption(T("SelectNone"), () => (Selected?.GetValue(page) as List<ModMetaData>)?.Clear()),
   }));
  }
  TooltipHandler.TipRegion(Cell(3), T("SelectTip"));
  Text.Font = font;
 }

 static string Mark(bool on) => on ? "✓ " : "    ";
 static void Save() { try { RimCoopSettings.Current.Write(); } catch (Exception e) { Log.Warning("[RimCoop] Could not save the mod window settings: " + e.Message); } }

 // ---- rows ----

 const float PlainRow = 26f, PreviewRow = 46f, ThumbWidth = 76f;
 static float RowHeight() => RimCoopSettings.Current.modPreviews ? PreviewRow : PlainRow;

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

 [HarmonyPatch(typeof(Page_ModsConfig), "DoModRow")]
 static class Row {
  const float TagWidth = 74f;

  static void Prefix(Page_ModsConfig __instance, ref Rect r, ModMetaData mod, out Rect __state) {
   __state = r;
   if (mod == null) return;
   if (RimCoopSettings.Current.modPreviews) {
    var thumb = new Rect(r.x + 1f, r.y + 2f, ThumbWidth, r.height - 4f);
    ModThumbnails.Draw(thumb, mod);
    if (Widgets.ButtonInvisible(thumb)) AccessTools.Method(typeof(Page_ModsConfig), "SelectMod")?.Invoke(__instance, new object[] { mod });
    r.xMin += ThumbWidth + 4f;
   }
   if (hits.ContainsKey(mod)) r.width -= TagWidth;
  }

  static void Postfix(Rect __state, ModMetaData mod) {
   if (mod == null || !hits.TryGetValue(mod, out var hit)) return;
   // The strongest answer is named in the row, all of them in the tooltip.
   var first = new[] { ModSearchField.Name, ModSearchField.Author, ModSearchField.PackageId, ModSearchField.Description }.First(f => (hit.Fields & f) != 0);
   var tag = new Rect(__state.xMax - TagWidth, __state.y, TagWidth, __state.height);
   var font = Text.Font; var anchor = Text.Anchor; var color = GUI.color; bool wrap = Text.WordWrap;
   Text.Font = GameFont.Tiny; Text.Anchor = TextAnchor.MiddleRight; Text.WordWrap = false;
   GUI.color = first == ModSearchField.Name ? new Color(0.6f, 0.85f, 0.6f) : first == ModSearchField.Author ? new Color(0.6f, 0.75f, 0.95f)
    : first == ModSearchField.PackageId ? new Color(0.75f, 0.7f, 0.95f) : new Color(0.9f, 0.8f, 0.55f);
   Widgets.Label(tag, (hit.Inexact ? "≈ " : "") + T("Tag." + first));
   Text.Font = font; Text.Anchor = anchor; GUI.color = color; Text.WordWrap = wrap;
   TooltipHandler.TipRegion(__state, () => {
    string tip = T("FoundBy", FieldNames(hit.Fields));
    if ((hit.Fields & ModSearchField.Author) != 0) tip += "\n" + T("Field.Author") + ": " + mod.AuthorsString;
    if (hit.Snippet.Length > 0) tip += "\n\n" + hit.Snippet;
    if (hit.Inexact) tip += "\n\n" + T("Inexact");
    return tip;
   }, mod.GetHashCode() ^ 0x52434D53);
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
   if (!GroupShown(__instance)) return true;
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
