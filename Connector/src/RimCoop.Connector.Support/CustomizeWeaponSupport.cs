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
/// Customize Weapon (CWF). Its window edits a preview copy of the weapon, so it is each player's own screen
/// (the generic window watch leaves it alone); what reaches the colony is sent as a command:
///  - closing the window: the list of modules to install and remove, from which the mod gives a pawn its job;
///  - dye and appearance, which the window writes straight to the real weapon;
///  - the weapon's nickname, the chosen launcher ammunition, and the saved module presets (they are kept in the save).
/// </summary>
internal static class CustomizeWeaponSupport {
 internal const string PackageId = "Vortex.CustomizeWeapon";
 static readonly Harmony harmony = new Harmony("stickeers.rimcoop.customizeweapon");

 static Type dispatcher = null!, data = null!, traitsType = null!, ammo = null!, presets = null!, colorable = null!, renamable = null!, dynamicGraphic = null!;
 static FieldInfo dispatcherWeapon = null!, weaponOf = null!, sessionOf = null!, changedOf = null!;
 static FieldInfo dataType = null!, dataPart = null!, dataTrait = null!, dataModule = null!;
 static MethodInfo dispatch = null!, graphicDirty = null!, savePreset = null!, deletePreset = null!, selectAmmo = null!;
 static PropertyInfo preview = null!, color = null!, nickname = null!, usesDynamic = null!;

 static Type TypeNamed(string name) => AccessTools.TypeByName(name) ?? throw new TypeLoadException(name + " not found");
 static FieldInfo Field(Type type, string name) => AccessTools.Field(type, name) ?? throw new MissingFieldException(type.FullName, name);
 static MethodInfo Method(Type type, string name) => AccessTools.Method(type, name) ?? throw new MissingMethodException(type.FullName, name);
 static PropertyInfo Property(Type type, string name) => AccessTools.Property(type, name) ?? throw new MissingMemberException(type.FullName, name);
 static HarmonyMethod Own(string name) => new HarmonyMethod(typeof(CustomizeWeaponSupport), name);

