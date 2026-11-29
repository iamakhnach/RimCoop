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

 /// <summary>Only the statuses the list may assign; the automatic ones are not allowed in the file.</summary>
 static bool TryStatus(string text, out ModCompatStatus status) {
  switch ((text ?? "").Trim()) {
   case "Native": status = ModCompatStatus.Native; return true;
   case "Limited": status = ModCompatStatus.Limited; return true;
   case "NeedsWork": status = ModCompatStatus.NeedsWork; return true;
   case "Unsupported": status = ModCompatStatus.Unsupported; return true;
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
 /// <summary>The mod's code references the Multiplayer API (0MultiplayerAPI.dll).</summary>
 public bool UsesMpApi;
 /// <summary>"Type.Method -> API" for every suspicious call RimCoop cannot fix, in scan order, without duplicates.</summary>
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
  if (scan != null && scan.Risky.Count > 0) return ModCompatStatus.Suspicious;
  return scan != null && scan.UsesMpApi ? ModCompatStatus.MpApi : ModCompatStatus.Unchecked;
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
