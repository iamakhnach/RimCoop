using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;

namespace RimCoop.Core {
/// <summary>
/// How a mod behaves in co-op. The first four come from RimCoop's own list (Mod/Compat/ModCompat.xml),
/// checked by reading the mod's code; the last three are the automatic verdict for mods the list does
/// not know yet.
/// </summary>
public enum ModCompatStatus {
 /// <summary>Works as is.</summary>
 Native = 0,
 /// <summary>Works, with limits players should know about (a feature host-only, settings to match).</summary>
 Limited = 1,
 /// <summary>Known to desynchronize until RimCoop adds support for it.</summary>
 NeedsWork = 2,
 /// <summary>Cannot work in co-op.</summary>
 Unsupported = 3,
 /// <summary>Not in the list; no assemblies (defs, XML patches, textures only): almost always fine.</summary>
 XmlOnly = 4,
 /// <summary>Not in the list; has code; the automatic scan found nothing suspicious or has not run.</summary>
 Unchecked = 5,
 /// <summary>Not in the list; the automatic scan found calls that desynchronize when they run in the simulation.</summary>
 Suspicious = 6,
 /// <summary>Not in the list; the mod supports the Multiplayer mod's API, which RimCoop hosts (MpApi/MpBridge.cs).</summary>
 MpApi = 7,
 /// <summary>
 /// Not in the list; the automatic scan followed every path of the mod's code that runs in the shared
 /// simulation and found nothing that gives different results on different computers.
 /// </summary>
 ScanOk = 8,
 /// <summary>Support is written from the mod's code but has not been run in a co-op game yet.</summary>
 CodeOnly = 9,
 /// <summary>Does what RimCoop already does in co-op: turn it off.</summary>
 Duplicate = 10,
}

/// <summary>One mod of the compatibility list.</summary>
public sealed class ModCompatEntry {
 public string PackageId = "", SteamId = "", Name = "";
 public ModCompatStatus Status;
 /// <summary>Explanation per game language folder name ("Russian", "English").</summary>
 public readonly Dictionary<string, string> Notes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

 /// <summary>The note in the given language, else English, else any.</summary>
 public string Note(string language) {
  if (Notes.TryGetValue(language ?? "", out var text)) return text;
  if (Notes.TryGetValue("English", out text)) return text;
  return Notes.Values.FirstOrDefault() ?? "";
 }
}

/// <summary>RimCoop's list of checked mods, matched by package id (case-insensitive) or Workshop id.</summary>
public sealed class ModCompatTable {
 public static readonly ModCompatTable Empty = new ModCompatTable(new List<ModCompatEntry>());

 public readonly IReadOnlyList<ModCompatEntry> Entries;
 readonly Dictionary<string, ModCompatEntry> byPackage = new Dictionary<string, ModCompatEntry>(StringComparer.OrdinalIgnoreCase);
 readonly Dictionary<string, ModCompatEntry> bySteam = new Dictionary<string, ModCompatEntry>(StringComparer.Ordinal);

 ModCompatTable(List<ModCompatEntry> entries) {
  Entries = entries;
  foreach (var e in entries) {
   if (byPackage.ContainsKey(e.PackageId)) throw new InvalidDataException("Duplicate mod in compatibility list: " + e.PackageId);
   byPackage[e.PackageId] = e;
   if (e.SteamId.Length > 0) {
    if (bySteam.ContainsKey(e.SteamId)) throw new InvalidDataException("Duplicate Workshop id in compatibility list: " + e.SteamId);
    bySteam[e.SteamId] = e;
   }
  }
 }

