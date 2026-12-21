// Checks the lambdas listed in sync-catalog.txt against the mods' assemblies as they are now: a lambda is listed by a
// name with a compiler number, and an update of the mod can give that number to another button. Each entry carries a
// hash of what the lambda does (fp=, see LambdaPrint). Without --write it only reports; with it, it records the hashes
// of what the names point at today, so run that only for entries that were checked.
// usage: dotnet run --project tools/catalogfp -- [--write] <sync-catalog.txt> <RimWorld dll dir> <mod dll>...
using System.Reflection;
using System.Runtime.Loader;
using Mono.Cecil;
using RimCoop.MpApi;

bool write = args[0] == "--write";
if (write) args = args.Skip(1).ToArray();
string catalog = args[0], game = Path.GetFullPath(args[1]);
var temp = Directory.CreateTempSubdirectory("catalogfp").FullName;

// Mods refer to Unity's libraries; a game without them ships stubs. Point the copies the tool loads at the stubs.
string Copy(string dll) {
 dll = Path.GetFullPath(dll);
 if (File.Exists(Path.Combine(game, "UnityEngine.CoreModule.dll")) || !File.Exists(Path.Combine(game, "UnityStubs.dll"))) return dll;
 // Writing needs the referenced libraries (the size of an enum in an attribute): the game's and the other mods'.
 var resolver = new DefaultAssemblyResolver();
 resolver.AddSearchDirectory(game);
 foreach (var folder in args.Skip(2).Select(d => Path.GetDirectoryName(Path.GetFullPath(d))!).Distinct()) resolver.AddSearchDirectory(folder);
 resolver.ResolveFailure += (_, name) => name.Name.StartsWith("UnityEngine", StringComparison.Ordinal) ? resolver.Resolve(new AssemblyNameReference("UnityStubs", new Version(0, 0, 0, 0))) : null;
 using var module = ModuleDefinition.ReadModule(dll, new ReaderParameters { AssemblyResolver = resolver });
 var unity = module.AssemblyReferences.Where(r => r.Name.StartsWith("UnityEngine", StringComparison.Ordinal)).ToList();
 if (unity.Count == 0) return dll;
 foreach (var reference in unity) reference.Name = "UnityStubs";
 var copy = Path.Combine(temp, Guid.NewGuid().ToString("N"), Path.GetFileName(dll));
 Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
 try { module.Write(copy); return copy; }
 catch (Exception e) { Console.Error.WriteLine("not rewritten: " + dll + " (" + e.GetType().Name + ")"); return dll; }
}

var dlls = args.Skip(2).Select(Copy).ToList();
// The framework comes from this runtime; from the game folder only the game and Unity.
var byName = dlls.Concat(Directory.GetFiles(game, "*.dll").Where(p => !Path.GetFileName(p).StartsWith("System") && Path.GetFileName(p) is not ("mscorlib.dll" or "netstandard.dll")))
 .GroupBy(p => Path.GetFileNameWithoutExtension(p)!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
AssemblyLoadContext.Default.Resolving += (context, name) =>
 name.Name is "netstandard" or "mscorlib" || name.Name!.StartsWith("System") ? Assembly.Load(name.Name!)
 : byName.TryGetValue(name.Name, out var p) ? context.LoadFromAssemblyPath(p) : null;
var assemblies = new List<Assembly>();
foreach (var dll in dlls) {
 try { assemblies.Add(AssemblyLoadContext.Default.LoadFromAssemblyPath(dll)); }
 catch (Exception e) { Console.Error.WriteLine("not loaded: " + dll + " (" + e.GetType().Name + ")"); }
}

var lines = File.ReadAllLines(catalog);
int same = 0, differ = 0, absent = 0;
for (int n = 0; n < lines.Length; n++) {
 var part = lines[n].Split('\t');
 if (lines[n].StartsWith('#') || part.Length < 2 || part[0] == "F") continue;
 int sep = part[1].IndexOf("::"), open = part[1].IndexOf('(', Math.Max(sep, 0));
 if (sep < 0 || open < 0) continue;
 string typeName = part[1][..sep], name = part[1][(sep + 2)..open];
 if (!name.Contains('<')) continue;
 var ps = part[1][(open + 1)..^1].Split(',', StringSplitOptions.RemoveEmptyEntries);
 var options = (part.Length > 2 ? part[2] : "").Split(';', StringSplitOptions.RemoveEmptyEntries).ToList();
 var listed = options.FirstOrDefault(o => o.StartsWith("fp="))?[3..];
 string? print = null;
 try {
  var method = assemblies.Select(a => a.GetType(typeName, false)).FirstOrDefault(t => t != null)
   ?.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
   .FirstOrDefault(m => m.Name == name && m.GetParameters().Select(p => p.ParameterType.FullName).SequenceEqual(ps));
  if (method != null) print = LambdaPrint.Of(method);
 } catch (Exception e) { Console.Error.WriteLine(part[1] + ": " + e.GetType().Name); }
 if (print == null) { absent++; Console.WriteLine("not found: " + part[1]); continue; }
 if (listed == print) { same++; continue; }
 differ++;
 if (!write) { Console.WriteLine((listed == null ? "no hash: " : "changed: ") + part[1]); continue; }
 options.RemoveAll(o => o.StartsWith("fp="));
 options.Add("fp=" + print);
 lines[n] = part[0] + "\t" + part[1] + "\t" + string.Join(";", options);
}
if (write) File.WriteAllText(catalog, string.Join("\n", lines) + "\n");
Console.WriteLine($"{same} as listed, {differ} " + (write ? "recorded" : "differ") + $", {absent} not found");
