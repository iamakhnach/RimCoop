using System;
using System.Reflection;
using HarmonyLib;
using RimCoop.Core;
using Verse;

namespace RimCoop {
/// <summary>
/// Marks that mods put on items in a pawn's gear tab, kept in a comp of the item that the mod creates on
/// first look (on one computer only), so the comp itself is never sent: the command carries thing ids and
/// every peer finds or creates the comp the way the mod does.
///  - Non uno Pinata: "strip this item" on a downed pawn or corpse. Every button (gear tab, RPG Style
///    Inventory menu, Awesome Inventory) calls the static NUPUtility.SetShouldStrip(value, comp, pawn,
///    holder), which also adds or removes the strip designation on the holder.
/// </summary>
internal static class GearMarkSupport {
 internal const string NonUnoPinata = "avilmask.NonUnoPinata";
 internal const string StripKind = "nup.strip";

 static readonly Type? stripChecker = AccessTools.TypeByName("NonUnoPinata.CompStripChecker");
 internal static readonly MethodInfo? SetShouldStrip = AccessTools.Method(AccessTools.TypeByName("NonUnoPinata.NUPUtility"), "SetShouldStrip");
 static readonly MethodInfo? getStripChecker = stripChecker == null ? null : AccessTools.Method(stripChecker, "GetChecker", new[] { typeof(Thing), typeof(bool) });

 internal static void Register() {
  if (ModSupport.Active(NonUnoPinata)) ModSupport.Register(StripKind, ApplyStrip);
 }

 /// <summary>The player's click: sent instead of run. <paramref name="comp"/> belongs to the item.</summary>
 internal static bool SendStrip(bool value, ThingComp? comp, Pawn? pawn, ThingWithComps? holder) {
  if (!MpApi.MpBridge.Capturing) return true;
  var item = comp?.parent;
  if (item == null || pawn == null || holder == null || item.thingIDNumber <= 0) return true;
  ModSupport.Submit(StripKind, holder.MapHeld, pawn.thingIDNumber + "," + holder.thingIDNumber, target: item.thingIDNumber, z: value ? 1 : 0);
  return false;
 }

 static string? ApplyStrip(Intent c) {
  if (SetShouldStrip == null || getStripChecker == null) return "Non uno Pinata has changed; this mark cannot be replayed";
  var p = c.Option.Split(',');
  if (p.Length != 2 || !int.TryParse(p[0], out int pawnId) || !int.TryParse(p[1], out int holderId)) return "Invalid command";
  var item = EditAddress.FindThing(c.Target);
  var pawn = EditAddress.FindThing(pawnId) as Pawn;
  var holder = holderId == pawnId ? pawn : EditAddress.FindThing(holderId) as ThingWithComps;
  if (item == null || pawn == null || holder == null) return "The item is no longer there";
  // The mod adds the strip designation through Designator_Strip, whose map is Find.CurrentMap: the
  // holder's map on every peer, not the one each player looks at.
  var map = holder.MapHeld;
  if (map == null) return "The item is no longer there";
  try {
   return MapContext.Run<string?>(map, () => {
    var comp = getStripChecker.Invoke(null, new object[] { item, false });
    if (comp == null) return "The item is no longer there";
    SetShouldStrip.Invoke(null, new object[] { c.Z == 1, comp, pawn, holder });
    return null;
   });
  } catch (TargetInvocationException e) { return "Marking failed: " + (e.InnerException?.Message ?? e.Message); }
 }
}

[ForMod(GearMarkSupport.NonUnoPinata)]
[HarmonyPatch]
static class NonUnoPinataStripPatch {
 static bool Prepare() => GearMarkSupport.SetShouldStrip != null;
 static MethodBase TargetMethod() => GearMarkSupport.SetShouldStrip!;
 [HarmonyPriority(Priority.First)]
 // Positional: the parameter names belong to the mod.
 static bool Prefix(bool __0, ThingComp __1, Pawn __2, ThingWithComps __3) => GearMarkSupport.SendStrip(__0, __1, __2, __3);
}
}