 /// <summary>
 /// &lt;ModCompat&gt;&lt;mod packageId="..." steamId="..." status="Native"&gt;&lt;name&gt;..&lt;/name&gt;
 /// &lt;note lang="Russian"&gt;..&lt;/note&gt;&lt;/mod&gt;…&lt;/ModCompat&gt;
 /// </summary>
 public static ModCompatTable Parse(string xml) {
  var doc = new XmlDocument();
  try { doc.LoadXml(xml); } catch (XmlException e) { throw new InvalidDataException("Compatibility list is not valid XML: " + e.Message); }
  var root = doc.DocumentElement;
  if (root == null || root.Name != "ModCompat") throw new InvalidDataException("Compatibility list must start with <ModCompat>");
  var list = new List<ModCompatEntry>();
  foreach (XmlNode node in root.ChildNodes) {
   if (!(node is XmlElement mod)) continue;
   if (mod.Name != "mod") throw new InvalidDataException("Unexpected <" + mod.Name + "> in compatibility list");
   var e = new ModCompatEntry { PackageId = mod.GetAttribute("packageId").Trim(), SteamId = mod.GetAttribute("steamId").Trim() };
   if (e.PackageId.Length == 0) throw new InvalidDataException("Compatibility entry without packageId");
   if (!TryStatus(mod.GetAttribute("status"), out e.Status)) throw new InvalidDataException("Unknown status \"" + mod.GetAttribute("status") + "\" for " + e.PackageId);
   foreach (XmlNode child in mod.ChildNodes) {
    if (!(child is XmlElement c)) continue;
    if (c.Name == "name") e.Name = c.InnerText.Trim();
    else if (c.Name == "note") {
     string lang = c.GetAttribute("lang").Trim();
     if (lang.Length == 0) throw new InvalidDataException("Note without lang for " + e.PackageId);
     e.Notes[lang] = Clean(c.InnerText);
    }
   }
   list.Add(e);
  }
  return new ModCompatTable(list);
 }

 /// <summary>
 /// Only the statuses the list may assign. Of the automatic ones only XmlOnly may be written: it records that a
 /// mod was seen to have no code and that nothing more was checked.
 /// </summary>
 static bool TryStatus(string text, out ModCompatStatus status) {
  switch ((text ?? "").Trim()) {
   case "Native": status = ModCompatStatus.Native; return true;
   case "Limited": status = ModCompatStatus.Limited; return true;
   case "CodeOnly": status = ModCompatStatus.CodeOnly; return true;
   case "NeedsWork": status = ModCompatStatus.NeedsWork; return true;
   case "Unsupported": status = ModCompatStatus.Unsupported; return true;
   case "Duplicate": status = ModCompatStatus.Duplicate; return true;
   case "XmlOnly": status = ModCompatStatus.XmlOnly; return true;
   default: status = ModCompatStatus.Unchecked; return false;
  }
 }

