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
/// Connector/Compat/ModCompat.xml; for the others the verdict is automatic: translation-only packs → Native, other packs without assemblies → XmlOnly; an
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
    var root = LoadedModManager.RunningModsListForReading.FirstOrDefault(m => m.assemblies.loadedAssemblies.Contains(typeof(ModCompatBook).Assembly))?.RootDir;
    if (root == null) return table;
    string path = Path.Combine(Path.Combine(root, "Compat"), FileName);
    if (!File.Exists(path)) { Log.Warning("[RimCoop] Mod compatibility list not found: " + path); return table; }
    table = ModCompatTable.Parse(File.ReadAllText(path));
   } catch (Exception e) { Log.Warning("[RimCoop] Mod compatibility list not loaded: " + e.Message); }
   return table;
  }
 }

 internal sealed class Info {
  public ModCompatEntry? Entry;
  public bool Official, Self, HasCode, TranslationOnly, Active, Scanned;
  public ModScanResult? Scan;
  public ModCompatStatus Status;
 }
 static readonly Dictionary<ModMetaData, Info> infos = new Dictionary<ModMetaData, Info>();
 static int scanFrame = -1;

 internal static Info InfoOf(ModMetaData mod) {
  if (!infos.TryGetValue(mod, out var info)) {
   info = new Info { Official = mod.Official, Self = string.Equals(mod.PackageIdNonUnique, "stickeers.rimcoop", StringComparison.OrdinalIgnoreCase) || string.Equals(mod.PackageIdNonUnique, RimCoop.Core.ModListDiff.ConnectorId, StringComparison.OrdinalIgnoreCase) };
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
  ModCompatStatus.ScanOk => CoopUi.Good,
  ModCompatStatus.CodeOnly => CoopUi.Good,
  ModCompatStatus.Limited => new Color(0.8f, 0.85f, 0.45f),
  ModCompatStatus.XmlOnly => new Color(0.6f, 0.75f, 0.55f),
  ModCompatStatus.Unchecked => CoopUi.Subtle,
  ModCompatStatus.Suspicious => CoopUi.Warn,
  ModCompatStatus.MpApi => new Color(0.55f, 0.8f, 0.7f),
  _ => CoopUi.Bad,
 };

 /// <summary>The mark at the end of a mod's row: a filled pill in the verdict's colour; a click opens the report.</summary>
 internal static void DrawBadge(Rect row, ModMetaData mod) {
  var info = InfoOf(mod);
  var box = new Rect(row.xMax - BadgeWidth + 2f, row.y + (row.height - 18f) / 2f, BadgeWidth - 4f, 18f);
  Pill(box, info.Status, Mouse.IsOver(box));
  TooltipHandler.TipRegion(box, () => Tooltip(mod), 0x52434D00 ^ mod.GetHashCode());
  if (Widgets.ButtonInvisible(box)) OpenReport(mod);
 }

 static void Pill(Rect box, ModCompatStatus status, bool over) {
  var color = ColorOf(status);
  var font = Text.Font; var anchor = Text.Anchor; var guiColor = GUI.color;
  float shade = over ? 0.65f : 0.45f;
  Widgets.DrawBoxSolid(box, new Color(color.r * shade, color.g * shade, color.b * shade, 0.95f));
  GUI.color = color;
  Widgets.DrawBox(box);
  GUI.color = Color.white;
  Text.Font = GameFont.Tiny;
  Text.Anchor = TextAnchor.MiddleCenter;
  Widgets.Label(box, CoopUi.T("ModCompat.Tag." + status));
  Text.Font = font; Text.Anchor = anchor; GUI.color = guiColor;
 }

 static void OpenReport(ModMetaData mod) => Find.WindowStack.Add(new Dialog_MessageBox(Tooltip(mod), title: mod.Name));

 internal const float CardHeight = 74f;

 /// <summary>The verdict for the chosen mod, in words, under its description.</summary>
 internal static void DrawCard(Rect r, ModMetaData mod) {
  var info = InfoOf(mod);
  var color = ColorOf(info.Status);
  var font = Text.Font; var anchor = Text.Anchor; var wrap = Text.WordWrap; var guiColor = GUI.color;
  CoopUi.Panel(r);
  Widgets.DrawBoxSolid(new Rect(r.x, r.y, 4f, r.height), color);
  Pill(new Rect(r.x + 12f, r.y + (r.height - 28f) / 2f, 32f, 28f), info.Status, false);
  var button = new Rect(r.xMax - 108f, r.yMax - 38f, 100f, 30f);
  float left = r.x + 52f, width = button.x - left - 8f;
  Text.Anchor = TextAnchor.UpperLeft; Text.WordWrap = false;
  // The title has the whole width: the button stands beside the verdict under it.
  Text.Font = GameFont.Small; GUI.color = CoopUi.Accent;
  float title = r.xMax - left - 8f;
  Widgets.Label(new Rect(left, r.y + 7f, title, 24f), CoopUi.T("ModCompat.Header").Truncate(title));
  // A long verdict takes two lines of the small print instead of being cut off.
  string status = CoopUi.T(IsHarmony(mod) ? "ModCompat.Required" : "ModCompat.Status." + info.Status);
  var line = new Rect(left, r.y + 32f, width, r.height - 34f);
  Text.Font = GameFont.Small; GUI.color = color;
  if (Text.CalcSize(status).x > width) Text.Font = GameFont.Tiny;
  Text.WordWrap = true; Text.Anchor = TextAnchor.MiddleLeft;
  Widgets.Label(line, status);
  GUI.color = guiColor; Text.WordWrap = wrap; Text.Font = font; Text.Anchor = anchor;
  TooltipHandler.TipRegion(line, status);
  if (Widgets.ButtonText(button, CoopUi.T("Dup.Details"))) OpenReport(mod);
 }

 static string Tooltip(ModMetaData mod) {
  var info = InfoOf(mod);
  var sb = new StringBuilder();
  sb.Append(CoopUi.T("ModCompat.Header").Colorize(ColoredText.TipSectionTitleColor)).Append('\n');
  sb.Append(CoopUi.T("ModCompat.Status." + info.Status).Colorize(ColorOf(info.Status)));
  if (IsHarmony(mod)) sb.Append("\n\n").Append(CoopUi.T("ModCompat.Required"));
  if (info.Self) { sb.Append("\n\n").Append(CoopUi.T("ModCompat.Self")); return sb.ToString(); }
  if (info.Official) { sb.Append("\n\n").Append(CoopUi.T("ModCompat.Official")); return sb.ToString(); }
  if (info.Entry != null) {
   string note = info.Entry.Note(Session.LanguageName(LanguageDatabase.activeLanguage?.folderName ?? "English"));
   if (note.Length > 0) sb.Append("\n\n").Append(note);
   sb.Append("\n\n").Append(CoopUi.T("ModCompat.Listed").Colorize(CoopUi.Subtle));
  } else if (info.TranslationOnly) {
   sb.Append("\n\n").Append(CoopUi.T("ModCompat.TranslationOnlyNote"));
  } else if (!info.HasCode) {
   sb.Append("\n\n").Append(CoopUi.T("ModCompat.XmlOnlyNote"));
  } else {
   if (info.Status != ModCompatStatus.ScanOk) sb.Append("\n\n").Append(CoopUi.T("ModCompat.CodeNote"));
   if (info.Scan == null) sb.Append("\n\n").Append(CoopUi.T(info.Scanned ? "ModCompat.ScanFailed" : "ModCompat.Inactive").Colorize(CoopUi.Subtle));
   else {
    var scan = info.Scan;
    sb.Append("\n\n").Append(CoopUi.T("ModCompat.ScanSummary", scan.Roots, scan.Reached, scan.Patches, scan.Windows));
    if (scan.Windows > 0) sb.Append(' ').Append(CoopUi.T("ModCompat.ScanWindows"));
    if (scan.UsesMpApi) sb.Append("\n").Append(CoopUi.T("ModCompat.MpApiNote"));
    if (scan.Fixed.Count > 0) sb.Append("\n").Append(CoopUi.T("ModCompat.ScanFixed", scan.Fixed.Count));
    if (!scan.Complete) sb.Append("\n").Append(CoopUi.T("ModCompat.ScanIncomplete"));
    if (scan.Risky.Count == 0) sb.Append("\n").Append(CoopUi.T("ModCompat.ScanClean"));
    else {
     sb.Append("\n").Append(CoopUi.T("ModCompat.ScanRisky"));
     foreach (var line in scan.Risky.Take(MaxRiskLines)) sb.Append("\n  - ").Append(line);
     if (scan.Risky.Count > MaxRiskLines) sb.Append("\n  ").Append(CoopUi.T("ModCompat.ScanMore", scan.Risky.Count - MaxRiskLines));
    }
   }
  }
  if (info.Scan != null) sb.Append("\n\n").Append(CoopUi.T("ModCompat.ScanLimit").Colorize(CoopUi.Subtle));
  sb.Append("\n\n").Append(CoopUi.T("ModCompat.SameFiles").Colorize(CoopUi.Subtle));
  return sb.ToString();
 }
 const int MaxRiskLines = 8;
 static bool IsHarmony(ModMetaData mod) => mod.SamePackageId(HarmonyWithRimCoop.Harmony, true);
}

