using Verse;
using HarmonyLib;
namespace RimCoop {
/// <summary>
/// Designators of mods that keep the player's choice from their menu in their own field: the choice goes with the
/// command, so every computer designates with what the clicking player picked.
///  - Replace Stuff: the material of the "Replace" tool;
///  - QualityBuilder: the minimum quality of the "skilled builders only" tool;
///  - Dubs Bad Hygiene: add or remove in the fertilizer area tool, the pipe kind of the "remove plumbing" tool;
/// and Dub's Paint Shop's colour.
/// </summary>
internal static class DesignatorPickSupport {
 internal static void Register() {
  Add("Memegoddess.ReplaceStuff", "Replace_Stuff.Designator_ReplaceStuff", "stuffDef");
  Add("hatti.qualitybuilder", "QualityBuilder._Designator_SkilledBuilder", "curQualityCat");
  Add("Dubwise.DubsBadHygiene", "DubsBadHygiene.Designator_AreaPlaceFertilizer", "Adding");
  Add("Dubwise.DubsBadHygiene", "DubsBadHygiene.Designator_RemovePlumbing", "RemovalMode");
  if (ModSupport.Active("Dubwise.DubsPaintShop")) PaintShop();
 }

 /// <summary>The paint tool keeps its colour in the mod's static fields, set on each click before the cells are
 /// designated: the setting is sent to everyone. Both eyedroppers only pick a colour.</summary>
 static void PaintShop() {
  DesignatorHooks.All.Add((d, method, args) => d.GetType().FullName is "DubRoss.Designator_EyedropperTool_Object" or "DubRoss.Designator_EyedropperTool_Pixel" ? DesignatorHook.Local : DesignatorHook.None);
  var choose = AccessTools.Method("DubRoss.PaintTool:pumpachump");
  if (choose != null) MpApi.MpBridge.SyncMethod(choose);
  else Log.Warning("[RimCoop] Dub's Paint Shop: the paint tool changed, its colour is not synchronized.");
 }

 static void Add(string mod, string type, string field) {
  if (ModSupport.Active(mod)) NativeDesignatorInputPatch.PickFields[type] = field;
 }
}
}
