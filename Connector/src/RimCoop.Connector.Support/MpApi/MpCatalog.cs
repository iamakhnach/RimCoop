using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using Verse;

namespace RimCoop.MpApi {
/// <summary>
/// RimCoop's own list of what mods must synchronize, which replaces the lists Multiplayer Compatibility builds in code.
/// The file sync-catalog.txt (an embedded resource) holds one registration per line:
///   M|D|F <TAB> key <TAB> options
/// M is a sync method, D a delegate (lambda with captured variables), F a field; the key is the one the registrations use
/// (type::name(parameter types), or type/field path). Options are name=value pairs split by ';':
///   ctx (SyncContext flags), cn (cancel if any argument is null), cs / cw (cancel without a map / world selection),
///   ho (host only), min (milliseconds between sends), exp (exposed parameters), args (argument types), fields (captured fields),
///   fp (hash of what a lambda does, written by tools/catalogfp after a mod update; see LambdaPrint).
/// Registrations that carry code (transformers, workers, before and after hooks) are not in the file: they are written by hand.
/// How the file was made: running a game with Multiplayer Compatibility and RIMCOOP_DUMP_SYNC set to a path writes
/// every registration made during startup there (<see cref="MpBridge"/>.DumpCatalog); the tool in tools/ trims it.
/// </summary>
internal static partial class MpBridge {
 const string CatalogResource = "sync-catalog.txt";

 static readonly char[] Split = { '\t' };

 static string? Flags(CallRegistration r) {
  var o = new List<string>();
  if (r.Context != 0) o.Add("ctx=" + r.Context);
  if (r.CancelIfAnyArgNull) o.Add("cn=1");
  if (r.CancelIfNoMapSelection) o.Add("cs=1");
  if (r.CancelIfNoWorldSelection) o.Add("cw=1");
  if (r.HostOnly) o.Add("ho=1");
  if (r.MinTimeMs > 0) o.Add("min=" + r.MinTimeMs);
  if (r.Exposed.Count > 0) o.Add("exp=" + string.Join(",", r.Exposed.OrderBy(i => i)));
  return o.Count == 0 ? null : string.Join(";", o);
 }

 static bool HasCode(CallRegistration r) => r.PreInvoke != null || r.PostInvoke != null || r.ArgTransforms.Count > 0 || r.TargetTransform != null;

 /// <summary>Writes every registration a mod made so far to the file named by RIMCOOP_DUMP_SYNC (once per start).</summary>
 internal static void DumpCatalog() {
  string? path = Environment.GetEnvironmentVariable("RIMCOOP_DUMP_SYNC");
  if (string.IsNullOrEmpty(path)) return;
  try {
   var sb = new StringBuilder();
   foreach (var r in methods.Values.Where(r => !r.QuietForOthers).OrderBy(r => r.Key, StringComparer.Ordinal)) {
    var o = Flags(r); var args = r.ArgTypes.Length > 0 && r.ArgTypes.All(t => t != null) ? "args=" + string.Join(",", r.ArgTypes.Select(t => t!.FullName)) : null;
    sb.Append(HasCode(r) ? "#code M\t" : "M\t").Append(r.Key).Append('\t').Append(string.Join(";", new[] { o, args }.Where(x => x != null))).Append('\n');
   }
   foreach (var r in delegates.Values.OrderBy(r => r.Key, StringComparer.Ordinal)) {
    bool code = HasCode(r) || r.FieldTransforms.Count > 0 || r.CancelIfNull.Count + r.CancelUnlessNull.Count + r.RemoveNulls.Count + r.NullAllowed.Count > 0;
    var o = Flags(r); var f = r.Fields != null ? "fields=" + string.Join(",", r.Fields) : null;
    sb.Append(code ? "#code D\t" : "D\t").Append(r.Key).Append('\t').Append(string.Join(";", new[] { o, f }.Where(x => x != null))).Append('\n');
   }
   foreach (var r in fields.Values.OrderBy(r => r.Key, StringComparer.Ordinal))
    sb.Append(r.PreApply != null || r.PostApply != null ? "#code F\t" : "F\t").Append(r.Key).Append('\t').Append(r.CancelIfValueNull ? "cn=1" : "").Append(r.HostOnly ? ";ho=1" : "").Append('\n');
   File.WriteAllText(path!, sb.ToString());
   Log.Message("[RimCoop] Multiplayer API: registrations written to " + path);
  } catch (Exception e) { Log.Warning("[RimCoop] Multiplayer API: could not write the registrations: " + e.Message); }
 }

 static Type? FindType(string fullName) {
  foreach (var a in AppDomain.CurrentDomain.GetAssemblies()) {
   Type? t;
   try { t = a.GetType(fullName, false); } catch { continue; }
   if (t != null) return t;
  }
  return null;
 }

 /// <summary>A key of a method: "Namespace.Type::name(Param.Type,Other)".</summary>
 static MethodInfo? MethodOfKey(string key, out bool typeMissing) {
  typeMissing = false;
  int sep = key.IndexOf("::", StringComparison.Ordinal), open = key.IndexOf('(', sep < 0 ? 0 : sep);
  if (sep < 0 || open < 0) return null;
  var type = FindType(key.Substring(0, sep));
  if (type == null) { typeMissing = true; return null; }
  string name = key.Substring(sep + 2, open - sep - 2);
  string[] ps = key.Substring(open + 1, key.Length - open - 2).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
  const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
  return type.GetMethods(all).FirstOrDefault(m => m.Name == name && m.GetParameters().Select(p => p.ParameterType.FullName).SequenceEqual(ps));
 }