/// <summary>Static look at a loaded mod's code: its Harmony patches, its windows and its risky calls.</summary>
/// <summary>
/// The automatic check of a loaded mod's code. It does not look at every method alike: interface code (windows,
/// tabs, drawing, tooltips) runs only on the computer of the player using it, and RimCoop's window watch
/// (ModWindowWatch) already sends what mod windows change. A desync comes from code that runs in the shared
/// simulation on every computer and gives different results there. So the scan
///  1. finds the mod's entry points into the simulation: overrides of the game's methods that run during play
///     (ticks, jobs, work givers, incidents, comps, hediffs, map/world/game components, designations), the
///     actions of its buttons and menu options (RimCoop replays them on every computer), and its Harmony
///     patches of game logic;
///  2. follows every call from there through the mod's own code (including lambdas, iterators, overrides in the
///     mod and interface implementations);
///  3. on that path, reports calls that read one player's own state (the map on screen, selection, camera,
///     open windows, preferences, input, frame counter, files), run work on another thread, a coroutine or a
///     later frame, use reference hashes, or draw randomness or time that RimCoop does not make identical.
/// Nothing found and every method readable: OK. Randomness through System.Random/UnityEngine.Random and
/// clocks are made identical by RimCoop itself (ModDeterminism) and are only counted.
/// </summary>
internal static class ModScanner {
 static readonly Assembly gameAssembly = typeof(Thing).Assembly;
 const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

