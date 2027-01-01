using System;
using System.Collections.Generic;
using System.Linq;

namespace RimCoop.Core {
/// <summary>A mod of the load order, as much of it as its place depends on.</summary>
public sealed class ModPlaceEntry {
 /// <summary>The id in the list, with the game's "_steam" ending of a second copy.</summary>
 public readonly string Id;
 /// <summary>The id without that ending.</summary>
 public readonly string Plain;
 /// <summary>The game or one of its expansions.</summary>
 public readonly bool Official;
 /// <summary>Ids the mod's own rules put after it and before it.</summary>
 public readonly IReadOnlyList<string> Before, After;

 public ModPlaceEntry(string id, bool official = false, IEnumerable<string>? before = null, IEnumerable<string>? after = null) {
  Id = id;
  Plain = id.EndsWith("_steam", StringComparison.OrdinalIgnoreCase) ? id.Substring(0, id.Length - 6) : id;
  Official = official;
  Before = (before ?? Enumerable.Empty<string>()).ToArray();
  After = (after ?? Enumerable.Empty<string>()).ToArray();
 }
}

/// <summary>Why a move in the load order is refused.</summary>
public enum ModPlaceRefusal { None, RimCoop, Connector, Harmony, OfficialBeforeHarmony, OfficialAfterRimCoop, Other }

/// <summary>
/// The place of RimCoop and RimCoop Connector in the load order: Harmony, the game with its expansions, RimCoop,
/// Connector, every other mod. Mods above the game stay there, and so do mods above RimCoop whose rules want them
/// before it. The rest keep their order.
/// </summary>
public static class ModPlace {
 public const string Harmony = "brrainz.harmony", RimCoop = "stickeers.rimcoop", Connector = "stickeers.rimcoop.connector";

 static bool Is(ModPlaceEntry mod, string id) => string.Equals(mod.Plain, id, StringComparison.OrdinalIgnoreCase);

 /// <summary>The same mods with RimCoop and Connector at their place. Arranging twice changes nothing more.</summary>
 public static List<ModPlaceEntry> Arrange(IReadOnlyList<ModPlaceEntry> mods) {
  var list = mods.ToList();
  int game = list.FindIndex(m => m.Official);
  int own = list.FindIndex(m => Is(m, RimCoop));
  if (own < 0) own = list.FindIndex(m => Is(m, Connector));
  // A list without the game is one the game is still filling.
  if (game < 0 || own < 0) return list;

  var needed = NeededBefore(list);
  var above = new List<ModPlaceEntry>(); var head = new List<ModPlaceEntry>(); var tail = new List<ModPlaceEntry>();
  for (int i = 0; i < list.Count; i++) {
   var mod = list[i];
   if (Is(mod, RimCoop) || Is(mod, Connector)) continue;
   if (i < game) above.Add(mod);
   else if (Is(mod, Harmony)) above.Insert(0, mod);
   else if (mod.Official || i < own && needed.Contains(mod.Plain)) head.Add(mod);
   else tail.Add(mod);
  }
  return above.Concat(head).Concat(list.Where(m => Is(m, RimCoop))).Concat(list.Where(m => Is(m, Connector))).Concat(tail).ToList();
 }

 public static bool InPlace(IReadOnlyList<ModPlaceEntry> mods) => Arrange(mods).SequenceEqual(mods);

 /// <summary>
 /// Whether moving the mod at "from" in front of the one at "to" (the game's numbers: "to" may be the count) breaks
 /// the place. A list that is out of order already refuses nothing: it is arranged after the move.
 /// </summary>
 public static ModPlaceRefusal Refusal(IReadOnlyList<ModPlaceEntry> mods, int from, int to) {
  if (from < 0 || from >= mods.Count || to < 0 || to > mods.Count || !InPlace(mods)) return ModPlaceRefusal.None;
  var mod = mods[from];
  var after = mods.ToList();
  after.Insert(to, mod);
  after.RemoveAt(from < to ? from : from + 1);
  if (InPlace(after)) return ModPlaceRefusal.None;
  if (Is(mod, RimCoop)) return ModPlaceRefusal.RimCoop;
  if (Is(mod, Connector)) return ModPlaceRefusal.Connector;
  if (Is(mod, Harmony)) return ModPlaceRefusal.Harmony;
  if (!mod.Official) return ModPlaceRefusal.Other;
  return after.FindIndex(m => Is(m, Harmony)) > after.IndexOf(mod) ? ModPlaceRefusal.OfficialBeforeHarmony : ModPlaceRefusal.OfficialAfterRimCoop;
 }

 /// <summary>Mods that must load before the game, Harmony, RimCoop or Connector, and what those mods must load after.</summary>
 static HashSet<string> NeededBefore(List<ModPlaceEntry> list) {
  var needed = new HashSet<string>(list.Where(m => m.Official).Select(m => m.Plain), StringComparer.OrdinalIgnoreCase) { Harmony, RimCoop, Connector };
  var wanted = new HashSet<string>(list.Where(m => needed.Contains(m.Plain)).SelectMany(m => m.After), StringComparer.OrdinalIgnoreCase);
  for (bool more = true; more;) {
   more = false;
   foreach (var mod in list) {
    if (needed.Contains(mod.Plain) || !wanted.Contains(mod.Plain) && !mod.Before.Any(needed.Contains)) continue;
    // Its own rule puts it after RimCoop.
    if (mod.After.Any(id => string.Equals(id, RimCoop, StringComparison.OrdinalIgnoreCase) || string.Equals(id, Connector, StringComparison.OrdinalIgnoreCase))) continue;
    needed.Add(mod.Plain);
    wanted.UnionWith(mod.After);
    more = true;
   }
  }
  return needed;
 }
}
}
