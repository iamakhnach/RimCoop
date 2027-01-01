using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace RimCoop {
/// <summary>
/// The look of the game's "Create characters" page: pawn cards in the list, the team skills as bars,
/// a framed character area with a plate behind the portrait. Drawing only: the pawns, the reordering
/// and the page's buttons work as in the game.
/// </summary>
[StaticConstructorOnStartup]
internal static class StartingPawnsLook {
 const float RowHeight = 60f, HeadHeight = 26f, HintHeight = 34f;
 static readonly Color Edge = new Color(1f, 1f, 1f, 0.11f), Well = new Color(0f, 0f, 0f, 0.25f);

 static readonly AccessTools.FieldRef<Page_ConfigureStartingPawns, int> Current =
  AccessTools.FieldRefAccess<Page_ConfigureStartingPawns, int>("curPawnIndex");
 static readonly AccessTools.FieldRef<Page_ConfigureStartingPawns, int> Group =
  AccessTools.FieldRefAccess<Page_ConfigureStartingPawns, int>("reorderableGroupID");
 static readonly AccessTools.FieldRef<Page_ConfigureStartingPawns, Vector2> Scroll =
  AccessTools.FieldRefAccess<Page_ConfigureStartingPawns, Vector2>("scroll");
 static readonly AccessTools.FieldRef<Page_ConfigureStartingPawns, bool> Clothes =
  AccessTools.FieldRefAccess<Page_ConfigureStartingPawns, bool>("renderClothes");
 static readonly AccessTools.FieldRef<Page_ConfigureStartingPawns, bool> Headgear =
  AccessTools.FieldRefAccess<Page_ConfigureStartingPawns, bool>("renderHeadgear");
 /// <summary>The game's own "a card was dragged from here to there".</summary>
 static readonly MethodInfo? Reorder = typeof(Page_ConfigureStartingPawns)
  .GetMethods(BindingFlags.Instance | BindingFlags.NonPublic)
  .FirstOrDefault(m => m.Name.StartsWith("<DrawPawnList>") && m.GetParameters().Length == 2);
 static readonly MethodInfo? BestOwner = AccessTools.Method(typeof(StartingPawnUtility), "FindBestSkillOwner");

 internal static bool Ready => Reorder != null && BestOwner != null;

 static Texture2D? minor, major;

 // ---- the list on the left ----

 internal static void PawnList(Page_ConfigureStartingPawns page, Rect rect) {
  var init = Find.GameInitData;
  var pawns = init.startingAndOptionalPawns;
  var outer = rect;
  outer.yMax -= HintHeight;
  bool extra = init.startingPawnCount < pawns.Count;
  float height = pawns.Count * RowHeight + HeadHeight * (extra ? 2 : 1);
  float bar = height > outer.height ? 16f : 0f;
  var view = new Rect(0f, 0f, outer.width - bar, height);
  var row = view;
  row.height = RowHeight;
  row = row.ContractedBy(4f);
  Scroll(page) = GUI.BeginScrollView(outer, Scroll(page), view);
  if (Event.current.type == EventType.Repaint) {
   var self = page;
   Group(page) = ReorderableWidget.NewGroup((from, to) => Reorder!.Invoke(self, new object[] { from, to }), ReorderableDirection.Vertical, rect);
  }
  ListHead(ref row, "StartingPawnsSelected".Translate(), Math.Min(init.startingPawnCount, pawns.Count), false);
  for (int i = 0; i < pawns.Count; i++) {
   if (i == init.startingPawnCount) ListHead(ref row, "StartingPawnsLeftBehind".Translate(), pawns.Count - i, true);
   var pawn = pawns[i];
   PawnCard(page, row, pawn, i, i < init.startingPawnCount);
   if (ReorderableWidget.Reorderable(Group(page), row.ExpandedBy(4f), false, true))
    Widgets.DrawRectFast(row, Widgets.WindowBGFillColor * new Color(1f, 1f, 1f, 0.5f));
   if (Mouse.IsOver(row))
    TooltipHandler.TipRegion(row, new TipSignal(PawnName(pawn) + "\n" + (pawn.story?.TitleCap ?? "")
     + (SetupMirror.DrawingMirror ? "" : "\n\n" + "DragToReorder".Translate()), pawn.GetHashCode() * 3499));
   row.y += RowHeight;
  }
  GUI.EndScrollView();
  if (!SetupMirror.DrawingMirror) {
   Text.Font = GameFont.Tiny;
   Text.Anchor = TextAnchor.MiddleCenter;
   GUI.color = CoopUi.Subtle;
   Widgets.Label(new Rect(rect.x, outer.yMax, rect.width, HintHeight), "DragToReorder".Translate());
   Reset();
  }
 }

 static string PawnName(Pawn pawn) => pawn.Name is NameTriple n ? (string.IsNullOrEmpty(n.Nick) ? n.First : n.Nick) : pawn.LabelShort;

 static void Reset() {
  Text.Font = GameFont.Small;
  Text.Anchor = TextAnchor.UpperLeft;
  GUI.color = Color.white;
 }

 static void ListHead(ref Rect row, string label, int count, bool dim) {
  var r = new Rect(row.x - 4f, row.y, row.width + 4f, 22f);
  row.y += HeadHeight;
  var color = dim ? CoopUi.Subtle : CoopUi.Accent;
  Text.Font = GameFont.Small;
  Text.Anchor = TextAnchor.MiddleLeft;
  GUI.color = color;
  Widgets.Label(r, label.Truncate(r.width - 22f));
  Text.Anchor = TextAnchor.MiddleRight;
  Widgets.Label(r, count.ToString());
  Reset();
  Widgets.DrawBoxSolid(new Rect(r.x, r.yMax, r.width, 1f), new Color(color.r, color.g, color.b, 0.45f));
 }

 static void PawnCard(Page_ConfigureStartingPawns page, Rect r, Pawn pawn, int index, bool chosen) {
  bool selected = Current(page) == index, over = Mouse.IsOver(r);
  Widgets.DrawBoxSolid(r, selected ? new Color(CoopUi.Accent.r, CoopUi.Accent.g, CoopUi.Accent.b, 0.2f)
   : new Color(1f, 1f, 1f, over ? 0.1f : chosen ? 0.055f : 0.025f));
  GUI.color = selected ? CoopUi.Accent : Edge;
  Widgets.DrawBox(r);
  GUI.color = Color.white;
  if (selected) Widgets.DrawBoxSolid(new Rect(r.x, r.y, 3f, r.height), CoopUi.Accent);

  var face = new Rect(r.x + 5f, r.y + 4f, 40f, r.height - 8f);
  Widgets.DrawBoxSolid(face, Well);
  GUI.BeginGroup(face);
  GUI.color = new Color(1f, 1f, 1f, chosen || selected ? 1f : 0.6f);
  var size = new Vector2(66f, 100f);
  GUI.DrawTexture(new Rect((face.width - size.x) / 2f, face.height / 2f - size.y / 2f + 10f, size.x, size.y),
   PortraitsCache.Get(pawn, size, Rot4.South, default(Vector3), 1f, true, true, Headgear(page), Clothes(page)));
  GUI.color = Color.white;
  GUI.EndGroup();

  float x = face.xMax + 5f, width = r.xMax - x - 3f;
  Text.Font = GameFont.Small;
  GUI.color = chosen || selected ? Color.white : CoopUi.Subtle;
  Widgets.Label(new Rect(x, r.y + 5f, width, 22f), PawnName(pawn).Truncate(width));
  Text.Font = GameFont.Tiny;
  GUI.color = CoopUi.Subtle;
  string title = pawn.story?.TitleCap ?? "";
  if (Text.CalcSize(title).x > width) title = pawn.story?.TitleShortCap ?? "";
  Widgets.Label(new Rect(x, r.y + 28f, width, 20f), title.Truncate(width));
  Reset();

  MouseoverSounds.DoRegion(r);
  if (Event.current.type == EventType.MouseDown && over) {
   Current(page) = index;
   SoundDefOf.Tick_Tiny.PlayOneShotOnCamera();
  }
 }

 // ---- the character area ----

 /// <summary>Stands in for the plain menu section around the character card.</summary>
 internal static void CharacterFrame(Rect r) {
  Widgets.DrawMenuSection(r);
  Widgets.DrawBoxSolid(new Rect(r.x + 1f, r.y + 1f, r.width - 2f, 2f), CoopUi.Accent);
  // The portrait is drawn by the game at the top centre; a plate under it sets it off.
  var plate = new Rect(r.center.x - 40f, r.y + 8f, 80f, 90f);
  Widgets.DrawBoxSolid(plate, Well);
  GUI.color = Edge;
  Widgets.DrawBox(plate);
  GUI.color = Color.white;
  Widgets.DrawBoxSolid(new Rect(plate.x, plate.yMax - 2f, plate.width, 2f), CoopUi.Accent);
 }

 // ---- team skills ----

 internal static void Skills(Rect rect) {
  Widgets.DrawMenuSection(rect);
  Widgets.DrawBoxSolid(new Rect(rect.x + 1f, rect.y + 1f, rect.width - 2f, 2f), CoopUi.Accent);
  var inner = rect.ContractedBy(10f);
  Text.Font = GameFont.Medium;
  GUI.color = CoopUi.Accent;
  Widgets.Label(new Rect(inner.x, inner.y - 2f, inner.width, 32f), "TeamSkills".Translate());
  Reset();

  var skills = DefDatabase<SkillDef>.AllDefsListForReading.Where(s => s.pawnCreatorSummaryVisible).ToList();
  if (skills.Count == 0) return;
  const int columns = 4;
  int rows = (skills.Count + columns - 1) / columns;
  var grid = new Rect(inner.x, inner.y + 32f, inner.width, inner.height - 32f);
  float w = grid.width / columns, h = grid.height / rows;
  for (int i = 0; i < skills.Count; i++)
   SkillCell(new Rect(grid.x + i / rows * w, grid.y + i % rows * h, w - 8f, h - 3f).Rounded(), skills[i]);
 }

 static void SkillCell(Rect r, SkillDef def) {
  var owner = (Pawn?)BestOwner!.Invoke(null, new object[] { def });
  var skill = owner?.skills?.GetSkill(def);
  if (skill == null) return;
  bool disabled = skill.TotallyDisabled;
  int level = disabled ? 0 : skill.Level;
  var color = disabled ? CoopUi.Subtle : level >= 10 ? CoopUi.Good : level >= 5 ? CoopUi.Accent : CoopUi.Subtle;

  Widgets.DrawBoxSolid(r, new Color(1f, 1f, 1f, Mouse.IsOver(r) ? 0.09f : 0.04f));
  Widgets.DrawBoxSolid(new Rect(r.x, r.yMax - 3f, r.width, 3f), Well);
  Widgets.DrawBoxSolid(new Rect(r.x, r.yMax - 3f, r.width * Mathf.Clamp01(level / 20f), 3f), color);

  Text.Font = GameFont.Small;
  Text.Anchor = TextAnchor.MiddleLeft;
  string label = def.skillLabel.CapitalizeFirst();
  Widgets.Label(new Rect(r.x + 6f, r.y, r.width - 52f, r.height - 2f), label.Truncate(r.width - 52f));
  Text.Anchor = TextAnchor.MiddleRight;
  GUI.color = color;
  Widgets.Label(new Rect(r.xMax - 30f, r.y, 24f, r.height - 2f), disabled ? "-" : level.ToString());
  GUI.color = Color.white;
  if (!disabled && skill.passion != Passion.None) {
   minor ??= ContentFinder<Texture2D>.Get("UI/Icons/PassionMinor");
   major ??= ContentFinder<Texture2D>.Get("UI/Icons/PassionMajor");
   GUI.DrawTexture(new Rect(r.xMax - 48f, r.center.y - 10f, 18f, 18f), skill.passion == Passion.Major ? major : minor);
  }
  Reset();
  TooltipHandler.TipRegion(r, new TipSignal(owner!.LabelShort + " · " + label + "\n\n" + def.description, def.GetHashCode() ^ 0x52434B));
 }
}

[HarmonyPatch(typeof(Page_ConfigureStartingPawns), "DrawPawnList")]
static class StartingPawnsListLookPatch {
 static bool Prefix(Page_ConfigureStartingPawns __instance, Rect __0) {
  if (!StartingPawnsLook.Ready) return true;
  StartingPawnsLook.PawnList(__instance, __0);
  return false;
 }
}

[HarmonyPatch(typeof(StartingPawnUtility), nameof(StartingPawnUtility.DrawSkillSummaries))]
static class StartingPawnsSkillsLookPatch {
 static bool Prefix(Rect __0) {
  if (!StartingPawnsLook.Ready) return true;
  StartingPawnsLook.Skills(__0);
  return false;
 }
}

[HarmonyPatch(typeof(StartingPawnUtility), nameof(StartingPawnUtility.DrawPortraitArea))]
static class StartingPawnsFrameLookPatch {
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) {
  var section = AccessTools.Method(typeof(Widgets), nameof(Widgets.DrawMenuSection), new[] { typeof(Rect) });
  foreach (var i in code) {
   if (i.Calls(section)) i.operand = AccessTools.Method(typeof(StartingPawnsLook), nameof(StartingPawnsLook.CharacterFrame));
   yield return i;
  }
 }
}

/// <summary>A short accent line under the page's title.</summary>
[HarmonyPatch(typeof(Page_ConfigureStartingPawns), nameof(Page_ConfigureStartingPawns.DoWindowContents))]
static class StartingPawnsTitleLookPatch {
 // The title is at the window's top left (the method shrinks its rect argument afterwards).
 static void Postfix() => Widgets.DrawBoxSolid(new Rect(0f, 34f, 64f, 3f), CoopUi.Accent);
}
}
