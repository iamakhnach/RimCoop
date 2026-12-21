using System;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimCoop.Core;
using Verse;

namespace RimCoop {
/// <summary>
/// Simple Sidearms. The weapon panel is a button of the mod's own: which icon was clicked is known only on the computer
/// that drew it, so replaying the press did nothing. The panel is pressed locally, what it calls is synchronized
/// (sync-catalog.txt: equip, drop and the pawn's weapon memory), and the one field it writes itself, the main
/// weapon mode, is sent as ss.mode. The mod's hooks on drafting and on the gear tab's drop also write the memory:
/// in the player's interface they wait, and run when the order itself runs on every computer.
/// </summary>
internal static class SimpleSidearmsSupport {
 internal const string PackageId = "PeteTimesSix.SimpleSidearms";
 const string ModeKind = "ss.mode";

 static readonly Type? gizmo = AccessTools.TypeByName("SimpleSidearms.rimworld.Gizmo_SidearmsList");
 static readonly Type? memory = AccessTools.TypeByName("SimpleSidearms.rimworld.CompSidearmMemory");
 static readonly FieldInfo? gizmoMemory = gizmo == null ? null : AccessTools.Field(gizmo, "pawnMemory");
 static readonly FieldInfo? mode = memory == null ? null : AccessTools.Field(memory, "primaryWeaponMode");

 internal static bool Available => gizmoMemory != null && mode != null;
 internal static MethodBase? Method(string type, string name) => AccessTools.TypeByName(type) is Type t ? AccessTools.Method(t, name) : null;

 internal static void Register() => ModSupport.Register(ModeKind, ApplyMode);

 /// <summary>The main weapon mode before a click, or -1 when the click is not the player's in a co-op game.</summary>
 internal static int ModeBefore(object panel) =>
  MpApi.MpBridge.Capturing && gizmoMemory?.GetValue(panel) is ThingComp comp ? Convert.ToInt32(mode!.GetValue(comp)) : -1;

 internal static void SendModeIfChanged(object panel, int before) {
  if (before < 0 || !(gizmoMemory?.GetValue(panel) is ThingComp comp) || comp.parent == null) return;
  int now = Convert.ToInt32(mode!.GetValue(comp));
  if (now == before) return;
  mode.SetValue(comp, Enum.ToObject(mode.FieldType, before));
  ModSupport.Submit(ModeKind, comp.parent.MapHeld, "", target: comp.parent.thingIDNumber, z: now);
 }

 static string? ApplyMode(Intent c) {
  if (!Available) return "Simple Sidearms has changed; this choice cannot be replayed";
  if (!Enum.IsDefined(mode!.FieldType, Enum.ToObject(mode.FieldType, c.Z))) return "Invalid command";
  var comp = (EditAddress.FindThing(c.Target) as ThingWithComps)?.AllComps.FirstOrDefault(x => memory!.IsInstanceOfType(x));
  if (comp == null) return "The pawn is no longer there";
  mode.SetValue(comp, Enum.ToObject(mode.FieldType, c.Z));
  return null;
 }
}

/// <summary>A weapon type with its material, as the mod's methods take it: the two defs, without the cached pair.</summary>
internal sealed class SidearmPairCodec : MpApi.IMpTypeCodec {
 readonly Type pair;
 readonly FieldInfo thing, stuff;
 readonly ConstructorInfo create;
 SidearmPairCodec(Type pair) {
  this.pair = pair;
  thing = AccessTools.Field(pair, "thing"); stuff = AccessTools.Field(pair, "stuff");
  create = AccessTools.Constructor(pair, new[] { typeof(ThingDef), typeof(ThingDef) });
 }

 internal static SidearmPairCodec? TryCreate() {
  var type = AccessTools.TypeByName("SimpleSidearms.rimworld.ThingDefStuffDefPair");
  if (type == null || AccessTools.Field(type, "thing") == null || AccessTools.Field(type, "stuff") == null || AccessTools.Constructor(type, new[] { typeof(ThingDef), typeof(ThingDef) }) == null) return null;
  return new SidearmPairCodec(type);
 }

 public bool Handles(Type t) => t == pair;
 public void Write(BinaryWriter w, object value, Type type) {
  w.Write((thing.GetValue(value) as ThingDef)?.defName ?? "");
  w.Write((stuff.GetValue(value) as ThingDef)?.defName ?? "");
 }
 public object? Read(BinaryReader r, Type type) {
  ThingDef? Def(string name) => name == "" ? null : DefDatabase<ThingDef>.GetNamedSilentFail(name) ?? throw new InvalidDataException("Unknown def " + name);
  var first = Def(r.ReadString()); var second = Def(r.ReadString());
  return create.Invoke(new object?[] { first, second });
 }
}

[ForMod(SimpleSidearmsSupport.PackageId)]
[HarmonyPatch]
static class SidearmsPanelPatch {
 static bool Prepare() => SimpleSidearmsSupport.Available;
 static MethodBase TargetMethod() => SimpleSidearmsSupport.Method("SimpleSidearms.rimworld.Gizmo_SidearmsList", "GizmoOnGUI")!;
 static void Prefix(Command __instance) => GizmoInput.ForceLocal(__instance);
}

[ForMod(SimpleSidearmsSupport.PackageId)]
[HarmonyPatch]
static class SidearmsModePatch {
 static bool Prepare() => SimpleSidearmsSupport.Available;
 static MethodBase TargetMethod() => SimpleSidearmsSupport.Method("SimpleSidearms.rimworld.Gizmo_SidearmsList", "handleInteraction")!;
 static void Prefix(object __instance, out int __state) => __state = SimpleSidearmsSupport.ModeBefore(__instance);
 static void Postfix(object __instance, int __state) => SimpleSidearmsSupport.SendModeIfChanged(__instance, __state);
}

/// <summary>The mod's own hooks that write the weapon memory wait for the shared simulation.</summary>
[ForMod(SimpleSidearmsSupport.PackageId)]
[HarmonyPatch]
static class SidearmsInterfaceHooksPatch {
 static System.Collections.Generic.IEnumerable<MethodBase> Targets() => new[] {
  SimpleSidearmsSupport.Method("PeteTimesSix.SimpleSidearms.Intercepts.Pawn_DraftController_Drafted_Setter_Postfix", "DraftedSetter"),
  SimpleSidearmsSupport.Method("PeteTimesSix.SimpleSidearms.Intercepts.ITab_Pawn_Gear_InterfaceDrop_Prefix", "InterfaceDrop"),
 }.Where(m => m != null).Select(m => m!);
 static bool Prepare() => Targets().Any();
 static System.Collections.Generic.IEnumerable<MethodBase> TargetMethods() => Targets();
 static bool Prefix() => !MpApi.MpBridge.Capturing;
}
}