 /// <summary>Game types whose code is interface only (their buttons' actions are handled separately).</summary>
 static readonly Type[] InterfaceTypes = new[] {
  typeof(Window), typeof(ITab), typeof(Gizmo), typeof(Mod), typeof(ModSettings), typeof(MainButtonWorker), typeof(Alert),
  typeof(PawnColumnWorker), typeof(Graphic), typeof(SectionLayer), typeof(Listing), typeof(Designator),
  AccessTools.TypeByName("Verse.PawnRenderNode"), AccessTools.TypeByName("Verse.PawnRenderNodeWorker"),
  AccessTools.TypeByName("Verse.PawnRenderSubWorker"), typeof(Def), typeof(MainTabsRoot), typeof(UIRoot), typeof(LanguageDatabase),
  typeof(LoadedModManager), typeof(PlayDataLoader), typeof(Root), typeof(MainMenuDrawer),
 }.Where(t => t != null).ToArray()!;

 // Harmony's patch list, read once for all mods of one look at the mod list (it takes most of a scan).
 static List<(MethodBase original, Patches info)>? patchCache;
 static float patchCacheAt = -100f;

 static List<(MethodBase original, Patches info)> AllPatches() {
  if (patchCache == null || UnityEngine.Time.realtimeSinceStartup - patchCacheAt > 30f) {
   patchCache = new List<(MethodBase, Patches)>();
   foreach (var original in Harmony.GetAllPatchedMethods().ToList()) {
    var info = Harmony.GetPatchInfo(original);
    if (info != null) patchCache.Add((original, info));
   }
   patchCacheAt = UnityEngine.Time.realtimeSinceStartup;
  }
  return patchCache;
 }

