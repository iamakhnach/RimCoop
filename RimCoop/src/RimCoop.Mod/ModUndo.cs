using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// Undo, redo and the list of unsaved changes of the mod window. Every way of changing the list (a click, dragging,
/// sorting, loading a saved list, a group action) is seen the same way: the enabled list differs from the last frame.
/// Unsubscribing is not undone: a mod that is no longer installed cannot be turned on.
/// </summary>
internal static class ModUndo {
 static readonly ModListHistory history = new ModListHistory();
 static readonly FieldInfo? Dirty = AccessTools.Field(typeof(Page_ModsConfig), "modListsDirty");
 static readonly FieldInfo? Pending = AccessTools.Field(typeof(Page_ModsConfig), "pendingReorders");
 static readonly FieldInfo? Search = AccessTools.Field(typeof(Page_ModsConfig), "quickSearchWidget");

 static string T(string key) => CoopUi.T("ModList." + key);
 static string T(string key, NamedArgument a) => CoopUi.T("ModList." + key, a);
 static List<string> Now() => ModsConfig.ActiveModsInLoadOrder.Select(m => m.PackageId).ToList();

 [HarmonyPatch(typeof(Page_ModsConfig), "PreOpen")]
 static class Opened {
  static void Prefix() => history.Reset();
 }

 /// <summary>The band under the window; also takes the keys, and notes the list's state.</summary>
 internal static void Bar(Page_ModsConfig page, Rect r) {
  // The game moves dragged mods over several frames: they are one step, noted when the move has ended.
  bool moving = Pending?.GetValue(page) is System.Collections.ICollection pending && pending.Count > 0;
  // A change and the return of RimCoop to its place after it are one step.
  if (!moving) { ModPlaces.Settle(page); history.Record(Now()); }

  var e = Event.current;
  // In the search field the same keys edit its text.
  bool typing = Search?.GetValue(page) is QuickSearchWidget search && search.CurrentlyFocused();
  if (e.type == EventType.KeyDown && (e.control || e.command) && !typing && !moving) {
   if (e.keyCode == KeyCode.Z && !e.shift) { Apply(page, history.Undo()); e.Use(); }
   else if (e.keyCode == KeyCode.Y || e.keyCode == KeyCode.Z) { Apply(page, history.Redo()); e.Use(); }
  }

  var changes = ModListChanges.Between(history.Opened, Now());
  float w = (r.width - 12f) / 3f;
  var undo = new Rect(r.x, r.y, w, r.height); var redo = new Rect(undo.xMax + 6f, r.y, w, r.height); var list = new Rect(redo.xMax + 6f, r.y, w, r.height);
  if (ModTheme.Flat(undo, T("Undo"), false, history.CanUndo && !moving)) Apply(page, history.Undo());
  TooltipHandler.TipRegion(undo, T("UndoTip"));
  if (ModTheme.Flat(redo, T("Redo"), false, history.CanRedo && !moving)) Apply(page, history.Redo());
  TooltipHandler.TipRegion(redo, T("RedoTip"));
  if (ModTheme.Flat(list, T("Changes", changes.Count.ToString()), false, changes.Count > 0, ModTheme.Amber)) Find.WindowStack.Add(new ChangesWindow(page));
  TooltipHandler.TipRegion(list, T("ChangesTip"));
 }

 static void Apply(Page_ModsConfig page, string[]? list) {
  if (list == null) return;
  ModsConfig.SetActiveToList(list.ToList());
  ModPlaces.Settle(page);
  history.Restored(Now());
  Dirty?.SetValue(page, true);
 }

 /// <summary>What "save and close" would change, with a way back to the list the window was opened with.</summary>
 sealed class ChangesWindow : Window {
  readonly Page_ModsConfig page;
  Vector2 scroll;
  internal ChangesWindow(Page_ModsConfig page) { this.page = page; doCloseX = true; absorbInputAroundWindow = true; closeOnClickedOutside = true; }
  public override Vector2 InitialSize => new Vector2(560f, Mathf.Min(640f, UI.screenHeight - 40f));

  public override void DoWindowContents(Rect rect) {
   var changes = ModListChanges.Between(history.Opened, Now());
   var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
   foreach (var mod in ModLister.AllInstalledMods) names[mod.PackageId] = mod.Name;
   var lines = new List<(string Text, Color Color)>();
   void Group(string key, List<string> ids, Color color) {
    if (ids.Count == 0) return;
    lines.Add((T(key, ids.Count.ToString()), CoopUi.Accent));
    lines.AddRange(ids.Select(id => ("    " + (names.TryGetValue(id, out var name) ? name : id), color)));
   }
   Group("ChangesEnabled", changes.Enabled, new Color(0.6f, 0.85f, 0.6f));
   Group("ChangesDisabled", changes.Disabled, new Color(0.95f, 0.6f, 0.55f));
   Group("ChangesMoved", changes.Moved, Color.white);

   Text.Font = GameFont.Medium;
   Widgets.Label(new Rect(rect.x, rect.y, rect.width - 40f, 32f), T("ChangesTitle"));
   Text.Font = GameFont.Small;
   var area = new Rect(rect.x, rect.y + 40f, rect.width, rect.height - 40f - 40f);
   var view = new Rect(0f, 0f, area.width - 16f, lines.Count * 24f);
   Widgets.BeginScrollView(area, ref scroll, view);
   for (int i = 0; i < lines.Count; i++) {
    if ((i + 1) * 24f < scroll.y || i * 24f > scroll.y + area.height) continue;
    GUI.color = lines[i].Color;
    Widgets.Label(new Rect(0f, i * 24f, view.width, 24f), lines[i].Text.Truncate(view.width));
   }
   GUI.color = Color.white;
   Widgets.EndScrollView();
   if (changes.Count == 0) Widgets.Label(area, T("ChangesNone"));
   else if (CoopUi.SecondaryButton(new Rect(rect.x, rect.yMax - 32f, rect.width, 32f), T("ChangesRevert"))) {
    // A step of its own, so that "undo" brings the changes back.
    ModsConfig.SetActiveToList(history.Opened.ToList());
    Dirty?.SetValue(page, true);
   }
  }
 }
}
}