 internal static void Register() {
  try {
   dispatcher = TypeNamed("CWF.Controllers.JobDispatcher");
   data = TypeNamed("CWF.ModificationData");
   colorable = TypeNamed("CWF.CompColorable");
   renamable = TypeNamed("CWF.CompRenamable");
   dynamicGraphic = TypeNamed("CWF.CompDynamicGraphic");
   ammo = TypeNamed("CWF.CompAbilityProvider");
   presets = TypeNamed("CWF.AssemblyPresetManager");
   var controller = TypeNamed("CWF.Controllers.InteractionController");
   var session = TypeNamed("CWF.ModificationSession");
   var window = TypeNamed("CWF.WeaponWindow");
   dispatcherWeapon = Field(dispatcher, "<weapon>P");
   weaponOf = Field(controller, "<weapon>P");
   sessionOf = Field(controller, "<session>P");
   changedOf = Field(controller, "<onDataChanged>P");
   dataType = Field(data, "Type"); dataPart = Field(data, "Part"); dataTrait = Field(data, "Trait"); dataModule = Field(data, "ModuleDef");
   dispatch = Method(dispatcher, "Dispatch");
   graphicDirty = Method(dynamicGraphic, "Notify_ThingGraphicDirty");
   preview = Property(session, "PreviewWeapon");
   color = Property(colorable, "ColorDef");
   nickname = Property(renamable, "Nickname");
   usesDynamic = Property(dynamicGraphic, "UseDynamicTextures");
   var applyColor = Method(controller, "ApplyColor");
   var applyAppearance = Method(controller, "ApplyAppearance");
   savePreset = Method(presets, "SavePreset");
   deletePreset = Method(presets, "DeletePreset");
   selectAmmo = Method(ammo, "SelectLauncherAmmo");
   traitsType = typeof(Dictionary<,>).MakeGenericType(savePreset.GetParameters()[2].ParameterType.GetGenericArguments());
   var rename = nickname.GetSetMethod(true) ?? throw new MissingMethodException(renamable.FullName, "set_Nickname");
   foreach (var name in new[] { nameof(SendModules), nameof(SetColor), nameof(SetAppearance), nameof(Rename), nameof(SavePreset), nameof(DeletePreset), nameof(SelectAmmo) })
    MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(CustomizeWeaponSupport), name));
   harmony.Patch(dispatch, prefix: Own(nameof(DispatchPrefix)));
   harmony.Patch(applyColor, prefix: Own(nameof(ColorPrefix)));
   harmony.Patch(applyAppearance, prefix: Own(nameof(AppearancePrefix)));
   harmony.Patch(rename, prefix: Own(nameof(RenamePrefix)));
   harmony.Patch(savePreset, prefix: Own(nameof(SavePresetPrefix)));
   harmony.Patch(deletePreset, prefix: Own(nameof(DeletePresetPrefix)));
   harmony.Patch(selectAmmo, prefix: Own(nameof(AmmoPrefix)));
   // Only now: without the patches the window stays under the generic watch.
   ModWindowWatch.LeaveAlone(window);
   Log.Message("[RimCoop] Co-op support for Customize Weapon enabled.");
  } catch (Exception e) { Log.Warning("[RimCoop] Customize Weapon: its window is not synchronized and will desynchronize the game: " + e); }
 }

 // ---- modules: the mod's own job, given on every computer ----

 static bool DispatchPrefix(object __instance, IList __0) {
  if (!MpApi.MpBridge.Capturing || __0 == null || __0.Count == 0) return true;
  var entries = new List<string>();
  foreach (var item in __0)
   entries.Add(string.Join("|", new[] {
    Convert.ToInt32(dataType.GetValue(item)).ToString(), (dataPart.GetValue(item) as Def)?.defName ?? "",
    (dataTrait.GetValue(item) as Def)?.defName ?? "", (dataModule.GetValue(item) as Def)?.defName ?? "" }));
  SendModules((Thing)dispatcherWeapon.GetValue(__instance), string.Join(";", entries));
  return false;
 }

 static void SendModules(Thing weapon, string entries) {
  if (weapon == null || weapon.Destroyed) return;
  var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(data));
  foreach (var entry in entries.Split(';')) {
   var p = entry.Split('|');
   if (p.Length != 4 || !int.TryParse(p[0], out int type)) return;
   var item = Activator.CreateInstance(data);
   dataType.SetValue(item, Enum.ToObject(dataType.FieldType, type));
   dataPart.SetValue(item, Named(dataPart.FieldType, p[1]));
   dataTrait.SetValue(item, Named(dataTrait.FieldType, p[2]));
   dataModule.SetValue(item, Named(dataModule.FieldType, p[3]));
   list.Add(item);
  }
  dispatch.Invoke(Activator.CreateInstance(dispatcher, weapon), new object[] { list });
 }

 static Def? Named(Type type, string name) => name.Length == 0 ? null : GenDefDatabase.GetDefSilentFail(type, name, false);

 // ---- dye and appearance: the preview here, the weapon everywhere ----

 static Thing Preview(object controller) => (Thing)preview.GetValue(sessionOf.GetValue(controller));
 static void Changed(object controller) => ((Action)changedOf.GetValue(controller)).Invoke();
 static ThingComp? Comp(Thing thing, Type type) => (thing as ThingWithComps)?.AllComps.FirstOrDefault(type.IsInstanceOfType);

 static bool ColorPrefix(object __instance, ColorDef __0) {
  if (!MpApi.MpBridge.Capturing) return true;
  SetColor((Thing)weaponOf.GetValue(__instance), __0);
  var comp = Comp(Preview(__instance), colorable);
  if (comp != null) color.SetValue(comp, __0);
  Changed(__instance);
  return false;
 }

 static void SetColor(Thing weapon, ColorDef dye) {
  var comp = weapon == null ? null : Comp(weapon, colorable);
  if (comp != null) color.SetValue(comp, dye);
 }

 static bool AppearancePrefix(object __instance, ThingStyleDef __0, bool __1) {
  if (!MpApi.MpBridge.Capturing) return true;
  SetAppearance((Thing)weaponOf.GetValue(__instance), __0, __1);
  Restyle(Preview(__instance), __0, __1);
  Changed(__instance);
  return false;
 }

 static void SetAppearance(Thing weapon, ThingStyleDef style, bool dynamicTextures) {
  if (weapon == null) return;
  Restyle(weapon, style, dynamicTextures);
  graphicDirty.Invoke(null, new object[] { weapon });
 }

 static void Restyle(Thing thing, ThingStyleDef style, bool dynamicTextures) {
  if (thing.StyleDef != style) thing.StyleDef = style;
  var comp = Comp(thing, dynamicGraphic);
  if (comp != null && (bool)usesDynamic.GetValue(comp) != dynamicTextures) usesDynamic.SetValue(comp, dynamicTextures);
 }

 // ---- nickname ----

 static bool RenamePrefix(object __instance, string __0) {
  var weapon = ((ThingComp)__instance).parent;
  // The window's preview copy is nowhere in the game: its name is this player's own.
  if (!MpApi.MpBridge.Capturing || weapon == null || !weapon.Spawned && weapon.ParentHolder == null) return true;
  Rename(weapon, __0 ?? "");
  return false;
 }

 static void Rename(Thing weapon, string name) {
  var comp = weapon == null ? null : Comp(weapon, renamable);
  if (comp != null) nickname.SetValue(comp, name);
 }

 // ---- launcher ammunition ----

 static bool AmmoPrefix(object __instance, AbilityDef __0) {
  if (!MpApi.MpBridge.Capturing) return true;
  SelectAmmo(((ThingComp)__instance).parent, __0);
  return false;
 }

 static void SelectAmmo(Thing weapon, AbilityDef ability) {
  var comp = weapon == null ? null : Comp(weapon, ammo);
  if (comp != null) selectAmmo.Invoke(comp, new object[] { ability });
 }

 // ---- module presets (a game component of the mod) ----

 static bool SavePresetPrefix(Thing __0, string __1, IEnumerable __2) {
  if (!MpApi.MpBridge.Capturing) return true;
  var entries = new List<string>();
  foreach (var pair in __2) {
   var part = pair.GetType().GetProperty("Key")!.GetValue(pair) as Def;
   var trait = pair.GetType().GetProperty("Value")!.GetValue(pair) as Def;
   if (part != null && trait != null) entries.Add(part.defName + "|" + trait.defName);
  }
  SavePreset(__0, __1 ?? "", string.Join(";", entries));
  return false;
 }

 static void SavePreset(Thing weapon, string name, string entries) {
  var component = weapon == null ? null : Current.Game.GetComponent(presets);
  if (component == null) return;
  var traits = (IDictionary)Activator.CreateInstance(traitsType);
  var types = traitsType.GetGenericArguments();
  foreach (var entry in entries.Split(';')) {
   var p = entry.Split('|');
   if (p.Length == 2 && Named(types[0], p[0]) is Def part && Named(types[1], p[1]) is Def trait) traits[part] = trait;
  }
  savePreset.Invoke(component, new object?[] { weapon, name, traits });
 }

 static bool DeletePresetPrefix(ThingDef __0, string __1, ref bool __result) {
  if (!MpApi.MpBridge.Capturing) return true;
  DeletePreset(__0, __1);
  __result = true;
  return false;
 }

 static void DeletePreset(ThingDef weapon, string name) {
  var component = Current.Game.GetComponent(presets);
  if (component != null) deletePreset.Invoke(component, new object[] { weapon, name });
 }
}
}