 internal static ModScanResult Scan(ModContentPack pack) {
  var result = new ModScanResult();
  var assemblies = new HashSet<Assembly>(pack.assemblies.loadedAssemblies.Where(a => !IsHarmony(a)));
  if (assemblies.Count == 0) return result;
  result.UsesMpApi = assemblies.Any(a => { try { return a.GetReferencedAssemblies().Any(r => r.Name == "0MultiplayerAPI"); } catch { return false; } });

  // Every method of the mod, the overrides of each virtual method and the implementations of each interface method.
  var methods = new List<MethodBase>();
  var overrides = new Dictionary<MethodBase, List<MethodBase>>();
  var byType = new Dictionary<Type, List<MethodBase>>();
  foreach (var assembly in assemblies)
   foreach (var type in TypesOf(assembly, result)) {
    if (typeof(Window).IsAssignableFrom(type) && !type.IsAbstract) result.Windows++;
    MethodBase[] declared;
    try { declared = type.GetMethods(All).Cast<MethodBase>().Concat(type.GetConstructors(All)).ToArray(); } catch { result.Complete = false; continue; }
    byType[type] = declared.ToList();
    foreach (var method in declared) {
     if (!HasCode(method)) continue;
     methods.Add(method);
     if (method is MethodInfo mi && mi.IsVirtual) {
      var root = mi.GetBaseDefinition();
      if (!overrides.TryGetValue(root, out var list)) overrides[root] = list = new List<MethodBase>();
      list.Add(method);
     }
    }
    if (type.IsInterface) continue;
    Type[] interfaces;
    try { interfaces = type.GetInterfaces(); } catch { continue; }
    foreach (var face in interfaces) {
     if (!assemblies.Contains(face.Assembly)) continue;
     try {
      var map = type.GetInterfaceMap(face);
      for (int i = 0; i < map.InterfaceMethods.Length; i++) {
       var key = Definition(map.InterfaceMethods[i]);
       if (!overrides.TryGetValue(key, out var list)) overrides[key] = list = new List<MethodBase>();
       list.Add(map.TargetMethods[i]);
      }
     } catch { }
    }
   }
  result.Methods = methods.Count;

  // Two walks: from ticks and other game logic, and from the actions RimCoop replays (buttons, menu options,
  // designations), during which it sets the order's map and selection itself.
  var tickRoots = new List<MethodBase>();
  var actionRoots = new List<MethodBase>();
  foreach (var method in methods) {
   var kind = EntryKind(method);
   if (kind == 1) tickRoots.Add(method); else if (kind == 2) actionRoots.Add(method);
  }

  foreach (var (original, info) in AllPatches()) {
   bool gameLogic = !IsInterface(original);
   foreach (var patch in info.Prefixes.Concat(info.Postfixes).Concat(info.Finalizers)) {
    var pm = patch.PatchMethod;
    if (pm?.DeclaringType == null || !assemblies.Contains(pm.DeclaringType.Assembly)) continue;
    result.Patches++;
    if (gameLogic) tickRoots.Add(pm);
   }
   foreach (var patch in info.Transpilers) {
    var pm = patch.PatchMethod;
    if (pm?.DeclaringType == null || !assemblies.Contains(pm.DeclaringType.Assembly)) continue;
    result.Patches++;
    // What a transpiler inserts into game code is not visible here: its class's other static methods
    // are taken as called from the patched game method.
    if (gameLogic && byType.TryGetValue(pm.DeclaringType, out var helpers))
     foreach (var helper in helpers) if (helper.IsStatic && helper != pm && helper is MethodInfo) tickRoots.Add(helper);
   }
  }

  var seen = new HashSet<string>(StringComparer.Ordinal);
  var reached = new HashSet<MethodBase>();
  Walk(tickRoots, false);
  Walk(actionRoots, true);
  result.Reached = reached.Count;
  return result;

  void Walk(List<MethodBase> roots, bool replayed) {
  var queue = new Queue<MethodBase>();
  var seenMethods = new HashSet<MethodBase>();
  void Enqueue(MethodBase m) { m = Definition(m); if (HasCode(m) && seenMethods.Add(m)) queue.Enqueue(m); }
  foreach (var root in roots) Enqueue(root);
  result.Roots += queue.Count;
  while (queue.Count > 0) {
   var method = queue.Dequeue();
   reached.Add(method);
   bool readable = false;
   foreach (var called in IlCalls.Of(method)) {
    readable = true;
    var declaring = called.DeclaringType;
    if (declaring == null) continue;
    if (assemblies.Contains(declaring.Assembly)) {
     Enqueue(called);
     if (overrides.TryGetValue(Definition(called), out var more)) foreach (var m in more) Enqueue(m);
     // A lambda's display class or an iterator: its other methods (MoveNext) run as part of this one.
     if (IsCompilerMade(declaring) && byType.TryGetValue(declaring.IsGenericType ? declaring.GetGenericTypeDefinition() : declaring, out var parts))
      foreach (var m in parts) Enqueue(m);
     continue;
    }
    string declaringName = declaring.FullName ?? declaring.Name;
    string? api = ModCompatRules.LocalStateOf(declaringName, called.Name) ?? ModCompatRules.RiskOf(declaringName, called.Name);
    if (api == null || replayed && ModCompatRules.SetDuringReplay(api)) continue;
    string line = Readable(method.DeclaringType) + "." + UserName(method) + " -> " + api;
    if (seen.Add(line)) (ModCompatRules.AutoFixed(api) ? result.Fixed : result.Risky).Add(line);
   }
   if (!readable && HasBody(method) == false) result.Complete = false;
  }
  }
 }

