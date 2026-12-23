using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimCoop {
// A click that RimCoop turns into a command does not run the game's method on the spot, but what a mod hung on that
// method still did: on the clicking computer alone, and then once more on everyone as the command was carried out.

/// <summary>The Borg: choosing a research project spends the stored knowledge on it.</summary>
[ForMod("TheBorg.Collective.Main")]
[HarmonyPatch]
static class BorgResearchClickPatch {
 static MethodBase? Target => AccessTools.TypeByName("TheBorg.Patches.Patch_ResearchManager_StartProject") is System.Type t ? AccessTools.DeclaredMethod(t, "Prefix") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix() => !ColonyInput.Capture;
}

/// <summary>Simple Sidearms: splitting a caravan moves remembered weapons to their owners.</summary>
[ForMod("PeteTimesSix.SimpleSidearms")]
[HarmonyPatch]
static class SidearmsSplitClickPatch {
 static MethodBase? Target => AccessTools.TypeByName("PeteTimesSix.SimpleSidearms.Intercepts.Dialog_SplitCaravan_TrySplitCaravan") is System.Type t ? AccessTools.DeclaredMethod(t, "Postfix") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix() => SplitCaravanSync.Replaying || !EditWatch.Active;
}
}
