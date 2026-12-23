using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// Fortified's "always hostile" scenario rule marks faction definitions as permanent enemies and remembers what they
/// were before. It forgets that memory before putting anything back, so the mark of an earlier game stayed on the
/// computer that had played it. The definitions are put back each time a game starts.
/// </summary>
[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedGoodwillReset {
 static FieldInfo? Originals => AccessTools.TypeByName("Fortified.FFF_FactionGoodwillManager") is System.Type t ? AccessTools.Field(t, "originalPermanentEnemy") : null;
 static bool Prepare() => Originals != null;
 static IEnumerable<MethodBase> TargetMethods() => new[] { AccessTools.Method(typeof(Game), nameof(Game.LoadGame)), AccessTools.Method(typeof(Game), nameof(Game.InitNewGame)) };
 static void Prefix() {
  if (Originals?.GetValue(null) is not IDictionary originals) return;
  foreach (var def in originals.Keys.Cast<FactionDef>()) def.permanentEnemy = (bool)originals[def]!;
  originals.Clear();
 }
}
}
