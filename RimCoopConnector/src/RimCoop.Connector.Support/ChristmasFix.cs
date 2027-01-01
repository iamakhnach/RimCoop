using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>
/// Vanilla Christmas Expanded makes up a present's picture, a toy's description and the name of the feast table the
/// first time they are shown. That may be on one player's screen only, so the choice is drawn from the thing's own
/// number: the same on every computer, and the shared random sequence stays where it was.
/// </summary>
[ForMod("VE.VanillaChristmasExpanded")]
[HarmonyPatch]
static class ChristmasSeedFix {
 static IEnumerable<MethodBase?> Candidates() {
  yield return AccessTools.Method("VanillaChristmasExpanded.FestivePresent:StoreGraphics");
  yield return AccessTools.Method("VanillaChristmasExpanded.Toy:GetDescription");
  yield return AccessTools.PropertyGetter(AccessTools.TypeByName("VanillaChristmasExpanded.FestiveFeastTable"), "Label");
 }

 static bool Prepare() => AccessTools.TypeByName("VanillaChristmasExpanded.FestiveFeastTable") != null;
 static IEnumerable<MethodBase> TargetMethods() => Candidates().OfType<MethodBase>();

 static void Prefix(Thing __instance) => Rand.PushState(__instance.thingIDNumber);
 static void Finalizer() => Rand.PopState();
}
}
