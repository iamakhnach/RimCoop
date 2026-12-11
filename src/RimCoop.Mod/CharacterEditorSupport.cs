using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// Character Editor in co-op (void.charactereditor). Only the host edits: ModWindowWatch shows its
/// windows to guests read-only and reloads the guests after the host's edits. This adds what a guest
/// needs to look around, always by naming what is allowed (everything else stays blocked):
/// the editor's own methods that only change what is shown (tabs, pawn list and its filters, close
/// buttons) take clicks, and a small panel beside the editor opens the other windows read-only.
/// A host's click that only looked around does not reload the guests.
/// </summary>
internal static class CharacterEditorSupport {
 static readonly Type? editorType = AccessTools.TypeByName("CharacterEditor.CEditor+EditorUI");
 internal static bool Present => editorType != null;

 /// <summary>Methods of the editor that only change what this player sees.</summary>
 internal static IEnumerable<MethodBase> ViewMethods() {
  foreach (var (type, name) in new[] {
   ("CharacterEditor.CEditor+EditorUI", "DrawTabs"),
   ("CharacterEditor.CEditor+EditorUI+BlockPawnList", "DrawList"),
   ("CharacterEditor.CEditor+EditorUI+BlockPawnList", "DrawListSelector"),
   ("CharacterEditor.CEditor+EditorUI+BlockPawnList", "DrawOnMap"),
   ("CharacterEditor.CEditor+EditorUI+BlockBio", "DrawXeno"),
   ("CharacterEditor.CEditor+EditorUI+BlockBio", "DrawFaction"),
   ("CharacterEditor.WindowTool", "SimpleCloseButton"),
  }) {
   var t = AccessTools.TypeByName(type);
   var method = t == null ? null : AccessTools.DeclaredMethod(t, name);
   if (method != null) yield return method;
   else if (t != null) Log.Warning("[RimCoop] Character Editor changed: " + type + "." + name + " was not found, guests cannot use it.");
  }
 }

 // ---- the guest's panel ----

 /// <summary>The other windows: label key, the editor's block and the method that only opens the window.</summary>
 static readonly (string key, string block, string method)[] Windows = {
  ("CE.Traits", "BlockBio", "AAddTrait"),
  ("CE.Abilities", "BlockBio", "AAddAbility"),
  ("CE.Childhood", "BlockBio", "AChangeChildhoodUI"),
  ("CE.Adulthood", "BlockBio", "AChangeAdulthoodUI"),
  ("CE.Genes", "BlockBio", "AShowXenoType"),
  ("CE.Xenotype", "BlockBio", "AConfigXenoType"),
  ("CE.Faction", "BlockBio", "AChangeFaction"),
  ("CE.Hediffs", "BlockHealth", "AAddHediff"),
  ("CE.Weapons", "BlockInventory", "AAddGun"),
  ("CE.Apparel", "BlockInventory", "AAddApparel"),
  ("CE.Items", "BlockInventory", "AAddItem"),
  ("CE.Thoughts", "BlockNeeds", "ADoAddThought"),
  ("CE.Hair", "BlockPerson", "AChangeHairUI"),
  ("CE.Skin", "BlockPerson", "AChangeSkinUI"),
  ("CE.Eyes", "BlockPerson", "AChangeEyeUI"),
  ("CE.Find", "BlockPerson", "AFindPawn"),
 };

 internal static bool IsEditor(object window) => editorType != null && window.GetType() == editorType;
 internal static bool EditorOpen => editorType != null && Find.WindowStack?.Windows.Any(IsEditor) == true;
 /// <summary>This computer's own editor is changing the colony: what it creates keeps its IDs (UiIdCounters).</summary>
 internal static bool EditingHere => Session.GuestEditing || Session.Hosting && EditorOpen;

 /// <summary>Calls a method of the editor window (block empty) or of one of its blocks.</summary>
 internal static bool Call(Window editor, string block, string method) {
  try {
   object target = editor;
   if (block.Length > 0) {
    var type = AccessTools.Inner(editorType, block);
    var tabs = AccessTools.Inner(editorType, "TabType");
    var get = AccessTools.DeclaredMethod(editorType, "Get").MakeGenericMethod(type);
    target = get.Invoke(editor, new[] { Enum.Parse(tabs, block) });
   }
   AccessTools.DeclaredMethod(target.GetType(), method, Type.EmptyTypes).Invoke(target, null);
   return true;
  } catch (Exception e) {
   Log.Warning("[RimCoop] Character Editor: could not run " + block + "." + method + ": " + e.GetBaseException().Message);
   return false;
  }
 }

 // Genes and xenotypes exist only with Biotech.
 static IEnumerable<(string key, string block, string method)> Available => Windows.Where(w => ModsConfig.BiotechActive || w.key != "CE.Genes" && w.key != "CE.Xenotype");
 internal static IEnumerable<string> WindowMethods => Available.Select(w => w.method);
 internal static bool Open(Window editor, string method) {
  var w = Windows.First(x => x.method == method);
  return Call(editor, w.block, w.method);
 }

