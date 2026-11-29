using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// Co-op compatibility of every mod, shown in the game's mod list: a short coloured tag at the end of
/// each row and a tooltip with the explanation. Mods RimCoop has checked come from
/// Mod/Compat/ModCompat.xml; for the others the verdict is automatic: translation-only packs → Native, other packs without assemblies → XmlOnly; an
/// active mod's assemblies are scanned (Harmony patches, own windows, calls that desynchronize inside
/// the simulation — randomness outside Verse.Rand, wall-clock time, threads).
/// </summary>
internal static class ModCompatBook {
 internal const string FileName = "ModCompat.xml";
 static ModCompatTable? table;

 internal static ModCompatTable Table {
  get {
   if (table != null) return table;
   table = ModCompatTable.Empty;
   try {
    var root = LoadedModManager.GetMod<CoopMod>()?.Content?.RootDir;
    if (root == null) return table;
    string path = Path.Combine(Path.Combine(root, "Compat"), FileName);
    if (!File.Exists(path)) { Log.Warning("[RimCoop] Mod compatibility list not found: " + path); return table; }
    table = ModCompatTable.Parse(File.ReadAllText(path));
   } catch (Exception e) { Log.Warning("[RimCoop] Mod compatibility list not loaded: " + e.Message); }
   return table;
  }
 }

 sealed class Info {
  public ModCompatEntry? Entry;
  public bool Official, Self, HasCode, TranslationOnly, Active, Scanned;
  public ModScanResult? Scan;
  public ModCompatStatus Status;
 }
 static readonly Dictionary<ModMetaData, Info> infos = new Dictionary<ModMetaData, Info>();
 static int scanFrame = -1;

 static Info InfoOf(ModMetaData mod) {
  if (!infos.TryGetValue(mod, out var info)) {
   info = new Info { Official = mod.Official, Self = string.Equals(mod.PackageIdNonUnique, "stickeers.rimcoop", StringComparison.OrdinalIgnoreCase) };
   if (!info.Official && !info.Self) {
    info.Entry = Table.Find(mod.PackageIdNonUnique, SteamId(mod));
    info.HasCode = info.Entry == null && HasAssemblies(mod);
    info.TranslationOnly = info.Entry == null && !info.HasCode && IsTranslationOnly(mod);
   }
   infos[mod] = info;
  }
  info.Active = mod.Active;
  // An unknown mod with code is scanned once its assemblies are loaded (it was active at startup),
  // one mod per frame so a long list does not freeze the window.
  if (!info.Scanned && info.HasCode && Time.frameCount != scanFrame && Loaded(mod) is ModContentPack pack) {
   scanFrame = Time.frameCount;
   info.Scanned = true;
   try { info.Scan = ModScanner.Scan(pack); } catch (Exception e) { Log.Warning("[RimCoop] Could not scan " + mod.PackageIdNonUnique + ": " + e.Message); }
  }
  info.Status = info.Self || info.TranslationOnly ? ModCompatStatus.Native : ModCompatRules.Evaluate(info.Entry, info.Official, info.HasCode, info.Scan);
  return info;
 }

 static string SteamId(ModMetaData mod) {
  try { ulong id = mod.GetPublishedFileId().m_PublishedFileId; return id == 0 ? "" : id.ToString(); } catch { return ""; }
 }

 /// <summary>Any .dll in the mod folder except build leftovers (Source, obj) and Harmony itself.</summary>
 static bool HasAssemblies(ModMetaData mod) {
  try {
   var root = mod.RootDir?.FullName;
   if (root == null || !Directory.Exists(root)) return false;
   foreach (var file in Directory.EnumerateFiles(root, "*.dll", SearchOption.AllDirectories)) {
    var relative = file.Substring(root.Length).Replace('\\', '/');
    if (relative.IndexOf("/Source/", StringComparison.OrdinalIgnoreCase) >= 0 || relative.IndexOf("/obj/", StringComparison.OrdinalIgnoreCase) >= 0) continue;
    if (string.Equals(Path.GetFileName(file), "0Harmony.dll", StringComparison.OrdinalIgnoreCase)) continue;
    return true;
   }
  } catch { }
  return false;
 }

