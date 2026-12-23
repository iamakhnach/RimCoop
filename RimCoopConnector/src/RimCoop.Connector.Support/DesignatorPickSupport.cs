namespace RimCoop {
/// <summary>
/// Designators of mods that keep the player's choice from their menu in their own field: the choice goes with the
/// command, so every computer designates with what the clicking player picked.
///  - Replace Stuff: the material of the "Replace" tool;
///  - QualityBuilder: the minimum quality of the "skilled builders only" tool.
/// </summary>
internal static class DesignatorPickSupport {
 internal static void Register() {
  Add("Memegoddess.ReplaceStuff", "Replace_Stuff.Designator_ReplaceStuff", "stuffDef");
  Add("hatti.qualitybuilder", "QualityBuilder._Designator_SkilledBuilder", "curQualityCat");
 }

 static void Add(string mod, string type, string field) {
  if (ModSupport.Active(mod)) NativeDesignatorInputPatch.PickFields[type] = field;
 }
}
}
