using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// Smart Medicine. Its own settings live in game components that the mod's windows write directly:
///  - medicine stock (gear tab, stock window, copy / paste / clear): each change is sent;
///  - medicine for one injury and "bed rest" (right-click in the health tab): the menu's choices are sent;
///  - "unlimited surgery" (health tab, assign table, default in the medical defaults window): sent.
/// The copied stock stays each player's own.
/// </summary>
internal static class SmartMedicineSupport {
 internal const string PackageId = "Memegoddess.SmartMedicine";

 static Type? Named(string name) => AccessTools.TypeByName("SmartMedicine." + name);
 static MethodInfo? Of(string type, string method, params Type[] args) => Named(type) is Type t ? AccessTools.Method(t, method, args.Length == 0 ? null : args) : null;

 internal static MethodInfo? SetCount => Of("StockUpUtility", "SetStockCount", typeof(Pawn), typeof(ThingDef), typeof(int));
 internal static MethodInfo? Stop => Of("StockUpUtility", "StockUpStop", typeof(Pawn), typeof(ThingDef));
 internal static MethodInfo? Clear => Of("StockUpUtility", "StockUpClearSettings");
 internal static MethodInfo? Paste => Of("StockUpUtility", "StockUpPasteSettings");
 internal static MethodInfo? AsCounts => Of("StockUpUtility", "StockUpSettingsAsCounts");
 internal static MethodInfo? CareMenu => Of("HediffRowPriorityCare", "CreateCareMenuOptionsWithList");
 internal static MethodInfo? DefaultsDraw => Of("SurgeryUnlimited.SurgeryUnlimitedSetting", "Postfix");

 internal static void Register() {
  Try("medicine stock", () => {
   MpApi.MpBridge.SyncMethod(SetCount!, a => CallSync.Replaying > 0 || Count((Pawn)a[0]!, (ThingDef)a[1]!) == (int)a[2]!);
   MpApi.MpBridge.SyncMethod(Stop!, a => CallSync.Replaying > 0 || Count((Pawn)a[0]!, (ThingDef)a[1]!) == null);
   Own(nameof(ClearStock)); Own(nameof(PasteStock));
   if (Named("Dialog_StockUp") is Type dialog) ModWindowWatch.LeaveAlone(dialog);
  });
  Try("medicine per injury", () => Own(nameof(SetCare)));
  Try("unlimited surgery", () => {
   var component = Named("SurgeryUnlimited.SurgeryUnlimitedGameComponent")!;
   MpApi.MpBridge.SyncMethod(AccessTools.Method(component, "Set"), a => Unlimited().Contains((Pawn)a[0]!) == (bool)a[1]!);
   Own(nameof(SetUnlimitedDefault));
  });
  Log.Message("[RimCoop] Co-op support for Smart Medicine enabled.");
 }

 static void Own(string name) => MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(SmartMedicineSupport), name));

 static void Try(string what, Action register) {
  try { register(); }
  catch (Exception e) { Log.Warning("[RimCoop] Smart Medicine: " + what + " is not synchronized and will desynchronize the game: " + e); }
 }

 // ---- stock ----

 internal static IDictionary Stocks() {
  var component = AccessTools.Method(Named("SmartMedicineGameComp"), "Get").Invoke(null, null);
  var settings = AccessTools.Field(Named("SmartMedicineGameComp"), "settings").GetValue(component)!;
  return (IDictionary)AccessTools.Property(settings.GetType(), "Dictionary").GetValue(settings)!;
 }

 /// <summary>One pawn's list: the mod wraps each dictionary in a class of its own.</summary>
 static Dictionary<ThingDef, int> Inner(object wrapper) => (Dictionary<ThingDef, int>)AccessTools.Property(wrapper.GetType(), "Dictionary").GetValue(wrapper)!;

 internal static List<ThingDefCount> Counts(Pawn pawn) {
  var all = Stocks();
  return all.Contains(pawn) ? Inner(all[pawn]!).Select(p => new ThingDefCount(p.Key, p.Value)).ToList() : new List<ThingDefCount>();
 }

 static int? Count(Pawn pawn, ThingDef def) {
  var all = Stocks();
  return all.Contains(pawn) && Inner(all[pawn]!).TryGetValue(def, out var count) ? count : (int?)null;
 }

 internal static void ClearStock(Pawn pawn) => Stocks().Remove(pawn);

 internal static void PasteStock(Pawn to, Pawn from) {
  var all = Stocks();
  if (!all.Contains(from)) return;
  var source = all[from]!;
  all[to] = Activator.CreateInstance(source.GetType(), new Dictionary<ThingDef, int>(Inner(source)));
 }

 internal static Pawn? Copied() => (Pawn?)Of("StockUpUtility", "CopiedPawn")?.Invoke(null, null);

 // ---- medicine per injury ----

 /// <summary>-2: the "bed rest" switch; -1: the default care; 0..4: a medical care category.</summary>
 internal static void SetCare(Pawn pawn, List<int> ids, int choice) {
  var hediffs = ids.Select(id => pawn.health.hediffSet.hediffs.FirstOrDefault(h => h.loadID == id)).Where(h => h != null).ToList();
  if (hediffs.Count == 0) return;
  var comp = Named("PriorityCareSettingsComp")!;
  var care = (IDictionary)AccessTools.Method(comp, "Get").Invoke(null, null)!;
  var ignored = (HashSet<Hediff>)AccessTools.Method(comp, "GetIgnore").Invoke(null, null)!;
  if (choice == -2) {
   if (ignored.Contains(hediffs[0])) ignored.RemoveWhere(h => hediffs.Contains(h));
   else foreach (var h in hediffs) ignored.Add(h);
  } else if (choice == -1) care.Remove(hediffs[0]);
  else foreach (var h in hediffs) care[h] = (MedicalCareCategory)choice;
 }

 // ---- unlimited surgery ----

 static object UnlimitedComponent() => AccessTools.Method(Named("SurgeryUnlimited.SurgeryUnlimitedGameComponent"), "Get").Invoke(null, null)!;
 static HashSet<Pawn> Unlimited() => (HashSet<Pawn>)AccessTools.Field(Named("SurgeryUnlimited.SurgeryUnlimitedGameComponent"), "surgeryUnlimited").GetValue(UnlimitedComponent())!;
 internal static bool UnlimitedDefault {
  get => (bool)AccessTools.Field(Named("SurgeryUnlimited.SurgeryUnlimitedGameComponent"), "surgeryUnlimitedDefault").GetValue(UnlimitedComponent())!;
  set => AccessTools.Field(Named("SurgeryUnlimited.SurgeryUnlimitedGameComponent"), "surgeryUnlimitedDefault").SetValue(UnlimitedComponent(), value);
 }
 internal static void SetUnlimitedDefault(bool value) => UnlimitedDefault = value;
}

