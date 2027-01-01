using System.Collections;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>
/// Vanilla Furniture Expanded - Factory: with several autofarmers selected, the plant button collects the others while
/// the buttons are drawn. A replayed press builds one button anew, so the choice reached one autofarmer only: the
/// others are now taken from the selection that travels with the command.
/// </summary>
[ForMod("VanillaExpanded.VFEFactory")]
[HarmonyPatch]
static class AutofarmerSelectionFix {
 const string TypeName = "VanillaFurnitureExpandedFactory.Command_SetPlantToGrowAutofarmer";
 static FieldInfo? settable, settables;

 static bool Prepare() {
  if (AccessTools.TypeByName(TypeName) is not { } type) return false;
  settable = AccessTools.Field(type, "settable");
  settables = AccessTools.Field(type, "settables");
  return settable != null && settables != null && Target != null;
 }

 static MethodBase? Target => AccessTools.Method(TypeName + ":ProcessInput");
 static MethodBase TargetMethod() => Target!;

 static void Prefix(object __instance) {
  if (!Session.LockstepControllingClock || settable!.GetValue(__instance) is not { } own) return;
  var list = (IList?)settables!.GetValue(__instance);
  if (list == null) settables.SetValue(__instance, list = (IList)System.Activator.CreateInstance(settables.FieldType)!);
  if (!list.Contains(own)) list.Add(own);
  foreach (var other in Find.Selector.SelectedObjects.Where(o => o.GetType() == own.GetType()))
   if (!list.Contains(other)) list.Add(other);
 }
}
}
