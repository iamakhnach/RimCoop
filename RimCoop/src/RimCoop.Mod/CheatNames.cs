using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// The game names its cheat actions in English only. For display they are translated: actions from
/// Mod/Cheats/&lt;language&gt;.txt, and entries that are a definition's internal name by that definition's own
/// label. Only what is shown changes; commands keep the game's names, and search finds both.
/// </summary>
internal static class CheatNames {
 static Dictionary<string, string>? table;
 static readonly Dictionary<string, string> tips = new Dictionary<string, string>(StringComparer.Ordinal);
 static Dictionary<string, Def>? defs;
 static LoadedLanguage? language;

 internal static string Normal(string label) {
  var text = new StringBuilder(label.Length);
  foreach (var c in label.StartsWith("T: ", StringComparison.Ordinal) ? label.Substring(3) : label)
   if (!char.IsWhiteSpace(c)) text.Append(char.ToLowerInvariant(c));
  return text.ToString().TrimEnd('.', '…');
 }

 static void Load() {
  var active = LanguageDatabase.activeLanguage;
  if (table != null && ReferenceEquals(language, active)) return;
  language = active;
  table = new Dictionary<string, string>(StringComparer.Ordinal);
  defs = null;
  tips.Clear();
  string folder = active?.folderName ?? "English";
  if (!folder.StartsWith("Russian", StringComparison.Ordinal)) return;
  try {
   var root = LoadedModManager.GetMod<CoopMod>()?.Content?.RootDir;
   if (root == null) return;
   var folderPath = Path.Combine(root, "Cheats");
   Read(Path.Combine(folderPath, "Russian.txt"), table);
   Read(Path.Combine(folderPath, "Russian.tips.txt"), tips);
  } catch (Exception e) { Log.Warning("[RimCoop] Could not read the cheat names: " + e.Message); }
 }

 static void Read(string file, Dictionary<string, string> into) {
  foreach (var line in File.ReadAllLines(file)) {
   int cut = line.IndexOf('=');
   if (cut > 0 && !line.StartsWith("#", StringComparison.Ordinal)) into[Normal(line.Substring(0, cut))] = line.Substring(cut + 1).Trim();
  }
 }

 /// <summary>What the action does; empty when there is no description.</summary>
 internal static string Tip(string label) {
  Load();
  return tips.TryGetValue(Normal(label), out var tip) ? tip : "";
 }

 static Def? DefNamed(string name) {
  if (defs == null) {
   defs = new Dictionary<string, Def>(StringComparer.Ordinal);
   IEnumerable<Def> all = DefDatabase<ThingDef>.AllDefs.Cast<Def>()
    .Concat(DefDatabase<PawnKindDef>.AllDefs).Concat(DefDatabase<HediffDef>.AllDefs).Concat(DefDatabase<TraitDef>.AllDefs)
    .Concat(DefDatabase<SkillDef>.AllDefs).Concat(DefDatabase<WeatherDef>.AllDefs).Concat(DefDatabase<GameConditionDef>.AllDefs)
    .Concat(DefDatabase<FactionDef>.AllDefs).Concat(DefDatabase<IncidentDef>.AllDefs).Concat(DefDatabase<ThoughtDef>.AllDefs)
    .Concat(DefDatabase<MentalStateDef>.AllDefs).Concat(DefDatabase<InspirationDef>.AllDefs).Concat(DefDatabase<GeneDef>.AllDefs)
    .Concat(DefDatabase<XenotypeDef>.AllDefs).Concat(DefDatabase<AbilityDef>.AllDefs).Concat(DefDatabase<TerrainDef>.AllDefs)
    .Concat(DefDatabase<BiomeDef>.AllDefs).Concat(DefDatabase<DamageDef>.AllDefs).Concat(DefDatabase<ResearchProjectDef>.AllDefs);
   foreach (var def in all) if (!def.label.NullOrEmpty() && !defs.ContainsKey(def.defName)) defs[def.defName] = def;
  }
  return defs.TryGetValue(name, out var found) ? found : null;
 }

 /// <summary>The name to show; the game's own when there is no translation.</summary>
 internal static string Of(string label) {
  Load();
  if (table!.TryGetValue(Normal(label), out var translated)) return translated;
  var def = DefNamed(label);
  return def != null ? def.LabelCap.ToString() : label;
 }
}
}
