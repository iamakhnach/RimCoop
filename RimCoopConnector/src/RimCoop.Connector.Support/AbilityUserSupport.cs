using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// The ability framework of JecsLite (A RimWorld of Magic). An ability's job holds a verb of its own that cannot be
/// named in a command, so the order was refused. The cast is sent as "this pawn uses this ability on this target", and
/// every computer makes the job.
/// </summary>
internal static class AbilityUserSupport {
 internal const string PackageId = "zal.jecsliterwom";

 static readonly Type? Comp = AccessTools.TypeByName("AbilityUser.CompAbilityUser");
 static readonly Type? Ability = AccessTools.TypeByName("AbilityUser.PawnAbility");
 static readonly Type? Context = AccessTools.TypeByName("AbilityUser.AbilityContext");
 internal static MethodInfo? Use => Ability == null ? null : AccessTools.DeclaredMethod(Ability, "UseAbility");

 internal static void Register() {
  if (Comp == null || Use == null || Context == null) { Log.Warning("[RimCoop] JecsLite has changed: abilities are not synchronized."); return; }
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(AbilityUserSupport), nameof(Send)));
 }

 static object? Get(object target, string name) => AccessTools.Property(target.GetType(), name)?.GetValue(target);
 internal static bool IsPlayerCast(object context) => context.ToString() == "Player";

 /// <summary>False when the cast was sent instead of being made here.</summary>
 internal static bool Capture(object ability, object context, LocalTargetInfo target) {
  if (!MpApi.MpBridge.Capturing || !IsPlayerCast(context)) return true;
  if (Get(ability, "Pawn") is not Pawn pawn || Get(ability, "AbilityUser") is not object comp || Get(ability, "Def") is not Def def) return true;
  Send(pawn, comp.GetType().FullName, def.defName, target);
  return false;
 }

 static void Send(Pawn pawn, string compType, string abilityName, LocalTargetInfo target) {
  if (pawn == null || pawn.Dead) return;
  var comp = pawn.AllComps.FirstOrDefault(c => c.GetType().FullName == compType && Comp!.IsInstanceOfType(c));
  if (comp == null || Get(comp, "AbilityData") is not object data || Get(data, "AllPowers") is not IEnumerable powers) return;
  foreach (var ability in powers) {
   if (Get(ability, "Def") is not Def def || def.defName != abilityName) continue;
   var context = Enum.Parse(Context!, "Player");
   var check = new object?[] { context, null };
   if (AccessTools.Method(ability.GetType(), "CanCastPowerCheck")?.Invoke(ability, check) is false) return;
   Use!.Invoke(ability, new object[] { context, target });
   return;
  }
 }
}

[ForMod(AbilityUserSupport.PackageId)]
[HarmonyPatch]
static class AbilityUserCastPatch {
 static bool Prepare() => AbilityUserSupport.Use != null;
 static MethodBase TargetMethod() => AbilityUserSupport.Use!;
 static bool Prefix(object __instance, object __0, LocalTargetInfo __1) => AbilityUserSupport.Capture(__instance, __0, __1);
}

/// <summary>
/// The cast job puts its verb into the targeting cursor of whoever runs it. In a shared game every computer runs it, and
/// the cursor another player was aiming with would be taken over.
/// </summary>
[ForMod(AbilityUserSupport.PackageId)]
[HarmonyPatch]
static class AbilityUserCursorPatch {
 static System.Collections.Generic.IEnumerable<MethodBase> Iterators() {
  foreach (var name in new[] { "AbilityUser.JobDriver_CastAbilitySelf", "AbilityUser.JobDriver_CastAbilityVerb" })
   if (AccessTools.TypeByName(name) is { } driver && AccessTools.DeclaredMethod(driver, "MakeNewToils") is { } make && AccessTools.EnumeratorMoveNext(make) is { } next) yield return next;
 }
 static bool Prepare() => Iterators().Any();
 static System.Collections.Generic.IEnumerable<MethodBase> TargetMethods() => Iterators();
 static void Prefix(out ITargetingSource? __state) => __state = Find.Targeter?.targetingSource;
 static void Postfix(ITargetingSource? __state) { if (Session.LockstepControllingClock && Find.Targeter != null) Find.Targeter.targetingSource = __state; }
}
}
