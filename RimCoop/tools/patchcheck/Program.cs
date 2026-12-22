using System; using System.Reflection.Emit; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection; using System.Runtime.Loader; using HarmonyLib; using Cecil = Mono.Cecil;
// Checks without starting the game that RimCoop's patches still find their targets (see README.md).
if (args.Length != 3) { Console.WriteLine("usage: patchcheck <mods.tsv> <folder with Assembly-CSharp.dll> <RimCoop repository>"); return 2; }
var game = Path.GetFullPath(args[1]); var repo = Path.GetFullPath(args[2]);
var work = Path.Combine(AppContext.BaseDirectory, "work"); var fwd = Path.Combine(work, "fwd"); var save = Path.Combine(work, "save");
Directory.CreateDirectory(fwd); Directory.CreateDirectory(save);
var mods = File.ReadAllLines(args[0]).Select(l => l.Split('\t')).ToList();
var active = new HashSet<string>(mods.Select(m => m[1]), StringComparer.OrdinalIgnoreCase);
var files = new List<string>();
files.AddRange(mods.SelectMany(m => m[4].Split(';')).Where(File.Exists));
var own = new[] { "Mod/Assemblies/RimCoop.Core.dll", "Mod/Assemblies/RimCoop.dll", "../RimCoopConnector/Mod/Assemblies/0MultiplayerAPI.dll", "../RimCoopConnector/Mod/Assemblies/Multiplayer.dll", "../RimCoopConnector/Mod/Assemblies/RimCoop.Connector.Support.dll", "../RimCoopConnector/Mod/Assemblies/RimCoop.Connector.dll" }.Select(f => Path.Combine(repo, f)).Where(File.Exists).ToList();
// This Mac build of the game has no Unity module files: write forwarders from the names the mods reference to where the types live.
{
  var defined = new Dictionary<string, Cecil.AssemblyNameReference>();
  foreach (var f in Directory.GetFiles(game, "*.dll")) { try { var m = Cecil.ModuleDefinition.ReadModule(f); foreach (var t in m.Types) defined.TryAdd(t.FullName, m.Assembly.Name); } catch { } }
  var wanted = new Dictionary<string, Dictionary<string, Cecil.TypeReference>>();
  foreach (var f in files.Concat(own).Append(game + "/Assembly-CSharp.dll")) { try { var m = Cecil.ModuleDefinition.ReadModule(f); foreach (var t in m.GetTypeReferences()) if (t.DeclaringType == null && t.Scope is Cecil.AssemblyNameReference a && a.Name.StartsWith("Unity") && !File.Exists(game + "/" + a.Name + ".dll")) { if (!wanted.TryGetValue(a.Name, out var set)) wanted[a.Name] = set = new(); set[t.FullName] = t; } } catch { } }
  foreach (var (name, set) in wanted) {
    var asm = Cecil.AssemblyDefinition.CreateAssembly(new Cecil.AssemblyNameDefinition(name, new Version(0, 0, 0, 0)), name, Cecil.ModuleKind.Dll);
    int lost = 0;
    foreach (var (full, t) in set) { if (!defined.TryGetValue(full, out var target)) { lost++; continue; }
      var reference = asm.MainModule.AssemblyReferences.FirstOrDefault(r => r.Name == target.Name); if (reference == null) { reference = new Cecil.AssemblyNameReference(target.Name, target.Version); asm.MainModule.AssemblyReferences.Add(reference); }
      asm.MainModule.ExportedTypes.Add(new Cecil.ExportedType(t.Namespace, t.Name, asm.MainModule, reference) { Attributes = (Cecil.TypeAttributes)0x00200000 }); }
    asm.Write(Path.Combine(fwd, name + ".dll"));
    if (lost > 0) Console.WriteLine($"FWD {name}: {lost} types not found");
  }
}
AssemblyLoadContext.Default.Resolving += (ctx, name) => {
  // Mods are built against different Harmony versions; the game gives all of them the one that is loaded.
  if (name.Name == "0Harmony") return typeof(Harmony).Assembly;
  if (name.Name.StartsWith("System") || name.Name is "mscorlib" or "netstandard") { try { return Assembly.Load(new AssemblyName(name.Name)); } catch { return null; } }
  foreach (var dir in new[] { game, fwd }.Concat(own.Select(Path.GetDirectoryName)).Concat(files.Select(Path.GetDirectoryName))) { var p = Path.Combine(dir, name.Name + ".dll"); if (File.Exists(p)) return ctx.LoadFromAssemblyPath(Path.GetFullPath(p)); }
  return null; };