 /// <summary>
 /// The method of a lambda's key, checked against the listed hash (<see cref="LambdaPrint"/>): the one under the name when
 /// it still does the same, else the only lambda of the same outer method and class that does. When neither is found the
 /// named one stays (an update mostly edits the button's body, and a game port may rewrite it) with a warning in the log.
 /// </summary>
 static MethodInfo? LambdaOfKey(string key, string print, MethodInfo? named, out bool moved) {
  moved = false;
  if (named != null && LambdaPrint.Of(named) == print) return named;
  var found = Lambdas(key, print);
  if (found.Count == 1) { moved = found[0] != named; return found[0]; }
  if (named != null) Log.Warning("[RimCoop] Sync catalogue: " + key + " does not do what was listed; check the entry against this version of the mod.");
  return named;
 }

 static List<MethodInfo> Lambdas(string key, string print) {
  var none = new List<MethodInfo>();
  int sep = key.IndexOf("::", StringComparison.Ordinal), open = key.IndexOf('(', sep < 0 ? 0 : sep);
  if (sep < 0 || open < 0) return none;
  string typeName = key.Substring(0, sep), name = LambdaPrint.Stable(key.Substring(sep + 2, open - sep - 2));
  string[] ps = key.Substring(open + 1, key.Length - open - 2).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
  int nested = typeName.IndexOf('+');
  var outer = FindType(nested < 0 ? typeName : typeName.Substring(0, nested));
  if (outer == null) return none;
  const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
  return new[] { outer }.Concat(outer.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
   .Where(t => LambdaPrint.Stable(t.FullName!) == LambdaPrint.Stable(typeName))
   .SelectMany(t => t.GetMethods(all))
   .Where(m => LambdaPrint.Stable(m.Name) == name && m.GetParameters().Select(p => p.ParameterType.FullName).SequenceEqual(ps) && LambdaPrint.Of(m) == print)
   .Take(2).ToList();
 }

 static Dictionary<string, string> Options(string text) =>
  text.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split(new[] { '=' }, 2)).Where(x => x.Length == 2).ToDictionary(x => x[0], x => x[1]);

 static void Apply(CallRegistration r, Dictionary<string, string> o) {
  if (o.TryGetValue("ctx", out var c)) r.Context = int.Parse(c);
  r.CancelIfAnyArgNull = o.ContainsKey("cn"); r.CancelIfNoMapSelection = o.ContainsKey("cs"); r.CancelIfNoWorldSelection = o.ContainsKey("cw"); r.HostOnly = o.ContainsKey("ho");
  if (o.TryGetValue("min", out var m)) r.MinTimeMs = int.Parse(m);
  if (o.TryGetValue("exp", out var e)) foreach (var i in e.Split(',')) r.Exposed.Add(int.Parse(i));
 }

 /// <summary>
 /// Registers the catalogue's methods, delegates and fields of the mods that are running. A type that is not there (the mod is not
 /// installed) is skipped quietly; a method that is missing from a type that is there (the mod was updated) is named once.
 /// </summary>
 internal static int LoadCatalog(Func<Type, bool>? allow = null) {
  EnsureCore();
  var stream = typeof(MpBridge).Assembly.GetManifestResourceStream(CatalogResource);
  if (stream == null) return 0;
  int loaded = 0, missing = 0; var names = new List<string>();
  using (var reader = new StreamReader(stream)) {
   string? line;
   while ((line = reader.ReadLine()) != null) {
    if (line.Length == 0 || line[0] == '#') continue;
    var part = line.Split(Split, 3);
    if (part.Length < 2) continue;
    var o = Options(part.Length > 2 ? part[2] : "");
    try {
     if (part[0] == "F") {
      int slash = part[1].IndexOf('/');
      var root = FindType(part[1].Substring(0, slash));
      if (root == null || allow != null && !allow(root)) continue;
      var reg = RegisterField(root, part[1].Substring(slash + 1), false);
      reg.CancelIfValueNull = o.ContainsKey("cn"); reg.HostOnly = o.ContainsKey("ho");
      loaded++; continue;
     }
     var method = MethodOfKey(part[1], out bool typeMissing);
     if (o.TryGetValue("fp", out var print)) {
      method = LambdaOfKey(part[1], print, method, out bool moved);
      if (moved) Log.Message("[RimCoop] Sync catalogue: " + part[1] + " is now " + method!.DeclaringType!.FullName + "::" + method.Name + ".");
      if (method != null) typeMissing = false;
     }
     if (typeMissing || method != null && allow != null && !allow(method.DeclaringType!)) continue;
     if (method == null) { missing++; if (names.Count < 12) names.Add(part[1]); continue; }
     if (part[0] == "M") {
      var reg = RegisterMethod(method, null);
      reg.QuietForOthers = false;
      Apply(reg, o);
      if (o.TryGetValue("args", out var args)) reg.ArgTypes = args.Split(',').Select(FindType).ToArray();
     } else if (part[0] == "D") {
      var reg = RegisterDelegate(method, o.TryGetValue("fields", out var f) ? f.Split(',') : null);
      Apply(reg, o);
     } else continue;
     loaded++;
    } catch (Exception e) { missing++; if (names.Count < 12) names.Add(part[1] + " (" + e.GetType().Name + ")"); }
   }
  }
  Log.Message("[RimCoop] Sync catalogue: " + loaded + " registrations" + (missing > 0 ? ", " + missing + " not found (the mod changed?): " + string.Join("; ", names) : "") + ".");
  return loaded;
 }
}
}
