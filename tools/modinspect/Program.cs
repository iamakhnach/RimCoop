// modinspect: read other mods' (and the game's) assemblies without loading them.
//
//   dotnet run --project tools/modinspect -- types   <dll>                      every type with its base type and methods
//   dotnet run --project tools/modinspect -- il      <dll> <typeFilter> <method> IL of a method ("*" = all methods of matching types)
//   dotnet run --project tools/modinspect -- fields  <dll> <typeFilter>          fields with their types (static marked)
//   dotnet run --project tools/modinspect -- attrs   <dll>                      Harmony and MpCompat attributes (patch targets)
//   dotnet run --project tools/modinspect -- asm     <dll>...                   assembly name, version and references
//   dotnet run --project tools/modinspect -- statics <dll>...                   static fields written outside static constructors,
//                                                                               UI and settings code (state that may survive
//                                                                               loading a save and differ between players)
// typeFilter is a substring of the full type name ("" = all types).
using System.Collections.Immutable;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;

if (args.Length < 2) { Console.Error.WriteLine("usage: types|il|fields|attrs|statics <dll> ..."); return 1; }
switch (args[0]) {
 case "statics": foreach (var dll in args.Skip(1)) Inspector.Statics(dll); return 0;
 case "asm": foreach (var dll in args.Skip(1)) Inspector.Assembly(dll); return 0;
}
var ins = new Inspector(args[1]);
switch (args[0]) {
 case "types": ins.Types(args.Length > 2 ? args[2] : ""); break;
 case "il": ins.Il(args.Length > 2 ? args[2] : "", args.Length > 3 ? args[3] : "*"); break;
 case "fields": ins.Fields(args.Length > 2 ? args[2] : ""); break;
 case "attrs": ins.Attrs(); break;
 default: Console.Error.WriteLine("unknown command " + args[0]); return 1;
}
return 0;

sealed class Inspector {
 readonly PEReader pe;
 readonly MetadataReader md;
 static readonly Dictionary<short, OpCode> One = new(), Two = new();

 static Inspector() {
  foreach (var f in typeof(OpCodes).GetFields()) {
   var o = (OpCode)f.GetValue(null)!;
   if (o.Size == 1) One[o.Value] = o; else Two[(short)(o.Value & 0xff)] = o;
  }
 }

 internal Inspector(string path) { pe = new PEReader(File.OpenRead(path)); md = pe.GetMetadataReader(); }

 internal string TypeName(EntityHandle h) {
  switch (h.Kind) {
   case HandleKind.TypeDefinition: {
    var t = md.GetTypeDefinition((TypeDefinitionHandle)h);
    var d = t.GetDeclaringType();
    return d.IsNil ? md.GetString(t.Namespace) + "." + md.GetString(t.Name) : TypeName(d) + "/" + md.GetString(t.Name);
   }
   case HandleKind.TypeReference: { var t = md.GetTypeReference((TypeReferenceHandle)h); return md.GetString(t.Namespace) + "." + md.GetString(t.Name); }
   case HandleKind.TypeSpecification: return md.GetTypeSpecification((TypeSpecificationHandle)h).DecodeSignature(new Sig(md), null);
   default: return h.Kind.ToString();
  }
 }

 string Token(int tok) {
  var h = MetadataTokens.EntityHandle(tok);
  try {
   switch (h.Kind) {
    case HandleKind.MethodDefinition: { var m = md.GetMethodDefinition((MethodDefinitionHandle)h); return TypeName(m.GetDeclaringType()) + "::" + md.GetString(m.Name); }
    case HandleKind.MemberReference: { var m = md.GetMemberReference((MemberReferenceHandle)h); return TypeName(m.Parent) + "::" + md.GetString(m.Name); }
    case HandleKind.FieldDefinition: { var f = md.GetFieldDefinition((FieldDefinitionHandle)h); return TypeName(f.GetDeclaringType()) + "::" + md.GetString(f.Name); }
    case HandleKind.MethodSpecification: { var s = md.GetMethodSpecification((MethodSpecificationHandle)h); return Token(MetadataTokens.GetToken(s.Method)) + "<>"; }
    default: return TypeName(h);
   }
  } catch { return "tok" + tok.ToString("x"); }
 }

 string Signature(MethodDefinition m) {
  var sig = m.DecodeSignature(new Sig(md), null);
  bool isStatic = (m.Attributes & System.Reflection.MethodAttributes.Static) != 0;
  return "(" + string.Join(", ", sig.ParameterTypes) + ") : " + sig.ReturnType + (isStatic ? " static" : "");
 }

 internal void Types(string filter) {
  foreach (var th in md.TypeDefinitions) {
   var t = md.GetTypeDefinition(th); var name = TypeName(th);
   if (!name.Contains(filter)) continue;
   Console.WriteLine("TYPE " + name + " : " + (t.BaseType.IsNil ? "" : TypeName(t.BaseType)));
   foreach (var mh in t.GetMethods()) Console.WriteLine("   " + md.GetString(md.GetMethodDefinition(mh).Name));
  }
 }