int loadFail = 0;
// A mod DLL marked for one processor runs in the game's Mono all the same: load a copy without the mark.
var anyCpu = Path.Combine(work, "anycpu"); Directory.CreateDirectory(anyCpu);
string Portable(string path) {
  try { var resolver = new Cecil.DefaultAssemblyResolver(); resolver.AddSearchDirectory(game); resolver.AddSearchDirectory(fwd);
    using var m = Cecil.ModuleDefinition.ReadModule(path, new Cecil.ReaderParameters { AssemblyResolver = resolver });
    var x86 = m.Architecture == Cecil.TargetArchitecture.I386 && (m.Attributes & (Cecil.ModuleAttributes.Required32Bit | Cecil.ModuleAttributes.Preferred32Bit)) != 0;
    if (m.Architecture != Cecil.TargetArchitecture.AMD64 && !x86) return path;
    m.Architecture = Cecil.TargetArchitecture.I386; m.Attributes &= ~(Cecil.ModuleAttributes.Required32Bit | Cecil.ModuleAttributes.Preferred32Bit);
    var copy = Path.Combine(anyCpu, Path.GetFileName(path)); m.Write(copy); return copy;
  } catch (Exception e) { Console.WriteLine("LOAD " + Path.GetFileName(path) + ": no portable copy, " + e.Message.Split('\n')[0]); return path; }
}
foreach (var f in new[] { game + "/Assembly-CSharp.dll" }.Concat(files).Concat(own)) { try { Assembly.LoadFrom(Portable(f)); } catch (Exception e) { loadFail++; Console.WriteLine("LOAD " + Path.GetFileName(f) + ": " + e.GetType().Name + " " + e.Message.Split('\n')[0]); } }
var ours = AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name.StartsWith("RimCoop")).ToList();
int applied = 0, other = 0, transpilers = 0, unasked = 0;
{ var f = AccessTools.Field(AccessTools.TypeByName("Verse.GenFilePaths"), "saveDataPath"); f?.SetValue(null, save); }

