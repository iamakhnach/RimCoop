using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RimCoop {
/// <summary>
/// Abandoning caravan items: the game destroys them right in the closure of its confirmation dialog or count
/// slider. The same dialogs open here, but their answer is one command (the caravan, the things, how many), and
/// every peer abandons the items at the same tick. Pawns go the game's own way: PawnBanishUtility.Banish is
/// synchronized by <see cref="CallSync"/>.
/// </summary>
internal static class CaravanAbandon {
 const string Kind = "coop.abandon";
 const int All = -1;

 internal static void Register() => ModSupport.Register(Kind, Apply);

 internal static bool AskAll(Caravan caravan, List<Thing> things, string label) {
  if (!EditWatch.Active || things.Count == 0) return false;
  Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation("ConfirmAbandonItemDialog".Translate(label), () => Submit(caravan, things, All), destructive: true));
  return true;
 }

 internal static bool AskCount(Caravan caravan, List<Thing> things, string label, int most) {
  if (!EditWatch.Active || things.Count == 0) return false;
  Find.WindowStack.Add(new Dialog_Slider((string)"AbandonSliderText".Translate(label), 1, most, x => Submit(caravan, things, x)));
  return true;
 }

 static void Submit(Caravan caravan, List<Thing> things, int count) {
  string option = string.Join(",", things.Where(t => !t.Destroyed).Select(t => t.thingIDNumber.ToString(CultureInfo.InvariantCulture)));
  if (Wire.TextBytes(option) > Wire.MaxTextBytes) { Session.Notify("This change is too large to synchronize at once; change fewer items at a time"); return; }
  ModSupport.Submit(Kind, null, option, stuff: caravan.ID.ToString(CultureInfo.InvariantCulture), target: count);
 }

 static string? Apply(Intent c) {
  if (!int.TryParse(c.Stuff, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) || c.Target == 0 || c.Target < All) return "Invalid value";
  var caravan = Find.WorldObjects.Caravans.FirstOrDefault(x => x.ID == id);
  if (caravan == null) return "The target no longer exists";
  var inventory = CaravanInventoryUtility.AllInventoryItems(caravan).ToDictionary(t => t.thingIDNumber);
  int left = c.Target == All ? int.MaxValue : c.Target;
  bool any = false;
  foreach (var text in c.Option.Split(',')) {
   if (left <= 0) break;
   // Another player may have used or abandoned the thing meanwhile.
   if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int thingId) || !inventory.TryGetValue(thingId, out var thing)) continue;
   var owner = CaravanInventoryUtility.GetOwnerOf(caravan, thing);
   if (owner == null) continue;
   any = true;
   if (left >= thing.stackCount) {
    left -= thing.stackCount;
    thing.Notify_AbandonedAtTile(caravan.GetTileCurrentlyOver());
    owner.inventory.innerContainer.Remove(thing);
    thing.Destroy();
   } else {
    var part = thing.SplitOff(left);
    left = 0;
    part.Notify_AbandonedAtTile(caravan.GetTileCurrentlyOver());
    part.Destroy();
   }
  }
  if (!any) return "The target no longer exists";
  caravan.RecacheInventory();
  return null;
 }
}

[HarmonyPatch(typeof(CaravanAbandonOrBanishUtility), nameof(CaravanAbandonOrBanishUtility.TryAbandonOrBanishViaInterface), new[] { typeof(Thing), typeof(Caravan) })]
static class AbandonThingPatch {
 static bool Prefix(Thing t, Caravan caravan) => t is Pawn || !CaravanAbandon.AskAll(caravan, new List<Thing> { t }, t.Label);
}

[HarmonyPatch(typeof(CaravanAbandonOrBanishUtility), nameof(CaravanAbandonOrBanishUtility.TryAbandonOrBanishViaInterface), new[] { typeof(TransferableImmutable), typeof(Caravan) })]
static class AbandonTransferablePatch {
 static bool Prefix(TransferableImmutable t, Caravan caravan) => t.AnyThing is Pawn || !CaravanAbandon.AskAll(caravan, t.things.ToList(), t.LabelWithTotalStackCount);
}

[HarmonyPatch(typeof(CaravanAbandonOrBanishUtility), nameof(CaravanAbandonOrBanishUtility.TryAbandonSpecificCountViaInterface), new[] { typeof(Thing), typeof(Caravan) })]
static class AbandonThingCountPatch {
 static bool Prefix(Thing t, Caravan caravan) => !CaravanAbandon.AskCount(caravan, new List<Thing> { t }, t.LabelNoCount, t.stackCount);
}

[HarmonyPatch(typeof(CaravanAbandonOrBanishUtility), nameof(CaravanAbandonOrBanishUtility.TryAbandonSpecificCountViaInterface), new[] { typeof(TransferableImmutable), typeof(Caravan) })]
static class AbandonTransferableCountPatch {
 static bool Prefix(TransferableImmutable t, Caravan caravan) => !CaravanAbandon.AskCount(caravan, t.things.ToList(), t.Label, t.TotalStackCount);
}
}
