using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using RimCoop.Core;
using Verse;

namespace RimCoop {
/// <summary>
/// The game's shared debug switches (free electricity, instant research, no random events, ...): one setting for
/// the whole game, changed by the shared "dev.flag" command so every player's copy has the same value at the same
/// tick. The values travel with the god mode list (checkpoint and rand sync) as one "#bits" entry.
/// </summary>
internal static partial class DevTools {
 internal sealed class Flag {
  internal readonly string Name; internal readonly bool Default; internal readonly string Group; internal readonly FieldInfo? Field;
  internal Flag(string name, bool value, string group) {
   Name = name; Default = value; Group = group;
   Field = typeof(DebugSettings).GetField(name, BindingFlags.Public | BindingFlags.Static);
  }
 }

 /// <summary>Order is part of the wire format ("#bits"): add new switches only at the end.</summary>
 internal static readonly Flag[] Flags = {
  new Flag("unlimitedPower", false, "Economy"), new Flag("fastResearch", false, "Economy"), new Flag("fastLearning", false, "Economy"),
  new Flag("fastCrafting", false, "Economy"), new Flag("fastEcology", false, "Economy"), new Flag("fastCaravans", false, "Economy"),
  new Flag("fastMapUnpollution", false, "Economy"), new Flag("instantRecruit", false, "Economy"), new Flag("instantVisitorsGift", false, "Economy"),
  new Flag("noAnimals", false, "World"), new Flag("enableStoryteller", true, "World"), new Flag("enableRandomDiseases", true, "World"),
  new Flag("enableRandomMentalStates", true, "World"), new Flag("enableDamage", true, "World"), new Flag("enablePlayerDamage", true, "World"),
  new Flag("pathThroughWalls", false, "Pawns"), new Flag("allowUndraftedMechOrders", false, "Pawns"), new Flag("alwaysSocialFight", false, "Pawns"),
  new Flag("alwaysDoLovin", false, "Pawns"), new Flag("activateAllIdeoRoles", false, "Pawns"), new Flag("activateAllBuildingDemands", false, "Pawns"),
  new Flag("ignoreGravshipRange", false, "Ship"), new Flag("fastMonolithRespawn", false, "Ship"),
 };

 /// <summary>Bit i set: switch i differs from its default.</summary>
 static int flagBits;
 static bool flagsApplied;

 internal static bool FlagOn(int index) => (((flagBits >> index) & 1) == 1) != Flags[index].Default;

 /// <summary>Put the shared values into the game's fields (they are read while the world runs).</summary>
 static void ApplyFlags() {
  flagsApplied = flagBits != 0;
  for (int i = 0; i < Flags.Length; i++) Flags[i].Field?.SetValue(null, FlagOn(i));
 }

 internal static void SetFlag(int index, bool on) => Send("flag", Find.CurrentMap, Flags[index].Name, z: on ? 1 : 0);

 static string? ApplyFlagCommand(Intent c) {
  int index = Array.FindIndex(Flags, f => f.Name == c.Option);
  if (index < 0) return "Unknown switch";
  bool on = c.Z == 1;
  if (FlagOn(index) != on) {
   flagBits ^= 1 << index;
   ApplyFlags();
   // Answers to "can this pawn reach that cell" were cached under the old value; every map starts them again, in the
   // simulation, so every player's cache is empty at the same tick (queries made by one player's screen alone cannot leave a difference).
   if (Flags[index].Name == "pathThroughWalls") foreach (var map in Find.Maps) map.reachability.ClearCache();
  }
  Tell(c, on ? "Dev.FlagOn" : "Dev.FlagOff", CoopUi.T("Dev.Flag." + Flags[index].Name));
  return null;
 }

 static string FlagsToken => flagBits == 0 ? "" : "#" + flagBits.ToString("x");
}
}
