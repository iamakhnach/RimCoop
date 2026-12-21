using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// Situational thoughts (tattered apparel, nudity, opinions of other pawns) are cached per pawn and
/// recalculated by the simulation on its own interval. Two read paths used by the UI recalculate them
/// on the spot instead: alerts for one thought (Alert_TatteredApparel, Alert_UnhappyNudity, evaluated a
/// few per frame) go through AppendMoodThoughts(def), and the social card goes through
/// AppendSocialThoughts. Recalculating creates thoughts, switches their stage, gains or removes memories
/// (Notify_BecameActive/Inactive) and resets the social cache's timers, so the peer whose UI looked got
/// another mood or opinion at that tick (QA run 20261027-200732: a colonist's inspiration check drew Rand
/// on the host and not on the guest at tick 3608, an animal's wander followed).
///
/// Outside the shared simulation these calls now only read what the simulation last computed: the
/// cached thoughts that are active. Inside it they behave as in vanilla.
/// </summary>
[HarmonyPatch(typeof(SituationalThoughtHandler), nameof(SituationalThoughtHandler.AppendMoodThoughts), new[] { typeof(ThoughtDef), typeof(List<Thought>) })]
static class MoodThoughtUiIsolation {
 static readonly AccessTools.FieldRef<SituationalThoughtHandler, List<Thought_Situational>> cached = AccessTools.FieldRefAccess<SituationalThoughtHandler, List<Thought_Situational>>("cachedThoughts");

 static bool Prefix(SituationalThoughtHandler __instance, ThoughtDef def, List<Thought> thoughts) {
  if (!Session.LockstepControllingClock || Session.InSimulation) return true;
  var list = cached(__instance);
  if (list == null) return false;
  for (int i = 0; i < list.Count; i++) {
   var thought = list[i];
   if (thought.def == def && thought.Active) thoughts.Add(thought);
  }
  return false;
 }
}

[HarmonyPatch(typeof(SituationalThoughtHandler), nameof(SituationalThoughtHandler.AppendSocialThoughts))]
static class SocialThoughtUiIsolation {
 static readonly System.Reflection.FieldInfo cachedSocial = AccessTools.Field(typeof(SituationalThoughtHandler), "cachedSocialThoughts");
 static readonly System.Reflection.FieldInfo activeField = AccessTools.Field(AccessTools.Inner(typeof(SituationalThoughtHandler), "CachedSocialThoughts"), "activeThoughts");

 static bool Prefix(SituationalThoughtHandler __instance, Pawn otherPawn, List<ISocialThought> outThoughts) {
  if (!Session.LockstepControllingClock || Session.InSimulation) return true;
  var dict = cachedSocial.GetValue(__instance) as IDictionary;
  if (dict == null || otherPawn == null || !dict.Contains(otherPawn)) return false;
  if (activeField.GetValue(dict[otherPawn]) is IList active)
   foreach (var thought in active) outThoughts.Add((ISocialThought)thought);
  return false;
 }
}
}
