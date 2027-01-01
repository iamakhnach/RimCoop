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
/// The caravan's gear tab: dropping a dragged weapon or piece of clothing on a pawn (it is put on) or back into the
/// inventory. The tab changes the pawn's gear in its own drawing code. The drop becomes a command, and every peer
/// runs the same two methods of the tab on a tab of its own, with that caravan selected for the time of the call.
/// </summary>
internal static class CaravanGear {
 const string Kind = "coop.caravangear";
 static readonly AccessTools.FieldRef<WITab_Caravan_Gear, Thing> dragged = AccessTools.FieldRefAccess<WITab_Caravan_Gear, Thing>("draggedItem");
 static readonly AccessTools.FieldRef<WITab_Caravan_Gear, bool> dropped = AccessTools.FieldRefAccess<WITab_Caravan_Gear, bool>("droppedDraggedItem");
 static readonly System.Reflection.MethodInfo equip = AccessTools.Method(typeof(WITab_Caravan_Gear), "TryEquipDraggedItem");
 static readonly System.Reflection.MethodInfo unequip = AccessTools.Method(typeof(WITab_Caravan_Gear), "MoveDraggedItemToInventory");
 /// <summary>While a drop replays: its player has already answered the persona weapon's question.</summary>
 internal static bool Replaying;

 internal static void Register() => ModSupport.Register(Kind, Apply);

 /// <summary>True when the drop was sent (or is waiting for the player's answer) instead of run.</summary>
 internal static bool Capture(WITab_Caravan_Gear tab, Pawn? wearer) {
  if (Replaying || !EditWatch.Active) return false;
  var item = dragged(tab);
  var caravan = Find.WorldSelector.SingleSelectedObject as Caravan;
  dragged(tab) = null!;
  dropped(tab) = false;
  if (item == null || caravan == null) return true;
  string question = wearer != null && !(item is Apparel) && item is ThingWithComps && EquipmentUtility.CanEquip(item, wearer, out _) ? EquipmentUtility.GetPersonaWeaponConfirmationText(item, wearer) : "";
  if (question.NullOrEmpty()) Submit(caravan, item, wearer);
  else Find.WindowStack.Add(new Dialog_MessageBox(question, "Yes".Translate(), () => Submit(caravan, item, wearer), "No".Translate()));
  return true;
 }

 static void Submit(Caravan caravan, Thing item, Pawn? wearer) =>
  ModSupport.Submit(Kind, null, (wearer?.thingIDNumber ?? 0).ToString(CultureInfo.InvariantCulture), stuff: caravan.ID.ToString(CultureInfo.InvariantCulture), target: item.thingIDNumber);

 static string? Apply(Intent c) {
  if (!int.TryParse(c.Stuff, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) || !int.TryParse(c.Option, NumberStyles.Integer, CultureInfo.InvariantCulture, out int wearerId)) return "Invalid value";
  var caravan = Find.WorldObjects.Caravans.FirstOrDefault(x => x.ID == id);
  if (caravan == null) return "The target no longer exists";
  var pawns = caravan.PawnsListForReading;
  var wearer = wearerId == 0 ? null : pawns.FirstOrDefault(p => p.thingIDNumber == wearerId);
  if (wearerId != 0 && wearer == null) return "This pawn no longer exists";
  // Another player may have moved, used or abandoned it meanwhile.
  var item = CaravanInventoryUtility.AllInventoryItems(caravan).FirstOrDefault(t => t.thingIDNumber == c.Target)
   ?? pawns.SelectMany(Worn).FirstOrDefault(t => t.thingIDNumber == c.Target);
  if (item == null) return "The target no longer exists";
  var selected = Find.WorldSelector.SelectedObjects;   // the selector's own list: swapped without the sounds and tabs of a real selection
  var saved = selected.ToList();
  var tab = new WITab_Caravan_Gear();
  dragged(tab) = item;
  Replaying = true;
  try {
   selected.Clear();
   selected.Add(caravan);
   if (wearer != null) equip.Invoke(tab, new object[] { wearer }); else unequip.Invoke(tab, null);
  } finally {
   Replaying = false;
   selected.Clear();
   selected.AddRange(saved.Where(o => !o.Destroyed));
  }
  caravan.RecacheInventory();
  return null;
 }

 static IEnumerable<Thing> Worn(Pawn p) => (p.equipment?.AllEquipmentListForReading ?? Enumerable.Empty<Thing>()).Concat(p.apparel?.WornApparel ?? Enumerable.Empty<Thing>());
}

[HarmonyPatch(typeof(WITab_Caravan_Gear), "TryEquipDraggedItem")]
static class CaravanGearEquipPatch {
 static bool Prefix(WITab_Caravan_Gear __instance, Pawn p) => !CaravanGear.Capture(__instance, p);
}

[HarmonyPatch(typeof(WITab_Caravan_Gear), "MoveDraggedItemToInventory")]
static class CaravanGearUnequipPatch {
 static bool Prefix(WITab_Caravan_Gear __instance) => !CaravanGear.Capture(__instance, null);
}

[HarmonyPatch(typeof(EquipmentUtility), nameof(EquipmentUtility.GetPersonaWeaponConfirmationText))]
static class CaravanGearConfirmedPatch {
 static bool Prefix(ref string __result) { if (!CaravanGear.Replaying) return true; __result = ""; return false; }
}
}