 static PropertyInfo? Api => AccessTools.Property(AccessTools.TypeByName("CharacterEditor.CEditor"), "API");
 static PropertyInfo? Current_(object api) => AccessTools.Property(api.GetType(), "Pawn");

 /// <summary>Guest's setup copy: the host's pawns arrived as new objects; the open editor follows the same place in the list.</summary>
 internal static void FollowPawns(List<Pawn> before, List<Pawn> after) {
  if (!Present || Find.WindowStack?.Windows.Any(IsEditor) != true) return;
  try {
   var api = Api?.GetValue(null);
   if (api == null) return;
   var pawn = Current_(api)!;
   int i = pawn.GetValue(api) is Pawn shown ? before.IndexOf(shown) : -1;
   if (i >= 0 && i < after.Count) pawn.SetValue(api, after[i]);
  } catch (Exception e) { Log.WarningOnce("[RimCoop] Character Editor: could not follow the host's pawns: " + e.GetBaseException().Message, 0x52434346); }
 }

 internal static void GuestPanel(Window editor) {
  // At the colony setup the editor closes on a click outside it, which the panel's buttons would be.
  editor.closeOnClickedOutside = false;
  bool onMap = Current.ProgramState == ProgramState.Playing;
  const float width = 190f;
  float height = onMap ? 210f : 146f;
  var at = editor.windowRect;
  float x = at.xMax + 6f;
  if (x + width > UI.screenWidth) x = at.x - width - 6f;
  if (x < 0f) x = UI.screenWidth - width - 6f;
  var rect = new Rect(x, Mathf.Clamp(at.y, 0f, UI.screenHeight - height), width, height);
  Find.WindowStack.ImmediateWindow(0x52434345, rect, WindowLayer.Super, () => {
   var r = rect.AtZero().ContractedBy(8f);
   Text.Font = GameFont.Small;
   GUI.color = CoopUi.Warn;
   Widgets.Label(new Rect(r.x, r.y, r.width, 24f), CoopUi.T(onMap ? "CE.Viewing" : "CE.ViewOnly"));
   GUI.color = Color.white;
   float y = r.y + 28f, half = (r.width - 4f) / 2f;
   if (CoopUi.SecondaryButton(new Rect(r.x, y, half, 28f), "<")) Call(editor, "BlockPerson", "AChoosePrevPawn");
   if (CoopUi.SecondaryButton(new Rect(r.x + half + 4f, y, half, 28f), ">")) Call(editor, "BlockPerson", "AChooseNextPawn");
   y += 32f;
   if (CoopUi.SecondaryButton(new Rect(r.x, y, half, 28f), CoopUi.T("CE.List"))) Call(editor, "", "AShowList");
   if (CoopUi.SecondaryButton(new Rect(r.x + half + 4f, y, half, 28f), CoopUi.T("CE.Tabs"))) Call(editor, "", "AShowTabs");
   y += 32f;
   if (onMap) {
    if (CoopUi.SecondaryButton(new Rect(r.x, y, r.width, 28f), CoopUi.T("CE.ToPawn"))) Call(editor, "BlockPerson", "AJumpToPawn");
    y += 32f;
    if (CoopUi.PrimaryButton(new Rect(r.x, y, r.width, 28f), CoopUi.T("Edit.Ask"))) Session.GuestAskEdit();
    y += 32f;
   }
   if (CoopUi.SecondaryButton(new Rect(r.x, y, r.width, 28f), CoopUi.T("CE.Windows")))
    Find.WindowStack.Add(new FloatMenu(Available.Select(w => new FloatMenuOption(CoopUi.T(w.key), () => Call(editor, w.block, w.method))).ToList()));
  });
 }
}

/// <summary>The editor's view-only methods take the guest's clicks, and the host's clicks there change nothing to reload for.</summary>
[HarmonyPatch]
static class CharacterEditorViewPatch {
 static bool Prepare() => CharacterEditorSupport.Present;
 static IEnumerable<MethodBase> TargetMethods() => CharacterEditorSupport.ViewMethods();
 static void Prefix(out EventType __state) => __state = ModWindowWatch.EnterView();
 static void Finalizer(EventType __state) => ModWindowWatch.ExitView(__state);
}

/// <summary>Enter accepts a dialog outside its drawing (adds the chosen item, trait…): not on a guest.</summary>
[HarmonyPatch(typeof(WindowStack), nameof(WindowStack.Notify_PressedAccept))]
static class CharacterEditorAcceptPatch {
 static bool Prefix(WindowStack __instance) =>
  !CharacterEditorSupport.Present || !ModWindowWatch.GuestLooking
  || !__instance.Windows.Any(w => w.GetType().FullName?.StartsWith("CharacterEditor.", StringComparison.Ordinal) == true);
}
}
