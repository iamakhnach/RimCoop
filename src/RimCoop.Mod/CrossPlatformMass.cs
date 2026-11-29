using System;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// Carried mass inside the shared simulation, on a binary grid. Hauling with Pick Up And Haul decides how much a
/// pawn takes into its inventory from sums and quotients of item masses (free space / 0.5 kg of steel, the load
/// percentage compared with exactly 1). A pawn filling up is constantly at such a boundary, and the players'
/// computers (Windows on x64, a Mac on ARM) may not round the last bit of a float sum the same way: the host's
/// pawn took one stack less and walked to the stockpile while the guest's kept hauling (logs of 28.11, three
/// desyncs with HaulToInventory against HaulToCell). Masses are rounded to 1/1024 kg and load fractions to
/// 1/65536: sums on that grid are exact, so tiny differences vanish. Far below what a player sees.
/// </summary>
internal static class CrossPlatformMass {
 internal static float Kg(float v) => Mathf.Round(v * 1024f) / 1024f;
 internal static float Fraction(float v) => Mathf.Round(v * 65536f) / 65536f;
 internal static bool Active => Session.InSimulation;
}

[HarmonyPatch(typeof(MassUtility), nameof(MassUtility.GearMass))]
static class CrossPlatformGearMassPatch { static void Postfix(ref float __result) { if (CrossPlatformMass.Active) __result = CrossPlatformMass.Kg(__result); } }

[HarmonyPatch(typeof(MassUtility), nameof(MassUtility.InventoryMass))]
static class CrossPlatformInventoryMassPatch { static void Postfix(ref float __result) { if (CrossPlatformMass.Active) __result = CrossPlatformMass.Kg(__result); } }

[HarmonyPatch(typeof(MassUtility), nameof(MassUtility.GearAndInventoryMass))]
static class CrossPlatformGearAndInventoryMassPatch { static void Postfix(ref float __result) { if (CrossPlatformMass.Active) __result = CrossPlatformMass.Kg(__result); } }

[HarmonyPatch(typeof(MassUtility), nameof(MassUtility.FreeSpace))]
static class CrossPlatformFreeSpacePatch { static void Postfix(ref float __result) { if (CrossPlatformMass.Active) __result = CrossPlatformMass.Kg(__result); } }

[HarmonyPatch(typeof(MassUtility), nameof(MassUtility.UnboundedEncumbrancePercent))]
static class CrossPlatformEncumbrancePatch { static void Postfix(ref float __result) { if (CrossPlatformMass.Active) __result = CrossPlatformMass.Fraction(__result); } }

/// <summary>Pick Up And Haul adds each picked-up stack's share of the capacity to the load: rounded the same way.</summary>
[ForMod("memegoddess.pickupandhaul")]
[HarmonyPatch]
static class PickUpAndHaulEncumbrancePatch {
 static System.Reflection.MethodBase? Target() => AccessTools.Method(AccessTools.TypeByName("PickUpAndHaul.WorkGiver_HaulToInventory"), "AddedEncumberance");
 static bool Prepare() => Target() != null;
 static System.Reflection.MethodBase TargetMethod() => Target()!;
 static void Postfix(ref float __result) { if (CrossPlatformMass.Active) __result = CrossPlatformMass.Fraction(__result); }
}
}
