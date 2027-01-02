using System.Collections.Generic;
using Verse;

namespace ModWindowRedux {
/// <summary>What the player chose in the mod window, saved with the game's mod settings.</summary>
public sealed class Config : ModSettings {
 internal static Config Current = new Config();
 /// <summary>Preview pictures in the rows, and the order of the disabled list.</summary>
 public bool modPreviews = true;
 /// <summary>The game's own mod window instead of this one.</summary>
 public bool modClassic;
 /// <summary>Rounded corners (off: square).</summary>
 public bool modRound;
 /// <summary>One line per mod in the window.</summary>
 public bool modCompact;
 /// <summary>The player's marks on mods, by package id.</summary>
 public List<string> modFavorites = new List<string>();
 public Dictionary<string, string> modTags = new Dictionary<string, string>(), modNotes = new Dictionary<string, string>();
 public int modSort;
 /// <summary>The game's debug log window drawn anew; off: the game's own.</summary>
 public bool prettyConsole = true;
 /// <summary>The console's look: 0 the game's buttons and colours, 1 those of the mod window.</summary>
 public int consoleTheme = 1;
 /// <summary>Whether an error may open the console by itself (LogAutoOpen).</summary>
 public bool consoleAutoOpen = true;

 public override void ExposeData() {
  Scribe_Values.Look(ref modPreviews, "modPreviews", true);
  Scribe_Values.Look(ref modSort, "modSort", 0);
  Scribe_Values.Look(ref modClassic, "modClassic", false);
  Scribe_Values.Look(ref modRound, "modRound", false);
  Scribe_Values.Look(ref modCompact, "modCompact", false);
  Scribe_Collections.Look(ref modFavorites, "modFavorites", LookMode.Value);
  Scribe_Collections.Look(ref modTags, "modTags", LookMode.Value, LookMode.Value);
  Scribe_Collections.Look(ref modNotes, "modNotes", LookMode.Value, LookMode.Value);
  Scribe_Values.Look(ref prettyConsole, "prettyConsole", true);
  Scribe_Values.Look(ref consoleTheme, "consoleTheme", 1);
  Scribe_Values.Look(ref consoleAutoOpen, "consoleAutoOpen", true);
  modFavorites ??= new List<string>();
  modTags ??= new Dictionary<string, string>();
  modNotes ??= new Dictionary<string, string>();
 }
}
}