 /// <summary>A method with IL of its own (not abstract, extern, a delegate's runtime method or an internal call).</summary>
 static bool HasCode(MethodBase m) {
  if (m.IsAbstract) return false;
  try {
   var flags = m.GetMethodImplementationFlags();
   if ((flags & (MethodImplAttributes.Runtime | MethodImplAttributes.InternalCall)) != 0) return false;
  } catch { return false; }
  return (m.Attributes & MethodAttributes.PinvokeImpl) == 0;
 }

 /// <summary>
 /// How the shared simulation reaches a method of the mod: 1 the game calls it during play (an override of a game
 /// method), 2 RimCoop replays it on every computer (a button, a menu option, a designation), 0 neither.
 /// </summary>
 static int EntryKind(MethodBase method) {
  var type = method.DeclaringType;
  if (type == null) return 0;
  if (IsCompilerMade(type) || method.Name.IndexOf('<') >= 0) {
   var outer = type;
   while (outer.DeclaringType != null && IsCompilerMade(outer)) outer = outer.DeclaringType;
   bool ownWindow = typeof(Window).IsAssignableFrom(outer) || typeof(ITab).IsAssignableFrom(outer);
   return !ownWindow && ModCompatRules.IsActionLambda(method.Name) ? 2 : 0;
  }
  if (!(method is MethodInfo mi) || !mi.IsVirtual) return 0;
  var root = mi.GetBaseDefinition();
  if (root == mi || root.DeclaringType?.Assembly != gameAssembly) return 0;
  // Buttons and designators are interface, but what they do is replayed on every computer.
  if (typeof(Command).IsAssignableFrom(type) && mi.Name == nameof(Command.ProcessInput)) return 2;
  if (typeof(Designator).IsAssignableFrom(type)) return mi.Name.StartsWith("Designate", StringComparison.Ordinal) ? 2 : 0;
  if (InterfaceTypes.Any(t => t.IsAssignableFrom(type))) return 0;
  return ModCompatRules.IsInterfaceName(mi.Name) ? 0 : 1;
 }

