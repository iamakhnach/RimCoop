using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// RimCoop and RimCoop Connector keep their place in the mod window (ModPlace). A move that would break it is refused
/// the way the game refuses to move an expansion. Every other change of the list (turning mods on, sorting, a saved
/// list, undo) is put right in the next moment of the window. Both work in the new design and in the game's own.
/// Only the window does this: a guest's list taken from the host (ModSync) keeps the host's order exactly.
/// </summary>
internal static class ModPlaces {
 static readonly FieldInfo? Dirty = AccessTools.Field(typeof(Page_ModsConfig), "modListsDirty");
 static readonly FieldInfo? Pending = AccessTools.Field(typeof(Page_ModsConfig), "pendingReorders");
 static readonly FieldInfo? Original = AccessTools.Field(typeof(Page_ModsConfig), "originalModList");
 // The list as last looked at: one that has not changed since the window was opened is left as it is.
 static List<string>? seen;

 static List<string> Now() => ModsConfig.ActiveModsInLoadOrder.Select(m => m.PackageId).ToList();

 static List<ModPlaceEntry> Entries() => ModsConfig.ActiveModsInLoadOrder.Select(m =>
  new ModPlaceEntry(m.PackageId, m.Official, m.LoadBefore.Concat(m.ForceLoadBefore), m.LoadAfter.Concat(m.ForceLoadAfter))).ToList();

 /// <summary>Puts RimCoop and Connector at their place when the list has changed.</summary>
 internal static void Settle(Page_ModsConfig page) {
  // The game moves dragged mods over several frames.
  if (Pending?.GetValue(page) is ICollection pending && pending.Count > 0) return;
  var now = Now();
  if (seen == null) { seen = now; return; }
  if (seen.SequenceEqual(now)) return;
  var entries = Entries();
  var placed = ModPlace.Arrange(entries);
  if (!placed.SequenceEqual(entries)) {
   ModsConfig.SetActiveToList(placed.Select(m => m.Id).ToList());
   Dirty?.SetValue(page, true);
   now = Now();
  }
  seen = now;
 }

 [HarmonyPatch(typeof(Page_ModsConfig), "PreOpen")]
 static class Opened {
  static void Prefix() => seen = null;
  static void Postfix() => seen = Now();
 }

 [HarmonyPatch(typeof(Page_ModsConfig), nameof(Page_ModsConfig.DoWindowContents))]
 static class Drawn {
  [HarmonyPriority(Priority.First)]
  static void Prefix(Page_ModsConfig __instance) => Settle(__instance);
 }

 /// <summary>Closing without saving turns every mod off and on again, which moves RimCoop by its rules: the order the
 /// window was opened with is put back.</summary>
 [HarmonyPatch(typeof(Page_ModsConfig), "DiscardChanges")]
 static class Discarded {
  static void Postfix(Page_ModsConfig __instance) {
   if (!(Original?.GetValue(__instance) is List<ModMetaData> original)) return;
   ModsConfig.SetActiveToList(original.Where(m => m.Active).Select(m => m.PackageId).Concat(Now()).Distinct().ToList());
  }
 }

 [HarmonyPatch(typeof(ModsConfig), nameof(ModsConfig.TryReorder))]
 static class Moved {
  static bool Prefix(int __0, int __1, ref string? __2, ref bool __result) {
   var mods = ModsConfig.ActiveModsInLoadOrder.ToList();
   var refusal = ModPlace.Refusal(Entries(), __0, __1);
   if (refusal == ModPlaceRefusal.None) return true;
   __2 = Reason(refusal, mods, mods[__0]);
   __result = false;
   return false;
  }

  static string Reason(ModPlaceRefusal refusal, List<ModMetaData> mods, ModMetaData moved) {
   string? Name(string id) => mods.FirstOrDefault(m => m.SamePackageId(id, true))?.Name;
   string game = mods.First(m => m.Official).Name;
   string? rimCoop = Name(ModPlace.RimCoop), connector = Name(ModPlace.Connector);
   switch (refusal) {
    case ModPlaceRefusal.Connector when rimCoop != null: return CoopUi.T("ModList.PlaceAfter", moved.Name, rimCoop);
    case ModPlaceRefusal.RimCoop:
    case ModPlaceRefusal.Connector: return CoopUi.T("ModList.PlaceAfterGame", moved.Name);
    // The game's own words for its own mods.
    case ModPlaceRefusal.Harmony: return "ModReorderConflict_MustLoadBefore".Translate(moved.Name, game);
    case ModPlaceRefusal.OfficialBeforeHarmony: return "ModReorderConflict_MustLoadAfter".Translate(moved.Name, Name(ModPlace.Harmony));
    case ModPlaceRefusal.OfficialAfterRimCoop: return "ModReorderConflict_MustLoadBefore".Translate(moved.Name, rimCoop ?? connector);
    default: return CoopUi.T("ModList.PlaceTaken", moved.Name, string.Join(", ", new[] { rimCoop, connector }.Where(n => n != null)));
   }
  }
 }
}
}