 /// <summary>Line breaks and indentation of the XML file collapse; an empty line keeps a paragraph break.</summary>
 static string Clean(string text) {
  var paragraphs = text.Replace("\r", "").Split(new[] { "\n\n" }, StringSplitOptions.None)
   .Select(p => string.Join(" ", p.Split(new[] { ' ', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries)))
   .Where(p => p.Length > 0);
  return string.Join("\n", paragraphs);
 }

 /// <summary>
 /// The entry for a mod. RimWorld adds "_steam"/"_copy" to the package id when the same mod is
 /// installed twice; those suffixes are ignored. The Workshop id is the fallback for renamed ids.
 /// </summary>
 public ModCompatEntry? Find(string? packageId, string? steamId) {
  string id = (packageId ?? "").Trim();
  foreach (var suffix in new[] { "_steam", "_copy" })
   if (id.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) id = id.Substring(0, id.Length - suffix.Length);
  if (id.Length > 0 && byPackage.TryGetValue(id, out var e)) return e;
  if (!string.IsNullOrEmpty(steamId) && steamId != "0" && bySteam.TryGetValue(steamId!, out e)) return e;
  return null;
 }
}

/// <summary>What the automatic scan of a loaded mod's assemblies found.</summary>
public sealed class ModScanResult {
 public int Patches, Windows, Methods;
 /// <summary>Entry points of the shared simulation in the mod (ticks, jobs, incidents, patches of game logic, button actions) and the methods reachable from them.</summary>
 public int Roots, Reached;
 /// <summary>False when some method of the mod could not be read: then the scan cannot say "OK".</summary>
 public bool Complete = true;
 /// <summary>The mod's code references the Multiplayer API (0MultiplayerAPI.dll).</summary>
 public bool UsesMpApi;
 /// <summary>"Type.Method -> API" for every call on a simulation path that RimCoop cannot fix, in scan order, without duplicates.</summary>
 public readonly List<string> Risky = new List<string>();
 /// <summary>The same for calls RimCoop makes deterministic by itself (randomness, clocks: ModDeterminism).</summary>
 public readonly List<string> Fixed = new List<string>();
}

public static class ModCompatRules {
 /// <summary>
 /// The badge for a mod: official content always works; the list decides for the mods it knows;
 /// otherwise a mod without code is XmlOnly, and a mod with code is Suspicious when the scan found
 /// risky calls, else Unchecked.
 /// </summary>
 public static ModCompatStatus Evaluate(ModCompatEntry? entry, bool official, bool hasCode, ModScanResult? scan) {
  if (official) return ModCompatStatus.Native;
  if (entry != null) return entry.Status;
  if (!hasCode) return ModCompatStatus.XmlOnly;
  if (scan == null) return ModCompatStatus.Unchecked;
  if (scan.Risky.Count > 0) return ModCompatStatus.Suspicious;
  if (scan.UsesMpApi) return ModCompatStatus.MpApi;
  return scan.Complete ? ModCompatStatus.ScanOk : ModCompatStatus.Unchecked;
 }

 /// <summary>
 /// The name of what a called method reads or starts when that is local to one player's game: the map
 /// this player looks at, the selection, the camera, open windows, preferences, input, frame counters,
 /// files on this computer, work on another thread or on a later frame, a reference hash. Harmless in the
 /// interface, a desync when the shared simulation depends on it. Null when the call is not such a read.
 /// </summary>
 public static string? LocalStateOf(string declaringType, string member) {
  string name = member.StartsWith("get_", StringComparison.Ordinal) ? member.Substring(4) : member;
  switch (declaringType) {
   case "Verse.Find": return FindLocal.Contains(name) ? "Find." + name : null;
   case "Verse.Current": return null;
   case "Verse.Game": return name == "CurrentMap" ? "Game.CurrentMap" : null;
   case "Verse.Prefs": return member.StartsWith("get_", StringComparison.Ordinal) && name != "DevMode" ? "Prefs." + name : null;
   case "Verse.RealTime": case "Verse.UI": case "UnityEngine.Input": case "UnityEngine.Camera": case "UnityEngine.Screen":
    return declaringType.Substring(declaringType.LastIndexOf('.') + 1) + "." + name;
   case "UnityEngine.Event": return name == "current" ? "Event.current" : null;
   case "UnityEngine.Time": return name == "frameCount" || name == "renderedFrameCount" ? "UnityEngine.Time." + name : null;
   case "Verse.KeyBindingDef": return name == "IsDown" || name == "KeyDownEvent" || name == "JustPressed" ? "KeyBindingDef." + name : null;
   case "RimWorld.Planet.WorldRendererUtility": return name.StartsWith("WorldRendered", StringComparison.Ordinal) || name == "WorldSelected" ? "WorldRendererUtility." + name : null;
   case "UnityEngine.MonoBehaviour": return name.StartsWith("StartCoroutine", StringComparison.Ordinal) ? "Coroutine" : null;
   // ExecuteWhenFinished runs at once during play; a queued long event runs on a later frame.
   case "Verse.LongEventHandler": return name == "QueueLongEvent" ? "LongEventHandler." + name : null;
   case "System.IO.File": case "System.IO.Directory":
    return name.StartsWith("Read", StringComparison.Ordinal) || name.StartsWith("Open", StringComparison.Ordinal) || name == "Exists" || name.StartsWith("Get", StringComparison.Ordinal) || name.StartsWith("Enumerate", StringComparison.Ordinal) ? "File system" : null;
   case "System.IO.StreamReader": case "System.IO.FileStream": return member == ".ctor" ? "File system" : null;
   case "System.Runtime.CompilerServices.RuntimeHelpers": return name == "GetHashCode" ? "RuntimeHelpers.GetHashCode" : null;
   default: return null;
  }
 }