 static bool IsTranslationOnly(ModMetaData mod) {
  var root = mod.RootDir?.FullName;
  if (root == null) return false;
  try {
   return ModCompatRules.IsTranslationOnly(Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
    .Select(file => file.Substring(root.Length).TrimStart('/', '\\')));
  } catch (IOException) { return false; }
  catch (UnauthorizedAccessException) { return false; }
 }

 static ModContentPack? Loaded(ModMetaData mod) =>
  LoadedModManager.RunningModsListForReading.FirstOrDefault(p => string.Equals(p.PackageId, mod.PackageId, StringComparison.OrdinalIgnoreCase));

 // ---- drawing ----

 internal const float BadgeWidth = 34f;

 internal static Color ColorOf(ModCompatStatus s) => s switch {
  ModCompatStatus.Native => CoopUi.Good,
  ModCompatStatus.Limited => new Color(0.8f, 0.85f, 0.45f),
  ModCompatStatus.XmlOnly => new Color(0.6f, 0.75f, 0.55f),
  ModCompatStatus.Unchecked => CoopUi.Subtle,
  ModCompatStatus.Suspicious => CoopUi.Warn,
  ModCompatStatus.MpApi => new Color(0.55f, 0.8f, 0.7f),
  _ => CoopUi.Bad,
 };

 internal static void DrawBadge(Rect row, ModMetaData mod) {
  var info = InfoOf(mod);
  var color = ColorOf(info.Status);
  var box = new Rect(row.xMax - BadgeWidth + 2f, row.y + (row.height - 18f) / 2f, BadgeWidth - 4f, 18f);
  var font = Text.Font; var anchor = Text.Anchor; var guiColor = GUI.color;
  Widgets.DrawBoxSolid(box, new Color(color.r, color.g, color.b, 0.18f));
  GUI.color = color;
  Widgets.DrawBox(box);
  Text.Font = GameFont.Tiny;
  Text.Anchor = TextAnchor.MiddleCenter;
  Widgets.Label(box, CoopUi.T("ModCompat.Tag." + info.Status));
  Text.Font = font; Text.Anchor = anchor; GUI.color = guiColor;
  if (Mouse.IsOver(box)) Widgets.DrawHighlight(box);
  TooltipHandler.TipRegion(box, () => Tooltip(mod), 0x52434D00 ^ mod.GetHashCode());
 }

 static string Tooltip(ModMetaData mod) {
  var info = InfoOf(mod);
  var sb = new StringBuilder();
  sb.Append(CoopUi.T("ModCompat.Header").Colorize(ColoredText.TipSectionTitleColor)).Append('\n');
  sb.Append(CoopUi.T("ModCompat.Status." + info.Status).Colorize(ColorOf(info.Status)));
  if (info.Self) { sb.Append("\n\n").Append(CoopUi.T("ModCompat.Self")); return sb.ToString(); }
  if (info.Official) { sb.Append("\n\n").Append(CoopUi.T("ModCompat.Official")); return sb.ToString(); }
  if (info.Entry != null) {
   string note = info.Entry.Note(LanguageDatabase.activeLanguage?.folderName ?? "English");
   if (note.Length > 0) sb.Append("\n\n").Append(note);
   sb.Append("\n\n").Append(CoopUi.T("ModCompat.Listed").Colorize(CoopUi.Subtle));
  } else if (info.TranslationOnly) {
   sb.Append("\n\n").Append(CoopUi.T("ModCompat.TranslationOnlyNote"));
  } else if (!info.HasCode) {
   sb.Append("\n\n").Append(CoopUi.T("ModCompat.XmlOnlyNote"));
  } else {
   sb.Append("\n\n").Append(CoopUi.T("ModCompat.CodeNote"));
   if (info.Scan == null) sb.Append("\n\n").Append(CoopUi.T(info.Scanned ? "ModCompat.ScanFailed" : "ModCompat.Inactive").Colorize(CoopUi.Subtle));
   else {
    var scan = info.Scan;
    sb.Append("\n\n").Append(CoopUi.T("ModCompat.ScanSummary", scan.Patches, scan.Windows));
    if (scan.Windows > 0) sb.Append(' ').Append(CoopUi.T("ModCompat.ScanWindows"));
    if (scan.UsesMpApi) sb.Append("\n").Append(CoopUi.T("ModCompat.MpApiNote"));
    if (scan.Fixed.Count > 0) sb.Append("\n").Append(CoopUi.T("ModCompat.ScanFixed", scan.Fixed.Count));
    if (scan.Risky.Count == 0) sb.Append("\n").Append(CoopUi.T("ModCompat.ScanClean"));
    else {
     sb.Append("\n").Append(CoopUi.T("ModCompat.ScanRisky"));
     foreach (var line in scan.Risky.Take(MaxRiskLines)) sb.Append("\n  - ").Append(line);
     if (scan.Risky.Count > MaxRiskLines) sb.Append("\n  ").Append(CoopUi.T("ModCompat.ScanMore", scan.Risky.Count - MaxRiskLines));
    }
   }
  }
  sb.Append("\n\n").Append(CoopUi.T("ModCompat.SameFiles").Colorize(CoopUi.Subtle));
  return sb.ToString();
 }
 const int MaxRiskLines = 8;
}