string Name(MethodBase m) => m.DeclaringType?.FullName + "." + m.Name;
foreach (var asm in ours) {
 Type[] types; try { types = asm.GetTypes(); } catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray(); Console.WriteLine("TYPES " + asm.GetName().Name + ": " + e.LoaderExceptions.First().Message); }
 foreach (var type in types) {
  try {
   var classInfo = HarmonyMethodExtensions.GetFromType(type);
   if (classInfo == null || classInfo.Count == 0) continue;
   var forMod = type.GetCustomAttributes(false).FirstOrDefault(a => a.GetType().Name == "ForModAttribute");
   if (forMod != null) { var id = (string)(forMod.GetType().GetProperty("PackageId")?.GetValue(forMod) ?? forMod.GetType().GetField("PackageId", AccessTools.all)?.GetValue(forMod)); if (!active.Contains(id)) { other++; continue; } }
   MethodInfo M(string n) => type.GetMethods(AccessTools.allDeclared).FirstOrDefault(m => m.Name == n);
   var patches = type.GetMethods(AccessTools.allDeclared).Where(m => m.IsStatic && (new[] { "Prefix", "Postfix", "Finalizer", "Transpiler" }.Contains(m.Name) || m.GetCustomAttributes(false).Any(a => a.GetType().Name is "HarmonyPrefix" or "HarmonyPostfix" or "HarmonyFinalizer" or "HarmonyTranspiler"))).ToList();
   var prepare = M("Prepare");
   if (prepare != null && prepare.ReturnType == typeof(bool)) { var ok = true; try { ok = (bool)prepare.Invoke(null, prepare.GetParameters().Length == 0 ? null : new object[prepare.GetParameters().Length]); }
     // Conditions that ask the running game (an expansion being active) cannot be answered here: check the target anyway.
     catch (TargetInvocationException) { unasked++; }
     if (!ok) { Console.WriteLine((forMod != null ? "DECLINED-ACTIVE " : "declined ") + type.FullName); continue; } }
   var targets = new List<MethodBase>();
   if (M("TargetMethods") is MethodInfo many) targets.AddRange(((System.Collections.IEnumerable)many.Invoke(null, new object[many.GetParameters().Length])).Cast<MethodBase>());
   else if (M("TargetMethod") is MethodInfo one) targets.Add((MethodBase)one.Invoke(null, new object[one.GetParameters().Length]));
   else {
    var groups = new List<HarmonyMethod>();
    var methodAttrs = patches.Select(p => HarmonyMethodExtensions.GetFromMethod(p)).Where(l => l.Count > 0).ToList();
    var cls = HarmonyMethod.Merge(classInfo);
    if (methodAttrs.Count > 0) foreach (var l in methodAttrs) groups.Add(HarmonyMethod.Merge(classInfo.Concat(l).ToList()));
    else groups.Add(cls);
    foreach (var h in groups) {
     MethodBase t = null; var mt = h.methodType ?? MethodType.Normal;
     if (h.declaringType != null) t = mt == MethodType.Getter ? AccessTools.PropertyGetter(h.declaringType, h.methodName) : mt == MethodType.Setter ? AccessTools.PropertySetter(h.declaringType, h.methodName)
       : mt == MethodType.Constructor ? AccessTools.Constructor(h.declaringType, h.argumentTypes) : AccessTools.DeclaredMethod(h.declaringType, h.methodName, h.argumentTypes) ?? AccessTools.Method(h.declaringType, h.methodName, h.argumentTypes);
     if (t == null) Console.WriteLine($"NOTARGET {type.FullName} -> {h.declaringType?.FullName}.{h.methodName}"); else targets.Add(t);
    }
   }
   targets = targets.ToList();
   if (targets.Count == 0 || targets.Any(t => t == null)) { Console.WriteLine("EMPTY " + type.FullName); continue; }
   applied++;
   if (forMod != null) foreach (var t in targets.Distinct()) if (t.DeclaringType.Assembly.GetName().Name == "Assembly-CSharp") Console.WriteLine($"GAMETARGET {type.FullName} -> {Name(t)}");
   foreach (var p in patches.Where(p => p.Name == "Transpiler" || p.GetCustomAttributes(false).Any(x => x.GetType().Name == "HarmonyTranspiler"))) {
    int same = 0, changed = 0; string fail = null;
    foreach (var t in targets.Distinct()) {
     try {
      var dm = new System.Reflection.Emit.DynamicMethod("x", typeof(void), Type.EmptyTypes); var il = dm.GetILGenerator();
      List<CodeInstruction> before = PatchProcessor.GetOriginalInstructions(t, out _);
      var copy = before.Select(i => new CodeInstruction(i)).ToList();
      var argsFor = p.GetParameters().Select(q => q.ParameterType == typeof(ILGenerator) ? (object)il : typeof(MethodBase).IsAssignableFrom(q.ParameterType) ? t : (object)copy).ToArray();
      var after = ((IEnumerable<CodeInstruction>)p.Invoke(null, argsFor)).ToList();
      bool equal = after.Count == before.Count && !after.Where((x, i) => x.opcode != before[i].opcode || !Equals(x.operand, before[i].operand) && x.operand is not System.Reflection.Emit.Label).Any();
      if (equal) same++; else changed++;
     } catch (Exception e) { var x = e; while (x.InnerException != null) x = x.InnerException; fail = x.GetType().Name + " " + x.Message.Split('\n')[0]; }
    }
    transpilers++;
    if (same > 0 || fail != null) Console.WriteLine($"TRANSPILER {type.FullName}: unchanged {same}, changed {changed}{(fail != null ? ", failed: " + fail : "")} :: {string.Join(", ", targets.Take(4).Select(Name))}");
   }
   foreach (var p in patches.Where(p => p.Name != "Transpiler")) foreach (var t in targets.Distinct()) {
    var orig = t.GetParameters(); var own2 = p.GetCustomAttributes(false).Length > 0 ? HarmonyMethod.Merge(HarmonyMethodExtensions.GetFromMethod(p)) : null;
    if (own2?.methodName != null && own2.methodName != t.Name && !t.Name.EndsWith("_" + own2.methodName)) continue;
    foreach (var a in p.GetParameters()) {
     var n = a.Name; var at = a.ParameterType.IsByRef ? a.ParameterType.GetElementType() : a.ParameterType; string bad = null;
     Type Plain(Type x) => x.IsByRef ? x.GetElementType() : x;
     bool Fits(Type from) => at.IsAssignableFrom(from) || from.IsAssignableFrom(at) && !from.IsValueType || at == typeof(object);
     if (n is "__state" or "__args" or "__originalMethod" or "__runOriginal" or "__exception") continue;
     if (n == "__instance") { if (t.IsStatic) continue; else if (!Fits(t.DeclaringType)) bad = "instance type " + t.DeclaringType; }
     else if (n == "__result") { var r = t is MethodInfo mi ? mi.ReturnType : typeof(void); if (r == typeof(void)) bad = "target returns void"; else if (!Fits(Plain(r))) bad = "result type " + r; }
     else if (n.StartsWith("___")) { if (AccessTools.Field(t.DeclaringType, n.Substring(3)) == null) bad = "no field " + n.Substring(3); }
     else if (n.StartsWith("__") && int.TryParse(n.Substring(2), out var i)) { if (i >= orig.Length) bad = "no parameter " + i; else if (!Fits(Plain(orig[i].ParameterType))) bad = $"parameter {i} is {orig[i].ParameterType}"; }
     else if (p.GetCustomAttributes(false).Length >= 0) { var o = orig.FirstOrDefault(x => x.Name == n); if (o == null) bad = "no parameter named " + n; else if (!Fits(Plain(o.ParameterType))) bad = $"parameter {n} is {o.ParameterType}"; }
     if (bad != null) Console.WriteLine($"BIND {type.FullName}.{p.Name} on {Name(t)}: {bad}");
    }
   }
  } catch (Exception e) { var x = e; while (x.InnerException != null) x = x.InnerException; Console.WriteLine("ERROR " + type.FullName + ": " + x.GetType().Name + " " + x.Message.Split('\n')[0]); }
 }
}
foreach (var asm in ours) { Type[] types; try { types = asm.GetTypes(); } catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray(); }
 foreach (var type in types) { if (type.ContainsGenericParameters || type.Name.StartsWith("<")) continue;
  foreach (var f in type.GetFields(AccessTools.allDeclared).Where(f => f.IsStatic && f.IsInitOnly && (typeof(MemberInfo).IsAssignableFrom(f.FieldType) || f.FieldType.IsSubclassOf(typeof(Delegate)) && f.FieldType.Name.Contains("Ref")))) {
   try { if (f.GetValue(null) == null) Console.WriteLine($"NULL {type.FullName}.{f.Name}"); } catch (Exception) { } } } }
