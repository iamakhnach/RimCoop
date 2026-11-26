using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// Identity strings that are equal on every lockstep peer: the game's own load IDs, which come from
/// the shared save and from deterministic ID counters. The runtime type is part of the identity so
/// that, for example, a food and a drug policy with the same number never collide.
/// </summary>
internal static class StableKeys {
 internal static string? Of(object? value) {
  switch (value) {
   case null: return null;
   case SlotGroup group: return group.parent is ILoadReferenceable owner ? "SlotGroup|" + Of(owner) : null;
   case ILoadReferenceable reference: return value.GetType().FullName + "|" + reference.GetUniqueLoadID();
   default: return null;
  }
 }
}
}
