using System;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>
/// Character Editor keeps "use body size genes" in a file of its own on each computer, and the answer
/// decides which genes exist and what happens to pawns as they age. In co-op every player takes the mod's
/// default (on), so two players with different options still play the same game.
/// </summary>
[HarmonyPatch]
static class CharacterEditorBodySizePatch {
 static readonly Type? editor = AccessTools.TypeByName("CharacterEditor.CEditor");
 static bool Prepare() => CharacterEditorSupport.Present && AccessTools.PropertyGetter(editor, "IsBodysizeActive") != null;
 static MethodBase TargetMethod() => AccessTools.PropertyGetter(editor, "IsBodysizeActive");
 static void Postfix(ref bool __result) { if (Session.LockstepControllingClock) __result = true; }

 static bool restored;

 /// <summary>A host who had the option off removed the genes before the session began: put them back once.</summary>
 internal static void Update() {
  if (restored || !Session.LockstepControllingClock || Current.ProgramState != ProgramState.Playing || LongEventHandler.AnyEventNowOrWaiting) return;
  restored = true;
  try { AccessTools.Method("CharacterEditor.GeneTool:EnDisableBodySizeGenes")?.Invoke(null, null); }
  catch (Exception e) { Log.Warning("[RimCoop] Character Editor: could not restore the body size genes: " + e.GetBaseException().Message); }
 }
}
}