/// <summary>Static look at a loaded mod's code: its Harmony patches, its windows and its risky calls.</summary>
internal static class ModScanner {
 internal static ModScanResult Scan(ModContentPack pack) {
  var result = new ModScanResult();
  var assemblies = new HashSet<Assembly>(pack.assemblies.loadedAssemblies.Where(a => !IsHarmony(a)));
  if (assemblies.Count == 0) return result;
  foreach (var original in Harmony.GetAllPatchedMethods().ToList()) {
   var info = Harmony.GetPatchInfo(original);
   if (info == null) continue;
   foreach (var patch in info.Prefixes.Concat(info.Postfixes).Concat(info.Transpilers).Concat(info.Finalizers))
    if (patch.PatchMethod?.DeclaringType != null && assemblies.Contains(patch.PatchMethod.DeclaringType.Assembly)) result.Patches++;
  }
  var seen = new HashSet<string>(StringComparer.Ordinal);
  result.UsesMpApi = assemblies.Any(a => { try { return a.GetReferencedAssemblies().Any(r => r.Name == "0MultiplayerAPI"); } catch { return false; } });
  foreach (var assembly in assemblies) {
   foreach (var type in TypesOf(assembly)) {
    if (typeof(Window).IsAssignableFrom(type) && !type.IsAbstract) result.Windows++;
    MethodBase[] methods;
    try { methods = type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Cast<MethodBase>().Concat(type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)).ToArray(); } catch { continue; }
    foreach (var method in methods) {
     if (method.IsAbstract || method.ContainsGenericParameters) continue;
     result.Methods++;
     foreach (var called in IlCalls.Of(method)) {
      var api = ModCompatRules.RiskOf(called.DeclaringType?.FullName ?? "", called.Name);
      if (api == null) continue;
      string line = Readable(type) + "." + method.Name + " -> " + api;
      if (seen.Add(line)) (ModCompatRules.AutoFixed(api) ? result.Fixed : result.Risky).Add(line);
     }
    }
   }
  }
  return result;
 }

 static bool IsHarmony(Assembly a) => a.GetName().Name == "0Harmony" || a.GetName().Name == "HarmonyLib";

 static IEnumerable<Type> TypesOf(Assembly assembly) {
  try { return assembly.GetTypes(); } catch (ReflectionTypeLoadException e) { return e.Types.Where(t => t != null)!; } catch { return Array.Empty<Type>(); }
 }

 /// <summary>A compiler-generated lambda or iterator class is named by the type that wrote it.</summary>
 static string Readable(Type type) {
  while (type.DeclaringType != null && type.Name.Contains("<")) type = type.DeclaringType;
  return type.Name;
 }
}

// ---- patches ----

/// <summary>Leaves room for the tag at the end of each mod row, then draws it.</summary>
[HarmonyPatch(typeof(Page_ModsConfig), "DoModRow")]
static class ModRowCompatBadgePatch {
 static void Prefix(ref Rect r, out Rect __state) {
  __state = r;
  r.width -= ModCompatBook.BadgeWidth;
 }

 static void Postfix(Rect __state, ModMetaData mod) {
  if (mod == null) return;
  try { ModCompatBook.DrawBadge(__state, mod); } catch (Exception e) { Log.ErrorOnce("[RimCoop] Mod compatibility tag failed: " + e, 0x52434D01); }
 }
}
}