 static readonly HashSet<string> FindLocal = new HashSet<string>(StringComparer.Ordinal) {
  // What this player sees and has chosen. Opening windows, tabs, the targeting cursor or moving the camera
  // only changes this player's screen and is not listed.
  "CurrentMap", "Selector", "DesignatorManager", "PlaySettings", "WorldSelector",
 };

 /// <summary>
 /// Local state that RimCoop itself sets right when it replays a button, menu option or designation on every
 /// computer (the map of the order, the selection it was given for): harmless in those actions, not in ticks.
 /// </summary>
 public static bool SetDuringReplay(string api) =>
  api == "Find.CurrentMap" || api == "Game.CurrentMap" || api == "Find.Selector" || api == "Find.DesignatorManager" || api == "Find.WorldSelector";

 /// <summary>
 /// Interface code by its name: drawing, labels, tooltips, inspect strings, gizmo and menu lists, settings
 /// screens, and what runs once at startup. A game method with such a name is not an entry point of the
 /// shared simulation (the actions of buttons and menu options are, and are found separately).
 /// </summary>
 public static bool IsInterfaceName(string name) {
  foreach (var part in InterfaceNameParts)
   if (name.IndexOf(part, StringComparison.Ordinal) >= 0) return true;
  return InterfaceNames.Contains(name);
 }

 static readonly string[] InterfaceNameParts = {
  "Draw", "GUI", "Gizmo", "Inspect", "Tip", "Label", "Desc", "Explanation", "Print", "Render", "FloatMenu", "Graphic", "Mesh",
  "Overlay", "ExtraSelection", "Icon", "Settings", "Update",
 };
 static readonly HashSet<string> InterfaceNames = new HashSet<string>(StringComparer.Ordinal) {
  "SpecialDisplayStats", "ResolveReferences", "PostLoad", "ConfigErrors", "ToString", "GetHashCode", "Equals", "SelectedUpdate",
  "ExposeData", "PostExposeData", "CompExposeData", "FinalizeInit", "LoadedGame", "StartedNewGame", "FinalizeWorldInit", "LoadGame", "InitNewGame",
 };

 /// <summary>A lambda written inside a gizmo or menu list (a button's or option's action): it runs in the shared simulation.</summary>
 public static bool IsActionLambda(string compilerName) {
  if (compilerName.IndexOf(">b__", StringComparison.Ordinal) < 0) return false;
  int open = compilerName.IndexOf('<'), close = compilerName.IndexOf('>');
  if (open < 0 || close <= open) return false;
  string owner = compilerName.Substring(open + 1, close - open - 1);
  // The lists the game asks for (GetGizmos, CompGetWornGizmosExtra, GetFloatMenuOptions, ...), not menus a
  // mod's own window opens (DrawFloatMenu): those are interface, watched with the window.
  return owner.IndexOf("Gizmos", StringComparison.Ordinal) >= 0 || owner.IndexOf("FloatMenuOption", StringComparison.Ordinal) >= 0;
 }