 internal void Fields(string filter) {
  foreach (var th in md.TypeDefinitions) {
   var t = md.GetTypeDefinition(th); var name = TypeName(th);
   if (!name.Contains(filter)) continue;
   foreach (var fh in t.GetFields()) {
    var f = md.GetFieldDefinition(fh);
    Console.WriteLine(name + "::" + md.GetString(f.Name) + " : " + f.DecodeSignature(new Sig(md), null) + ((f.Attributes & System.Reflection.FieldAttributes.Static) != 0 ? " static" : ""));
   }
  }
 }

 internal void Il(string typeFilter, string method) {
  foreach (var th in md.TypeDefinitions) {
   var t = md.GetTypeDefinition(th); var tn = TypeName(th);
   if (!tn.Contains(typeFilter)) continue;
   foreach (var mh in t.GetMethods()) {
    var m = md.GetMethodDefinition(mh); var mn = md.GetString(m.Name);
    if (method != "*" && mn != method) continue;
    Console.WriteLine("== " + tn + "::" + mn + Signature(m));
    if (m.RelativeVirtualAddress == 0) continue;
    foreach (var line in Instructions(m)) Console.WriteLine("  " + line);
   }
  }
 }

 IEnumerable<string> Instructions(MethodDefinition m) {
  var il = pe.GetMethodBody(m.RelativeVirtualAddress).GetILBytes();
  int i = 0;
  while (i < il.Length) {
   int at = i; OpCode op;
   if (il[i] == 0xfe) { op = Two[il[i + 1]]; i += 2; } else { op = One[il[i]]; i++; }
   string arg = "";
   switch (op.OperandType) {
    case OperandType.InlineNone: break;
    case OperandType.ShortInlineBrTarget: arg = "->" + (i + 1 + (sbyte)il[i]).ToString("x4"); i += 1; break;
    case OperandType.ShortInlineI: case OperandType.ShortInlineVar: arg = il[i].ToString(); i += 1; break;
    case OperandType.InlineVar: arg = BitConverter.ToInt16(il, i).ToString(); i += 2; break;
    case OperandType.InlineBrTarget: arg = "->" + (i + 4 + BitConverter.ToInt32(il, i)).ToString("x4"); i += 4; break;
    case OperandType.InlineI: arg = BitConverter.ToInt32(il, i).ToString(); i += 4; break;
    case OperandType.ShortInlineR: arg = BitConverter.ToSingle(il, i).ToString("R"); i += 4; break;
    case OperandType.InlineR: arg = BitConverter.ToDouble(il, i).ToString("R"); i += 8; break;
    case OperandType.InlineI8: arg = BitConverter.ToInt64(il, i).ToString(); i += 8; break;
    case OperandType.InlineString: arg = "\"" + md.GetUserString(MetadataTokens.UserStringHandle(BitConverter.ToInt32(il, i) & 0xffffff)) + "\""; i += 4; break;
    case OperandType.InlineSwitch: { int n = BitConverter.ToInt32(il, i); i += 4 + 4 * n; break; }
    default: arg = Token(BitConverter.ToInt32(il, i)); i += 4; break;
   }
   yield return at.ToString("x4") + " " + op.Name + " " + arg;
  }
 }

 internal void Attrs() {
  var p = new AttrTypes();
  void Show(string who, CustomAttributeHandleCollection cas) {
   foreach (var h in cas) {
    var ca = md.GetCustomAttribute(h);
    string an = "";
    if (ca.Constructor.Kind == HandleKind.MemberReference) { var mr = md.GetMemberReference((MemberReferenceHandle)ca.Constructor); if (mr.Parent.Kind == HandleKind.TypeReference) an = md.GetString(md.GetTypeReference((TypeReferenceHandle)mr.Parent).Name); }
    else if (ca.Constructor.Kind == HandleKind.MethodDefinition) { var d = md.GetMethodDefinition((MethodDefinitionHandle)ca.Constructor); an = md.GetString(md.GetTypeDefinition(d.GetDeclaringType()).Name); }
    if (!an.StartsWith("Harmony") && !an.StartsWith("MpCompat")) continue;
    try {
     var v = ca.DecodeValue(p);
     Console.WriteLine(who + " [" + an + "(" + string.Join(", ", v.FixedArguments.Select(a => a.Value is ImmutableArray<CustomAttributeTypedArgument<string>> arr ? "{" + string.Join(",", arr.Select(x => x.Value)) + "}" : a.Value)) + ")]");
    } catch (Exception e) { Console.WriteLine(who + " [" + an + " ?" + e.Message + "]"); }
   }
  }
  foreach (var th in md.TypeDefinitions) {
   var t = md.GetTypeDefinition(th); var tn = TypeName(th);
   Show(tn, t.GetCustomAttributes());
   foreach (var fh in t.GetFields()) { var f = md.GetFieldDefinition(fh); Show(tn + "." + md.GetString(f.Name), f.GetCustomAttributes()); }
   foreach (var mh in t.GetMethods()) { var m = md.GetMethodDefinition(mh); Show(tn + "::" + md.GetString(m.Name), m.GetCustomAttributes()); }
  }
 }

