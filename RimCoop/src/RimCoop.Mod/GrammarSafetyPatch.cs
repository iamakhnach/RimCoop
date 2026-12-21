using HarmonyLib;
using Verse;
using Verse.Grammar;

namespace RimCoop {
// Malformed translation grammar rules can leave Rule.keyword null. Vanilla's
// GrammarResolver.AddRule then indexes that null key and aborts world creation.
// Ignore only such unusable rules; all valid rules keep the native behavior.
[HarmonyPatch(typeof(GrammarResolver), "AddRule")]
static class GrammarResolverMalformedRuleGuard {
 static bool warned;
 static bool Prefix(Rule __0) {
  if (__0 != null && !string.IsNullOrEmpty(__0.keyword)) return true;
  if (!warned) {
   warned = true;
   Log.Warning("[RimCoop] Skipping malformed translation grammar rule with an empty keyword; world generation can continue.");
  }
  return false;
 }
}
}