[ForMod(SmartMedicineSupport.PackageId)]
[HarmonyPatch]
static class SmartMedicineClearPatch {
 static bool Prepare() => SmartMedicineSupport.Clear != null;
 static MethodBase TargetMethod() => SmartMedicineSupport.Clear!;
 static bool Prefix(Pawn __0) {
  if (!MpApi.MpBridge.Capturing || CallSync.Replaying > 0) return true;
  SmartMedicineSupport.ClearStock(__0);
  return false;
 }
}

[ForMod(SmartMedicineSupport.PackageId)]
[HarmonyPatch]
static class SmartMedicinePastePatch {
 static bool Prepare() => SmartMedicineSupport.Paste != null;
 static MethodBase TargetMethod() => SmartMedicineSupport.Paste!;
 static bool Prefix(Pawn __0) {
  if (!MpApi.MpBridge.Capturing) return true;
  if (SmartMedicineSupport.Copied() is Pawn from) SmartMedicineSupport.PasteStock(__0, from);
  return false;
 }
}

/// <summary>The mod caches a pawn's stock list for some seconds, filled by whoever asked first: a guest who just joined
/// would see another list than the host. In co-op the list is made anew each time.</summary>
[ForMod(SmartMedicineSupport.PackageId)]
[HarmonyPatch]
static class SmartMedicineStockCachePatch {
 static bool Prepare() => SmartMedicineSupport.AsCounts != null;
 static MethodBase TargetMethod() => SmartMedicineSupport.AsCounts!;
 static bool Prefix(Pawn __0, ref List<ThingDefCount> __result) {
  if (!Session.LockstepControllingClock) return true;
  __result = SmartMedicineSupport.Counts(__0);
  return false;
 }
}

[ForMod(SmartMedicineSupport.PackageId)]
[HarmonyPatch]
static class SmartMedicineCareMenuPatch {
 static bool Prepare() => SmartMedicineSupport.CareMenu != null;
 static MethodBase TargetMethod() => SmartMedicineSupport.CareMenu!;
 static void Postfix(List<Hediff> __0, List<FloatMenuOption> __result) {
  // "Bed rest", "default", then the five care categories.
  if (!Session.LockstepInputActive || __0.Count == 0 || __result.Count != 7) return;
  var pawn = __0[0].pawn;
  var ids = __0.Select(h => h.loadID).ToList();
  for (int i = 0; i < __result.Count; i++) {
   int choice = i - 2;
   __result[i].action = () => SmartMedicineSupport.SetCare(pawn, ids, choice);
  }
 }
}

[ForMod(SmartMedicineSupport.PackageId)]
[HarmonyPatch]
static class SmartMedicineDefaultSurgeryPatch {
 static bool Prepare() => SmartMedicineSupport.DefaultsDraw != null;
 static MethodBase TargetMethod() => SmartMedicineSupport.DefaultsDraw!;
 static void Prefix(out bool __state) => __state = Session.LockstepControllingClock && SmartMedicineSupport.UnlimitedDefault;
 static void Postfix(bool __state) {
  if (!MpApi.MpBridge.Capturing) return;
  bool now = SmartMedicineSupport.UnlimitedDefault;
  if (now == __state) return;
  SmartMedicineSupport.UnlimitedDefault = __state;
  SmartMedicineSupport.SetUnlimitedDefault(now);
 }
}
}
