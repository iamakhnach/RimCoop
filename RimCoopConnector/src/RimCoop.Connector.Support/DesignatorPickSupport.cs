namespace RimCoop {
/// <summary>
/// Designators of mods that keep the player's choice from their menu in their own field: the choice goes with the
/// command, so every computer designates with what the clicking player picked.
///  - Replace Stuff: the material of the "Replace" tool;
///  - QualityBuilder: the minimum quality of the "skilled builders only" tool;
///  - Dubs Bad Hygiene: add or remove in the fertilizer area tool, the pipe kind of the "remove plumbing" tool;
/// and the eyedropper of Dub's Paint Shop, which only picks a colour for this player's own tool.
/// </summary>
internal static class DesignatorPickSupport {
 internal static void Register() {
  Add("Memegoddess.ReplaceStuff", "Replace_Stuff.Designator_ReplaceStuff", "stuffDef");
  Add("hatti.qualitybuilder", "QualityBuilder._Designator_SkilledBuilder", "curQualityCat");
  Add("Dubwise.DubsBadHygiene", "DubsBadHygiene.Designator_AreaPlaceFertilizer", "Adding");
  Add("Dubwise.DubsBadHygiene", "DubsBadHygiene.Designator_RemovePlumbing", "RemovalMode");
  if (ModSupport.Active("Dubwise.DubsPaintShop"))
   DesignatorHooks.All.Add((d, method, args) => d.GetType().FullName == "DubRoss.Designator_EyedropperTool_Object" ? DesignatorHook.Local : DesignatorHook.None);
 }

 static void Add(string mod, string type, string field) {
  if (ModSupport.Active(mod)) NativeDesignatorInputPatch.PickFields[type] = field;
 }
}
}