// Patches put on by hand (a class's Register method, not [HarmonyPatch]): install them for real and print what failed.
{
 var support = ours.FirstOrDefault(a => a.GetName().Name == "RimCoop.Connector.Support");
 var harmony = new Harmony("patchcheck");
 Manual.Active = active;
 harmony.Patch(AccessTools.Method(ours.First(a => a.GetName().Name == "RimCoop").GetType("RimCoop.ModSupport", true), "Active"), prefix: new HarmonyMethod(typeof(Manual), nameof(Manual.ActivePrefix)));
 harmony.Patch(AccessTools.Method(support.GetType("RimCoop.MpApi.MpBridge", true), "SyncMethod"), prefix: new HarmonyMethod(typeof(Manual), nameof(Manual.SyncPrefix)));
 var log = AccessTools.TypeByName("Verse.Log");
 foreach (var name in new[] { "Message", "Warning", "Error" }) harmony.Patch(AccessTools.Method(log, name, new[] { typeof(string) }), prefix: new HarmonyMethod(typeof(Manual), nameof(Manual.LogPrefix)));
 foreach (var name in new[] { "ModWindows", "ModTradingWindows", "ModWaveWindows", "ModMoreActions", "CustomizeWeaponSupport", "IrbmSupport", "SaveOurShipSupport", "SaveOurShipMove", "MeleeAnimationOptions", "CombatExtendedSupport", "CombatExtendedArtillery", "CombatExtendedWindows", "VehicleTargeting", "VehicleWindows", "VehicleControls", "FortifiedSupport", "AncotLandingSupport", "BorgSupport", "AdaptiveStorageSupport", "AllowToolSupport", "AlphaPrefabsSupport", "AncotSupport", "AndromedaSupport", "AriandelSupport", "BlueprintsSupport", "DubsMintMenusSupport", "GearMarkSupport", "GtgTraderSupport", "HostageTakerSupport", "MintMinimapSupport", "NiceInventoryTabSupport", "QuickUnloadSupport", "ReplaceStuffSupport", "RomanceOnTheRimSupport", "SimpleSidearmsSupport", "SmartMedicineSupport", "TheNewsSupport", "TriumphantResearchSupport", "UniversalTradeHubSupport", "VanillaExpandedSupport", "VanillaExpandedWindows", "WorksitesSupport" }) {
  try { AccessTools.Method(support.GetType("RimCoop." + name, true), "Register").Invoke(null, null); }
  catch (Exception e) { var x = e; while (x.InnerException != null) x = x.InnerException; Console.WriteLine("ERROR " + name + ": " + x.GetType().Name + " " + x.Message.Split('\n')[0]); }
 }
 Console.WriteLine($"by hand: {Harmony.GetAllPatchedMethods().Count(m => Harmony.GetPatchInfo(m).Owners.Any(o => o.StartsWith("stickeers.")))} methods patched, {Manual.Synced} commands");
}
Console.WriteLine($"resolved {applied}, for mods not in the list {other}, load failures {loadFail}, transpilers {transpilers}, condition not evaluated {unasked}");
return 0;

static class Manual {
 internal static HashSet<string> Active;
 internal static int Synced;
 internal static bool ActivePrefix(string __0, ref bool __result) { __result = Active.Contains(__0); return false; }
 internal static bool SyncPrefix(MethodBase __0) { if (__0 == null) Console.WriteLine("ERROR SyncMethod: no method"); else Synced++; return false; }
 internal static bool LogPrefix(string __0) { Console.WriteLine("log: " + __0); return false; }
}
