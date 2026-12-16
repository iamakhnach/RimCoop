using System;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace RimCoop {
/// <summary>
/// Trade UI Revised replaces the count arrows of the trade window with "&lt;" and "&gt;" only: "all" is left
/// to a right click that nothing shows. Its count area (130 px) is drawn here with the game's four buttons,
/// "&lt;&lt; &lt; &gt; &gt;&gt;", and the number field, in the same place, so the rest of its row stays as it is.
/// Checkbox rows and rows that cannot be changed are left to the mod.
/// </summary>
[HarmonyPatch(typeof(TransferableUIUtility), "DoCountAdjustInterfaceInternal")]
static class TradeUIRevisedButtonsPatch {
 static FieldInfo? colonySide;
 static MethodInfo? singletonGetter;

 static bool Prepare() {
  var type = AccessTools.TypeByName("TradeUI.TradeUIParameters");
  if (type == null) return false;
  colonySide = AccessTools.Field(type, "isDrawingColonyItems");
  singletonGetter = AccessTools.Method(type, "get_Singleton");
  return colonySide != null && singletonGetter != null;
 }

 // Before the mod's own prefix, which then does not draw.
 [HarmonyPriority(Priority.First)]
 static bool Prefix(Rect __0, Transferable __1, int __3, int __4, bool __6) {
  if (__6 || !__1.Interactive || !Find.WindowStack.IsOpen<Dialog_Trade>()) return true;
  if (__1 is TransferableOneWay one && one.HasAnyThing && one.AnyThing is Pawn && one.MaxCount == 1) return true;
  bool colony = colonySide!.GetValue(singletonGetter!.Invoke(null, null)) is true;
  // The mod's own place for this area.
  Rect area = new Rect(__0.xMax - 137f, __0.center.y - 12.5f, 130f, 25f).Rounded();
  float buttons = colony ? area.x + 50f : area.x;
  var field = new Rect(colony ? area.x : area.x + 82f, area.y, 48f, area.height);
  int left = __1.PositiveCountDirection == TransferablePositiveCountDirection.Source ? 1 : -1;

  Text.Font = GameFont.Small;
  Text.Anchor = TextAnchor.UpperLeft;
  Arrow(new Rect(buttons, area.y, 20f, area.height), "<<", __1, left, true);
  Arrow(new Rect(buttons + 20f, area.y, 20f, area.height), "<", __1, left, false);
  Arrow(new Rect(buttons + 40f, area.y, 20f, area.height), ">", __1, -left, false);
  Arrow(new Rect(buttons + 60f, area.y, 20f, area.height), ">>", __1, -left, true);

  int count = __1.CountToTransfer;
  string buffer = __1.EditBuffer;
  Widgets.TextFieldNumeric(field.ContractedBy(0f, 2f), ref count, ref buffer, __3, __4);
  __1.AdjustTo(count);
  __1.EditBuffer = buffer;

  // The mod's arrow that shows which way the goods go.
  var arrow = TradeArrow;
  if (arrow != null && __1.CountToTransfer != 0) {
   var mark = new Rect(field.center.x - arrow.width / 2, field.center.y - arrow.height / 2, arrow.width, arrow.height);
   if (Toward(__1)) { mark.x += mark.width; mark.width *= -1f; }
   GUI.DrawTexture(mark, arrow);
  }
  GUI.color = Color.white;
  return false;
 }

 static readonly FieldInfo? arrowField = AccessTools.Field(typeof(TransferableUIUtility), "TradeArrow");
 static Texture2D? TradeArrow => arrowField?.GetValue(null) as Texture2D;

 static bool Toward(Transferable t) => t.PositiveCountDirection == TransferablePositiveCountDirection.Source ? t.CountToTransfer > 0 : t.CountToTransfer < 0;

 /// <summary>One button: a step (with the usual Shift and Ctrl multipliers) or all the way.</summary>
 static void Arrow(Rect rect, string label, Transferable t, int direction, bool all) {
  int step = direction * GenUI.CurrentAdjustmentMultiplier();
  if (!t.CanAdjustBy(step).Accepted) {
   var anchor = Text.Anchor;
   Text.Anchor = TextAnchor.MiddleCenter; GUI.color = Color.gray;
   Widgets.Label(rect, label);
   GUI.color = Color.white; Text.Anchor = anchor;
   return;
  }
  if (!Widgets.ButtonText(rect, label)) return;
  if (all) t.AdjustTo(direction > 0 ? t.GetMaximumToTransfer() : t.GetMinimumToTransfer());
  else t.AdjustBy(step);
  (direction > 0 ? SoundDefOf.Tick_High : SoundDefOf.Tick_Low).PlayOneShotOnCamera();
 }
}
}
