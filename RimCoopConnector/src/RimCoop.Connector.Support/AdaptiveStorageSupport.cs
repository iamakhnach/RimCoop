using System.Reflection;
using HarmonyLib;
using RimCoop.Core;
using Verse;

namespace RimCoop {
/// <summary>
/// Adaptive Storage Framework (and the storage mods built on it: Neat Storage, Workbench Shelf, Fridge,
/// Gravship Storage). Every "drop" in its contents tab — the button on a row, "drop all", "drop some" and
/// dragging a row out — ends in the static ContentsITab.EjectThing(thing, count, offset). In co-op the
/// player's call becomes one command and every peer ejects the same thing at the same tick.
/// </summary>
internal static class AdaptiveStorageSupport {
 internal const string PackageId = "adaptive.storage.framework";
 internal const string EjectKind = "asf.eject";

 internal static readonly MethodInfo? Eject = AccessTools.Method(AccessTools.TypeByName("AdaptiveStorage.ContentsITab"), "EjectThing", new[] { typeof(Thing), typeof(int), typeof(IntVec3) });

 internal static void Register() => ModSupport.Register(EjectKind, ApplyEject);

 /// <summary>The player's click: sent instead of run.</summary>
 internal static bool Send(Thing thing, int count, IntVec3 offset) {
  if (!MpApi.MpBridge.Capturing || thing == null || MpApi.MpBridge.SyncedByMod(Eject)) return true;
  if (thing.thingIDNumber <= 0) { Session.Notify("This item cannot be dropped in co-op"); return false; }
  ModSupport.Submit(EjectKind, thing.MapHeld, offset.x + "," + offset.z, target: thing.thingIDNumber, z: count);
  return false;
 }

 static string? ApplyEject(Intent c) {
  if (Eject == null) return "Adaptive Storage has changed; this drop cannot be replayed";
  var p = c.Option.Split(',');
  if (p.Length != 2 || !int.TryParse(p[0], out int x) || !int.TryParse(p[1], out int z) || c.Z < 1) return "Invalid command";
  var thing = EditAddress.FindThing(c.Target);
  if (thing == null || thing.Destroyed) return "The item is no longer in storage";
  try { Eject.Invoke(null, new object[] { thing, c.Z, new IntVec3(x, 0, z) }); }
  catch (TargetInvocationException e) { return "Drop failed: " + (e.InnerException?.Message ?? e.Message); }
  return null;
 }
}

[ForMod(AdaptiveStorageSupport.PackageId)]
[HarmonyPatch]
static class AdaptiveStorageEjectPatch {
 static bool Prepare() => AdaptiveStorageSupport.Eject != null;
 static MethodBase TargetMethod() => AdaptiveStorageSupport.Eject!;
 [HarmonyPriority(Priority.First)]
 // Positional: the parameter names belong to the mod.
 static bool Prefix(Thing __0, int __1, IntVec3 __2) => AdaptiveStorageSupport.Send(__0, __1, __2);
}
}
