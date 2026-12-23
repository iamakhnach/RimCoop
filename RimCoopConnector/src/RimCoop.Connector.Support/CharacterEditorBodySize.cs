using System;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>
/// Character Editor keeps "use body size genes" in a file of its own on each computer, and the answer
/// decides which genes exist and what happens to pawns as they age. In co-op every player takes the mod's
/// default (on), so two players with different options still play the same game. The option that adds the
/// editor's two buildings to the game is handled the same way.
/// </summary>
[HarmonyPatch]
static class CharacterEditorBodySizePatch {
 static readonly Type? editor = AccessTools.TypeByName("CharacterEditor.CEditor");
 static bool Prepare() => CharacterEditorSupport.Present && AccessTools.PropertyGetter(editor, "IsBodysizeActive") != null;
 static MethodBase TargetMethod() => AccessTools.PropertyGetter(editor, "IsBodysizeActive");
 static void Postfix(ref bool __result) { if (Session.LockstepControllingClock) __result = true; }

 static bool restored;

 /// <summary>A host who had an option off dropped its genes or buildings before the session began: put them back once.</summary>
 internal static void Update() {
  if (restored || !Session.LockstepControllingClock || Current.ProgramState != ProgramState.Playing || LongEventHandler.AnyEventNowOrWaiting) return;
  restored = true;
  WarnAboutCustomDefs();
  // The editor's own "settings changed": it re-reads both options and puts genes and buildings back.
  try { AccessTools.Method(editor, "OnSettingsChanged", new[] { typeof(bool), typeof(bool) })!.Invoke(AccessTools.Property(editor, "API")!.GetValue(null), new object[] { false, false }); }
  catch (Exception e) { Log.Warning("[RimCoop] Character Editor: could not restore its genes and buildings: " + e.GetBaseException().Message); }
 }

 /// <summary>Definitions the player edited earlier are applied from their own file at startup: say so.</summary>
 static void WarnAboutCustomDefs() {
  try {
   var api = AccessTools.Property(editor, "API")?.GetValue(null);
   var optionsType = AccessTools.TypeByName("CharacterEditor.CEditor+ModOptions");
   var kinds = AccessTools.TypeByName("CharacterEditor.EType");
   var names = AccessTools.TypeByName("CharacterEditor.OptionS");
   var options = AccessTools.Method(api!.GetType(), "Get").MakeGenericMethod(optionsType).Invoke(api, new[] { Enum.Parse(kinds, "Settings") });
   var read = AccessTools.Method(optionsType, "Get", new[] { names });
   foreach (var name in new[] { "CUSTOMGENE", "CUSTOMOBJECT", "CUSTOMLIFESTAGE" })
    if (read.Invoke(options, new[] { Enum.Parse(names, name) }) is string { Length: > 0 }) { Session.Inform(CoopUi.T("Edit.CustomDefs")); return; }
  } catch (Exception e) { Log.Warning("[RimCoop] Character Editor: could not read its saved changes: " + e.GetBaseException().Message); }
 }
}

/// <summary>The same for the option that adds the editor's own two buildings to the game.</summary>
[HarmonyPatch]
static class CharacterEditorObjectsPatch {
 static MethodBase? Target() => AccessTools.TypeByName("CharacterEditor.CEditor+ModOptions") is Type options && AccessTools.TypeByName("CharacterEditor.OptionB") is Type names
  ? AccessTools.Method(options, "Get", new[] { names }) : null;
 static bool Prepare() => CharacterEditorSupport.Present && Target() != null;
 static MethodBase TargetMethod() => Target()!;
 static void Postfix(object __0, ref bool __result) { if (Session.LockstepControllingClock && __0.ToString() == "ZOMBOBJECTS") __result = true; }
}
}
