using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>
/// Humanoid Alien Races chooses random entries of a race (abilities, genes, traits) by shuffling a list that it
/// keeps on the definition and fills once. The order depends on how many pawns this computer has generated since
/// the game was started, so a guest that just joined picks other entries from the same random numbers. The kept
/// lists are emptied each time a game starts; the mod fills them again in their first order.
/// </summary>
[ForMod("erdelf.HumanoidAlienRaces")]
[HarmonyPatch]
static class AlienRaceShuffleReset {
 static List<IList>? kept;

 static IEnumerable<MethodBase> TargetMethods() => new[] { AccessTools.Method(typeof(Game), nameof(Game.LoadGame)), AccessTools.Method(typeof(Game), nameof(Game.InitNewGame)) };

 static void Prefix() {
  try {
   kept ??= Find();
   foreach (var list in kept) list.Clear();
  } catch (Exception e) { Log.Warning("[RimCoop] Could not reset the lists of Humanoid Alien Races: " + e.Message); }
 }

 /// <summary>Every "shuffledOptions" reachable from the definitions of the mod's own types.</summary>
 static List<IList> Find() {
  var found = new List<IList>();
  var seen = new HashSet<object>();
  var open = new Stack<object>(GenDefDatabase.AllDefTypesWithDatabases().SelectMany(t => GenDefDatabase.GetAllDefsInDatabaseForDef(t)).Where(Own).Cast<object>());
  while (open.Count > 0) {
   var item = open.Pop();
   if (!seen.Add(item)) continue;
   if (item is IList list) {
    foreach (var element in list) if (element != null && (Own(element) || element is IList)) open.Push(element);
    continue;
   }
   for (var type = item.GetType(); type != null && type.Namespace == "AlienRace"; type = type.BaseType)
    foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)) {
     var value = field.GetValue(item);
     if (value == null) continue;
     if (field.Name == "shuffledOptions" && value is IList shuffled) found.Add(shuffled);
     else if (value is IList || Own(value) && !(value is Def)) open.Push(value);
    }
  }
  return found;
 }

 static bool Own(object o) => o.GetType().Namespace == "AlienRace";
}
}
