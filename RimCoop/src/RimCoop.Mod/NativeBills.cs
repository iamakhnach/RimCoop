using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// Bills that the work-table commands do not cover: bills on any other bill giver (mod buildings,
/// pawns), a pasted bill with all its settings, deleting such bills and moving a bill by more than one
/// place. They travel as a Dialog "Bill" command (op 17) with the bill giver's address: "add" carries the
/// recipe, the style and the settings that differ from a new bill of that recipe; every peer makes the
/// same new bill, applies the same settings and adds it at the same tick.
/// </summary>
internal static class BillSync {
 const char Sep = '\u001d';
 static readonly AccessTools.FieldRef<UniqueIDsManager, int> nextBillId = AccessTools.FieldRefAccess<UniqueIDsManager, int>("nextBillID");

 static Thing? Giver(BillStack stack) => stack.billGiver as Thing;
 static string MapOf(Thing t) => (t.MapHeld ?? Find.CurrentMap ?? Find.AnyPlayerHomeMap)?.uniqueID.ToString() ?? "";

 static void Submit(string action, Thing giver, params string[] parts) =>
  Session.SubmitLockstep(ActionKind.Dialog, 0, value: (int)DialogSync.Op.Bill, def: action, mapId: MapOf(giver), option: EditAddress.Of(giver) + Sep + string.Join(Sep.ToString(), parts));

 /// <summary>A fresh bill of the same recipe and kind, made without using a shared bill ID.</summary>
 static Bill? Fresh(Bill like) {
  ref int next = ref nextBillId(Find.UniqueIDsManager);
  int saved = next;
  try { return Make(like.GetType(), like.recipe, like.precept as Precept_ThingStyle); }
  catch { return null; }
  finally { next = saved; }
 }

 static Bill? Make(Type type, RecipeDef recipe, Precept_ThingStyle? style) {
  if (type == typeof(Bill_Medical)) return new Bill_Medical(recipe, null);
  var made = recipe.MakeNewBill(style);
  if (made.GetType() == type) return made;
  var ctor = AccessTools.Constructor(type, new[] { typeof(RecipeDef), typeof(Precept_ThingStyle) });
  if (ctor != null) return (Bill)ctor.Invoke(new object?[] { recipe, style });
  ctor = AccessTools.Constructor(type, new[] { typeof(RecipeDef) });
  return ctor == null ? null : (Bill)ctor.Invoke(new object[] { recipe });
 }

 /// <summary>BillStack.AddBill from this player's input that the work-table command cannot carry.
 /// Returns true when sent (the local bill is dropped).</summary>
 internal static bool TryAdd(BillStack stack, Bill bill, bool settingsOnlyIfChanged) {
  var giver = Giver(stack);
  if (giver == null || EditAddress.Of(giver) == null) return false;
  var fresh = Fresh(bill);
  if (fresh == null) return false;
  Dictionary<string, string> before, after;
  try { before = EditState.Take(fresh); after = EditState.Take(bill); } catch { return false; }
  var changes = EditState.AsDeltas(EditState.Diff(before, after), before);
  if (settingsOnlyIfChanged && changes.Count == 0) return false;
  string packed = EditState.Pack(changes);
  if (packed.Length > 7000) { Session.Notify("This change is too large to synchronize at once; change fewer items at a time"); return true; }
  string part = bill is Bill_Medical medical && medical.Part != null ? CallCodec.Encode(medical.Part, typeof(BodyPartRecord)) ?? "~" : "~";
  Submit("add", giver, bill.GetType().FullName, bill.recipe.defName, CallCodec.Encode(bill.precept, typeof(Precept_ThingStyle)) ?? "~", part, packed);
  return true;
 }

 internal static bool TryDelete(BillStack stack, Bill bill) {
  var giver = Giver(stack);
  if (giver == null || EditAddress.Of(giver) == null) return false;
  Submit("delete", giver, bill.GetUniqueLoadID());
  return true;
 }

 internal static bool TryReorder(BillStack stack, Bill bill, int offset) {
  var giver = Giver(stack);
  if (giver == null || EditAddress.Of(giver) == null) return false;
  Submit("reorder", giver, bill.GetUniqueLoadID(), offset.ToString(CultureInfo.InvariantCulture));
  return true;
 }

 internal static string? Apply(Intent c) {
  var p = (c.Option ?? "").Split(Sep);
  if (!(EditAddress.Resolve(p[0]) is IBillGiver giver) || giver.BillStack == null) return "The target no longer exists";
  var stack = giver.BillStack;
  switch (c.Def) {
   case "add": {
    if (p.Length != 6) return "Invalid value";
    if (stack.Count >= BillStack.MaxCount) return "Work table has 15 bills already";
    var type = GenTypes.GetTypeInAnyAssembly(p[1]);
    var recipe = DefDatabase<RecipeDef>.GetNamedSilentFail(p[2]);
    if (type == null || !typeof(Bill).IsAssignableFrom(type) || recipe == null) return "Recipe unavailable on this table";
    Bill? bill;
    try {
     var style = (Precept_ThingStyle?)CallCodec.Decode(p[3], typeof(Precept_ThingStyle));
     bill = Make(type, recipe, style);
     if (bill == null) return "Recipe unavailable on this table";
     stack.AddBill(bill);
     if (bill is Bill_Medical medical && p[4] != "~") medical.Part = (BodyPartRecord?)CallCodec.Decode(p[4], typeof(BodyPartRecord));
     EditState.Apply(bill, EditState.Unpack(p[5]));
    } catch (Exception e) { return "Edit not applied: " + e.Message; }
    return null;
   }
   case "delete": {
    var bill = stack.Bills.FirstOrDefault(b => b.GetUniqueLoadID() == p[1]);
    if (bill == null) return "The target no longer exists";
    stack.Delete(bill);
    return null;
   }
   case "reorder": {
    var bill = stack.Bills.FirstOrDefault(b => b.GetUniqueLoadID() == p[1]);
    if (bill == null || p.Length != 3) return "The target no longer exists";
    stack.Reorder(bill, int.Parse(p[2], CultureInfo.InvariantCulture));
    return null;
   }
   default: return "Unknown command";
  }
 }
}
}