 /// <summary>A game method that only the interface calls (a patch of it is not simulation code).</summary>
 static bool IsInterface(MethodBase original) {
  var type = original.DeclaringType;
  if (type == null) return false;
  if (typeof(Command).IsAssignableFrom(type) && original.Name == nameof(Command.ProcessInput)) return false;
  if (typeof(Designator).IsAssignableFrom(type) && original.Name.StartsWith("Designate", StringComparison.Ordinal)) return false;
  return InterfaceTypes.Any(t => t.IsAssignableFrom(type)) || ModCompatRules.IsInterfaceName(original.Name)
   || type.Namespace == "UnityEngine" || type.FullName == "Verse.Widgets" || type.FullName == "Verse.Text";
 }

 static MethodBase Definition(MethodBase m) {
  try {
   if (m is MethodInfo mi && mi.IsGenericMethod && !mi.IsGenericMethodDefinition) m = mi.GetGenericMethodDefinition();
   var type = m.DeclaringType;
   if (type != null && type.IsGenericType && !type.IsGenericTypeDefinition) {
    var open = type.GetGenericTypeDefinition();
    foreach (var candidate in open.GetMethods(All).Cast<MethodBase>().Concat(open.GetConstructors(All)))
     if (candidate.MetadataToken == m.MetadataToken) return candidate;
   }
  } catch { }
  return m;
 }

 static bool? HasBody(MethodBase method) {
  try { return method.GetMethodBody() != null; } catch { return false; }
 }

 static bool IsCompilerMade(Type type) => type.Name.IndexOf('<') >= 0 || type.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), false);

 static bool IsHarmony(Assembly a) => a.GetName().Name == "0Harmony" || a.GetName().Name == "HarmonyLib";

 static IEnumerable<Type> TypesOf(Assembly assembly, ModScanResult result) {
  try { return assembly.GetTypes(); }
  catch (ReflectionTypeLoadException e) { result.Complete = false; return e.Types.Where(t => t != null)!; }
  catch { result.Complete = false; return Array.Empty<Type>(); }
 }

 /// <summary>A compiler-generated lambda or iterator class is named by the type that wrote it.</summary>
 static string Readable(Type? type) {
  if (type == null) return "?";
  while (type.DeclaringType != null && type.Name.Contains("<")) type = type.DeclaringType;
  return type.Name;
 }

 /// <summary>"&lt;CompGetGizmosExtra&gt;b__3_0" reads as "CompGetGizmosExtra (action)".</summary>
 static string UserName(MethodBase method) {
  string name = method.Name;
  string owner = method.DeclaringType?.Name ?? "";
  string source = name.IndexOf('<') >= 0 ? name : owner.IndexOf('<') >= 0 ? owner : "";
  if (source.Length == 0) return name;
  int open = source.IndexOf('<'), close = source.IndexOf('>');
  string inner = close > open ? source.Substring(open + 1, close - open - 1) : name;
  return ModCompatRules.IsActionLambda(name) ? inner + " (action)" : inner;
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

/// <summary>Takes a strip off the bottom of the chosen mod's information and puts the co-op verdict there.</summary>
[HarmonyPatch(typeof(Page_ModsConfig), "DoModInfo")]
static class ModInfoCompatCardPatch {
 // The mod window has already left room for what lies under this area.
 const float ButtonsHeight = 0f;

 // RimCoop's own page needs no verdict about RimCoop.
 static bool Shown(ModMetaData mod) => mod != null && !ModManager.GroupOpen && !ModCompatBook.InfoOf(mod).Self;

 // Before the mod window's own panel, which stops the prefixes that come after it.
 [HarmonyPriority(Priority.VeryHigh)]
 static void Prefix(ref Rect r, ModMetaData mod, out Rect __state) {
  __state = r;
  if (Shown(mod)) r.height -= ModCompatBook.CardHeight + ButtonsHeight + 8f;
 }

 static void Postfix(Rect __state, ModMetaData mod) {
  if (!Shown(mod)) return;
  try { ModCompatBook.DrawCard(new Rect(__state.x, __state.yMax - ButtonsHeight - ModCompatBook.CardHeight, __state.width, ModCompatBook.CardHeight), mod); }
  catch (Exception e) { Log.ErrorOnce("[RimCoop] Mod compatibility card failed: " + e, 0x52434D02); }
 }
}
}