 /// <summary>Only files RimWorld loads as translations, plus package metadata and documentation.</summary>
 public static bool IsTranslationOnly(IEnumerable<string> relativeFiles) {
  bool hasTranslation = false;
  foreach (var file in relativeFiles) {
   string[] parts = file.Replace('\\', '/').Split('/');
   string name = parts[parts.Length - 1].ToLowerInvariant();
   string extension = Path.GetExtension(name);
   if (name == ".ds_store" || parts.Length == 1 && (name == "loadfolders.xml" ||
       (extension == ".md" || extension == ".txt" || extension == "") &&
       (name.StartsWith("readme", StringComparison.Ordinal) || name.StartsWith("license", StringComparison.Ordinal) ||
        name.StartsWith("changelog", StringComparison.Ordinal)))) continue;
   if (parts.Length == 2 && parts[0].Equals("About", StringComparison.OrdinalIgnoreCase) &&
       (extension == ".png" || extension == ".jpg" || name == "about.xml" ||
        name == "publishedfileid.txt" || name == "manifest.xml")) continue;

   int languageFolder = Array.FindIndex(parts, p => p.Equals("Languages", StringComparison.OrdinalIgnoreCase));
   if (languageFolder < 0 || parts.Length < languageFolder + 3) return false;
   if (parts.Length == languageFolder + 3 && name == "languageinfo.xml") continue;
   if (parts.Length <= languageFolder + 3) return false;
   string kind = parts[languageFolder + 2].ToLowerInvariant();
   if (!((kind == "keyed" || kind == "definjected") && extension == ".xml" ||
         kind == "strings" && extension == ".txt")) return false;
   hasTranslation = true;
  }
  return hasTranslation;
 }

 /// <summary>Randomness and clocks are rewritten by RimCoop in every mod (deterministic inside the simulation); threads are not.</summary>
 public static bool AutoFixed(string api) =>
  api == "UnityEngine.Random" || api == "System.Random" || FixedTime.Contains(api)
  || api.StartsWith("DateTime.", StringComparison.Ordinal) || api == "Environment.TickCount";

 static readonly HashSet<string> FixedTime = new HashSet<string>(StringComparer.Ordinal) {
  "UnityEngine.Time.time", "UnityEngine.Time.unscaledTime", "UnityEngine.Time.realtimeSinceStartup", "UnityEngine.Time.deltaTime", "UnityEngine.Time.unscaledDeltaTime",
 };
 /// <summary>The UnityEngine.Random members ModDeterminism rewrites; other members (state, rotation, ColorHSV...) are reported by name.</summary>
 static readonly HashSet<string> FixedUnityRandom = new HashSet<string>(StringComparer.Ordinal) { "get_value", "Range", "get_insideUnitCircle", "get_insideUnitSphere", "get_onUnitSphere" };

 static readonly HashSet<string> TimeMembers = new HashSet<string>(StringComparer.Ordinal) {
  "get_time", "get_realtimeSinceStartup", "get_realtimeSinceStartupAsDouble", "get_unscaledTime", "get_deltaTime", "get_unscaledDeltaTime", "get_timeAsDouble", "get_fixedTime",
 };

 /// <summary>
 /// The name of the API a called method belongs to when that call is a desync risk inside the
 /// simulation (randomness outside Verse.Rand, wall-clock time, threads), else null.
 /// </summary>
 public static string? RiskOf(string declaringType, string member) {
  switch (declaringType) {
   case "UnityEngine.Random": return FixedUnityRandom.Contains(member) ? "UnityEngine.Random" : "UnityEngine.Random." + (member.StartsWith("get_", StringComparison.Ordinal) ? member.Substring(4) : member);
   case "System.Random": return member == ".ctor" || member.StartsWith("Next", StringComparison.Ordinal) ? "System.Random" : null;
   case "UnityEngine.Time": return TimeMembers.Contains(member) ? "UnityEngine.Time." + member.Substring(4) : null;
   case "System.DateTime": return member == "get_Now" || member == "get_UtcNow" ? "DateTime." + member.Substring(4) : null;
   case "System.Environment": return member == "get_TickCount" ? "Environment.TickCount" : null;
   case "System.Threading.Thread": return member == ".ctor" ? "Thread" : null;
   case "System.Threading.ThreadPool": return member.StartsWith("QueueUserWorkItem", StringComparison.Ordinal) ? "ThreadPool" : null;
   case "System.Threading.Tasks.Task": return member == "Run" || member == "Factory" ? "Task.Run" : null;
   case "System.Threading.Tasks.Parallel": return "Parallel";
   default: return null;
  }
 }
}
}