 /// <summary>"path | name version | references".</summary>
 internal static void Assembly(string path) {
  try {
   var ins = new Inspector(path);
   var a = ins.md.GetAssemblyDefinition();
   var refs = ins.md.AssemblyReferences.Select(h => ins.md.GetAssemblyReference(h)).Select(r => ins.md.GetString(r.Name) + " " + r.Version);
   Console.WriteLine(path + " | " + ins.md.GetString(a.Name) + " " + a.Version + " | " + string.Join(", ", refs));
  } catch (Exception e) { Console.WriteLine(path + " | " + e.Message); }
 }

 static readonly Regex UiMethod = new("Settings|DoWindowContents|OnGUI|Draw|Window|Dialog|ExposeData|Debug|Log|Texture|Graphic|Render|Print|Gizmo|Tooltip|Label|Tab", RegexOptions.Compiled);
 static readonly Regex UiField = new("Settings|settings|Instance|instance|Harmony|harmony|[Tt]ex|Icon|Mat(erial)?$|Color|Style|<>9", RegexOptions.Compiled);

 /// <summary>Static fields written by ordinary methods: each line "dll | Type::field (written in Method)".</summary>
 internal static void Statics(string path) {
  Inspector ins;
  try { ins = new Inspector(path); if (!ins.pe.HasMetadata) return; } catch { return; }
  var hits = new SortedSet<string>();
  foreach (var th in ins.md.TypeDefinitions) {
   var t = ins.md.GetTypeDefinition(th); var tn = ins.TypeName(th);
   foreach (var mh in t.GetMethods()) {
    var m = ins.md.GetMethodDefinition(mh); var mn = ins.md.GetString(m.Name);
    if (m.RelativeVirtualAddress == 0 || mn == ".cctor" || mn == ".ctor" || UiMethod.IsMatch(tn + "::" + mn)) continue;
    foreach (var line in ins.Instructions(m)) {
     var match = Regex.Match(line, @"stsfld (\S+)::(\S+)");
     if (!match.Success || match.Groups[2].Value.Contains("k__BackingField") || UiField.IsMatch(match.Groups[1].Value + "::" + match.Groups[2].Value)) continue;
     hits.Add(match.Groups[1].Value + "::" + match.Groups[2].Value + "  (in " + mn + ")");
    }
   }
  }
  if (hits.Count == 0) return;
  Console.WriteLine(Path.GetFileName(path) + " | " + hits.Count);
  foreach (var h in hits.Take(12)) Console.WriteLine("    " + h);
 }
}

sealed class Sig : ISignatureTypeProvider<string, object> {
 readonly MetadataReader md;
 internal Sig(MetadataReader m) { md = m; }
 public string GetArrayType(string e, ArrayShape s) => e + "[,]";
 public string GetByReferenceType(string e) => "ref " + e;
 public string GetFunctionPointerType(MethodSignature<string> s) => "fnptr";
 public string GetGenericInstantiation(string g, ImmutableArray<string> a) => g + "<" + string.Join(",", a) + ">";
 public string GetGenericMethodParameter(object c, int i) => "!!" + i;
 public string GetGenericTypeParameter(object c, int i) => "!" + i;
 public string GetModifiedType(string m, string u, bool r) => u;
 public string GetPinnedType(string e) => e;
 public string GetPointerType(string e) => e + "*";
 public string GetPrimitiveType(PrimitiveTypeCode t) => t.ToString();
 public string GetSZArrayType(string e) => e + "[]";
 public string GetTypeFromDefinition(MetadataReader r, TypeDefinitionHandle h, byte k) { var t = r.GetTypeDefinition(h); return r.GetString(t.Namespace) + "." + r.GetString(t.Name); }
 public string GetTypeFromReference(MetadataReader r, TypeReferenceHandle h, byte k) { var t = r.GetTypeReference(h); return r.GetString(t.Namespace) + "." + r.GetString(t.Name); }
 public string GetTypeFromSpecification(MetadataReader r, object c, TypeSpecificationHandle h, byte k) => r.GetTypeSpecification(h).DecodeSignature(this, c);
}

sealed class AttrTypes : ICustomAttributeTypeProvider<string> {
 public string GetPrimitiveType(PrimitiveTypeCode t) => t.ToString();
 public string GetSystemType() => "Type";
 public string GetSZArrayType(string e) => e + "[]";
 public string GetTypeFromDefinition(MetadataReader r, TypeDefinitionHandle h, byte k) => r.GetString(r.GetTypeDefinition(h).Name);
 public string GetTypeFromReference(MetadataReader r, TypeReferenceHandle h, byte k) => r.GetString(r.GetTypeReference(h).Name);
 public string GetTypeFromSerializedName(string n) => n.Split(',')[0];
 public PrimitiveTypeCode GetUnderlyingEnumType(string t) => PrimitiveTypeCode.Int32;
 public bool IsSystemType(string t) => t == "Type";
}
