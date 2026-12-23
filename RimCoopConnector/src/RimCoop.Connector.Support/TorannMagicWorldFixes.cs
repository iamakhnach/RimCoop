using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>A RimWorld of Magic, the living wall: it looks for a target and a path on threads of its own, and the answer
/// arrives at a different tick on every computer. In a shared game the same work is done on the spot.</summary>
[ForMod(TorannMagicSupport.PackageId)]
[HarmonyPatch]
static class TorannMagicThreadPatch {
 static MethodBase? Target => AccessTools.TypeByName("TorannMagic.FlyingObject_LivingWall") is { } t ? AccessTools.DeclaredMethod(t, "TickInterval") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
  var create = AccessTools.Constructor(typeof(Thread), new[] { typeof(ThreadStart) });
  foreach (var i in instructions) {
   if (i.opcode == OpCodes.Newobj && Equals(i.operand, create)) { i.opcode = OpCodes.Call; i.operand = AccessTools.Method(typeof(TorannMagicThreadPatch), nameof(Make)); }
   yield return i;
  }
 }
 public static Thread Make(ThreadStart work) {
  if (!Session.LockstepControllingClock) return new Thread(work);
  work();
  return new Thread(() => { });
 }
}

/// <summary>Spells and portals that open the world map from inside the game: every computer would get the cursor, and each
/// choice would happen on that computer alone. They are refused in a shared game.</summary>
[ForMod(TorannMagicSupport.PackageId)]
[HarmonyPatch]
static class TorannMagicWorldTargetPatch {
 static IEnumerable<MethodBase> Methods() {
  var owner = AccessTools.TypeByName("TorannMagic.TorannMagicMod");
  if (owner == null) yield break;
  foreach (var type in AccessTools.GetTypesFromAssembly(owner.Assembly))
   if (AccessTools.DeclaredMethod(type, "StartChoosingDestination") is { } method && method.ReturnType == typeof(void) && method.GetMethodBody() != null) yield return method;
 }
 static bool Prepare() => Methods().Any();
 static IEnumerable<MethodBase> TargetMethods() => Methods();
 static bool Prefix() {
  if (!Session.LockstepControllingClock) return true;
  Session.Notify("This spell picks a place on the world map and does not work in a co-op game yet");
  return false;
 }
}

/// <summary>Weapon damage of a pawn is kept for some 40 seconds and also filled by tooltips, so computers kept different
/// numbers. In a shared game it is counted anew.</summary>
[ForMod(TorannMagicSupport.PackageId)]
[HarmonyPatch]
static class TorannMagicDamageCachePatch {
 static readonly string[] Names = { "GetSkillDamage", "GetSkillDamage_Melee", "GetSkillDamage_Range" };
 static IEnumerable<MethodBase> Methods() {
  if (AccessTools.TypeByName("TorannMagic.TM_Calc") is not { } calc) yield break;
  foreach (var name in Names) if (AccessTools.GetDeclaredMethods(calc).FirstOrDefault(m => m.Name == name) is { } method) yield return method;
 }
 static bool Prepare() => Methods().Any();
 static IEnumerable<MethodBase> TargetMethods() => Methods();
 static void Prefix(MethodBase __originalMethod) {
  if (!Session.LockstepControllingClock) return;
  var timer = __originalMethod.Name == "GetSkillDamage" ? "DamageCacheTimer" : __originalMethod.Name.EndsWith("Melee", StringComparison.Ordinal) ? "DamageCacheTimer_Melee" : "DamageCacheTimer_Ranged";
  AccessTools.Field(__originalMethod.DeclaringType, timer)?.SetValue(null, 0);
 }
}
}
