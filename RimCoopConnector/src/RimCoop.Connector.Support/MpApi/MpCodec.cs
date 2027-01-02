using RimCoop.Core;
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;

namespace RimCoop.MpApi {
/// <summary>A codec for one family of game types (defs, things, cells...), registered by the game side.</summary>
public interface IMpTypeCodec {
 bool Handles(Type type);
 void Write(BinaryWriter w, object value, Type type);
 object? Read(BinaryReader r, Type type);
}

/// <summary>
/// Serializes the arguments, targets and field values of Multiplayer API sync calls into the bytes a
/// RimCoop command carries, and back on every peer. Built-in: primitives, strings, enums, types,
/// nullables, arrays, lists, sets, dictionaries, ISyncSimple records (all fields), ISynchronizable
/// (through a SyncWorker) and the sync workers mods register. Game objects (defs, things, maps, cells...)
/// come from <see cref="Codecs"/>, which the game side fills. Does not depend on the game.
/// </summary>
public static class MpCodec {
 public static readonly List<IMpTypeCodec> Codecs = new List<IMpTypeCodec>();
 /// <summary>Type by full name (the game side uses GenTypes; tests use Type.GetType).</summary>
 public static Func<string, Type?> TypeByName = name => Type.GetType(name);
 /// <summary>
 /// Makes a Multiplayer API SyncWorker bound to a stream: (SyncWorker type, isWriting, writer, reader).
 /// The type is the one the calling mod was compiled against (several copies of the API may be loaded).
 /// </summary>
 public static Func<Type, bool, BinaryWriter?, BinaryReader?, object>? WorkerFactory;

 sealed class Worker { public Type Type = null!; public Delegate Bind = null!; public bool Implicit, Construct; }
 static readonly List<Worker> workers = new List<Worker>();

 /// <summary>A sync worker a mod registered: <paramref name="bind"/> is a SyncWorkerDelegate&lt;T&gt;.</summary>
 public static void RegisterWorker(Type type, Delegate bind, bool isImplicit, bool construct) {
  workers.RemoveAll(w => w.Type == type);
  workers.Add(new Worker { Type = type, Bind = bind, Implicit = isImplicit, Construct = construct });
 }

 static Worker? WorkerFor(Type type) =>
  workers.FirstOrDefault(w => w.Type == type) ?? workers.FirstOrDefault(w => w.Implicit && w.Type.IsAssignableFrom(type));

 /// <summary>The type implements a Multiplayer API interface of any loaded copy of the API.</summary>
 static bool Implements(Type t, string name) => t.GetInterfaces().Any(i => i.FullName == "Multiplayer.API." + name);

 /// <summary>A compiler-generated closure (captured variables of a lambda): sent field by field.</summary>
 public static bool IsClosure(Type t) => t.IsClass && t.Name.StartsWith("<>c__DisplayClass", StringComparison.Ordinal);

 public static string TypeName(Type t) => t.FullName ?? t.Name;

 // ---- entry points ----

 [ThreadStatic] static int depth;
 const int MaxDepth = 24;

 public static void Write(BinaryWriter w, object? value, Type declared, bool expose = false) {
  if (++depth > MaxDepth) { depth = 0; throw new NotSupportedException("RimCoop cannot synchronize a value nested this deep (a cycle?): " + declared.FullName); }
  try { WriteInner(w, value, declared, expose); } finally { if (depth > 0) depth--; }
 }

 static void WriteInner(BinaryWriter w, object? value, Type declared, bool expose) {
  if (!declared.IsValueType || Nullable.GetUnderlyingType(declared) != null) {
   w.Write(value != null);
   if (value == null) return;
  }
  var actual = value!.GetType();
  if (Nullable.GetUnderlyingType(declared) is Type underlying) declared = underlying;
  // Polymorphic slots carry the concrete type, unless a codec or worker handles the declared type as a whole.
  if (!declared.IsValueType && !declared.IsSealed && !HandlesWhole(declared)) {
   bool other = actual != declared;
   w.Write(other);
   if (other) { w.Write(TypeName(actual)); declared = actual; }
  }
  WriteValue(w, value, declared, expose);
 }

 public static object? Read(BinaryReader r, Type declared, bool expose = false) {
  if (++depth > MaxDepth) { depth = 0; throw new InvalidDataException("Synchronized value nested too deep"); }
  try { return ReadInner(r, declared, expose); } finally { if (depth > 0) depth--; }
 }

 static object? ReadInner(BinaryReader r, Type declared, bool expose) {
  if (!declared.IsValueType || Nullable.GetUnderlyingType(declared) != null) {
   if (!r.ReadBoolean()) return null;
  }
  if (Nullable.GetUnderlyingType(declared) is Type underlying) declared = underlying;
  if (!declared.IsValueType && !declared.IsSealed && !HandlesWhole(declared) && r.ReadBoolean()) {
   string name = r.ReadString();
   var actual = TypeByName(name) ?? throw new InvalidDataException("Unknown type " + name);
   if (!declared.IsAssignableFrom(actual)) throw new InvalidDataException(name + " is not a " + declared);
   if (!CommandTypes.MayBeNamed(actual)) throw new InvalidDataException(name + " cannot be sent in a command");
   declared = actual;
  }
  return ReadValue(r, declared, expose);
 }

 /// <summary>Codecs and implicit workers take a base type as a whole (a Thing slot gets any Thing by its ID).</summary>
 static bool HandlesWhole(Type declared) =>
  declared == typeof(object) ? false : Codecs.Any(c => c.Handles(declared)) || workers.Any(w => w.Type == declared || w.Implicit && w.Type.IsAssignableFrom(declared))
  || declared == typeof(Type);

 // ---- values ----

 static void WriteValue(BinaryWriter w, object value, Type t, bool expose) {
  if (typeof(Delegate).IsAssignableFrom(t)) throw new NotSupportedException("RimCoop cannot synchronize a delegate (" + t.FullName + ")");
  if (WorkerFor(t) is Worker worker) { CallWorker(worker, true, w, null, ref value); return; }
  if (Implements(t, "ISynchronizable")) { CallSynchronizable(value, true, w, null); return; }
  if (Primitive(w, null, t, ref value)) return;
  if (t == typeof(Type) || typeof(Type).IsAssignableFrom(t)) { w.Write(TypeName((Type)value)); return; }
  if (t.IsEnum) { w.Write(Convert.ToInt64(value)); return; }
  foreach (var codec in Codecs) if (codec.Handles(t)) { codec.Write(w, value, t); return; }
  if (t.IsArray) {
   var array = (Array)value; var e = t.GetElementType()!;
   w.Write(array.Length); foreach (var item in array) Write(w, item, e, expose); return;
  }
  if (Generic(t, typeof(List<>)) is Type le) { var list = (IList)value; w.Write(list.Count); foreach (var item in list) Write(w, item, le, expose); return; }
  if (Generic(t, typeof(HashSet<>)) is Type se) { var items = ((IEnumerable)value).Cast<object>().ToList(); w.Write(items.Count); foreach (var item in items) Write(w, item, se, expose); return; }
  if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Dictionary<,>)) {
   var kv = t.GetGenericArguments(); var dict = (IDictionary)value; w.Write(dict.Count);
   foreach (DictionaryEntry e in dict) { Write(w, e.Key, kv[0], expose); Write(w, e.Value, kv[1], expose); }
   return;
  }
  if (Implements(t, "ISyncSimple") || IsClosure(t) || IsPlainStruct(t)) { foreach (var f in Fields(t)) Write(w, f.GetValue(value), f.FieldType, expose); return; }
  throw new NotSupportedException("RimCoop cannot synchronize a value of type " + t.FullName);
 }

 static object? ReadValue(BinaryReader r, Type t, bool expose) {
  if (WorkerFor(t) is Worker worker) { object? value = worker.Construct ? Construct(t) : null; CallWorker(worker, false, null, r, ref value!); return value; }
  if (Implements(t, "ISynchronizable")) { var o = Construct(t); CallSynchronizable(o, false, null, r); return o; }
  object? v = null;
  if (Primitive(null, r, t, ref v!)) return v;
  if (t == typeof(Type) || typeof(Type).IsAssignableFrom(t)) return NamedType(r.ReadString());
  if (t.IsEnum) return Enum.ToObject(t, r.ReadInt64());
  foreach (var codec in Codecs) if (codec.Handles(t)) return codec.Read(r, t);
  if (t.IsArray) {
   int n = Count(r); var e = t.GetElementType()!; var array = Array.CreateInstance(e, n);
   for (int i = 0; i < n; i++) array.SetValue(Read(r, e, expose), i);
   return array;
  }
  if (Generic(t, typeof(List<>)) is Type le) { int n = Count(r); var list = (IList)Activator.CreateInstance(t)!; for (int i = 0; i < n; i++) list.Add(Read(r, le, expose)); return list; }
  if (Generic(t, typeof(HashSet<>)) is Type se) { int n = Count(r); var set = Activator.CreateInstance(t)!; var add = t.GetMethod("Add")!; for (int i = 0; i < n; i++) add.Invoke(set, new[] { Read(r, se, expose) }); return set; }
  if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Dictionary<,>)) {
   var kv = t.GetGenericArguments(); int n = Count(r); var dict = (IDictionary)Activator.CreateInstance(t)!;
   for (int i = 0; i < n; i++) { var k = Read(r, kv[0], expose)!; dict[k] = Read(r, kv[1], expose); }
   return dict;
  }
  if (Implements(t, "ISyncSimple") || IsClosure(t) || IsPlainStruct(t)) {
   var o = Construct(t);
   foreach (var f in Fields(t)) f.SetValue(o, Read(r, f.FieldType, expose));
   return o;
  }
  throw new NotSupportedException("RimCoop cannot synchronize a value of type " + t.FullName);
 }

 /// <summary>A type sent as a value comes from another player, like the type of an argument.</summary>
 static Type NamedType(string name) {
  var type = TypeByName(name) ?? throw new InvalidDataException("Unknown type " + name);
  return CommandTypes.MayBeNamed(type) ? type : throw new InvalidDataException(name + " cannot be sent in a command");
 }

 static int Count(BinaryReader r) { int n = r.ReadInt32(); if (n < 0 || n > 1_000_000) throw new InvalidDataException("Invalid collection size"); return n; }

 static Type? Generic(Type t, Type def) => t.IsGenericType && t.GetGenericTypeDefinition() == def ? t.GetGenericArguments()[0] : null;

 /// <summary>A struct of this file's own kind (no codec, only fields): sent field by field.</summary>
 static bool IsPlainStruct(Type t) => t.IsValueType && !t.IsPrimitive && !t.IsEnum;

 internal static IEnumerable<FieldInfo> Fields(Type t) {
  for (var x = t; x != null && x != typeof(object) && x != typeof(ValueType); x = x.BaseType)
   foreach (var f in x.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).OrderBy(f => f.MetadataToken))
    if (!f.IsLiteral && !f.Name.Contains("EqualityContract")) yield return f;
 }

 internal static object Construct(Type t) {
  try { if (t.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null) != null) return Activator.CreateInstance(t, true)!; } catch { }
  return FormatterServices.GetUninitializedObject(t);
 }

 /// <summary>Reads or writes a primitive or string; false when <paramref name="t"/> is not one.</summary>
 internal static bool Primitive(BinaryWriter? w, BinaryReader? r, Type t, ref object value) {
  bool writing = w != null;
  if (t.IsEnum) return false;
  switch (Type.GetTypeCode(t)) {
   case TypeCode.Boolean: if (writing) w!.Write((bool)value); else value = r!.ReadBoolean(); return true;
   case TypeCode.Byte: if (writing) w!.Write((byte)value); else value = r!.ReadByte(); return true;
   case TypeCode.SByte: if (writing) w!.Write((sbyte)value); else value = r!.ReadSByte(); return true;
   case TypeCode.Int16: if (writing) w!.Write((short)value); else value = r!.ReadInt16(); return true;
   case TypeCode.UInt16: if (writing) w!.Write((ushort)value); else value = r!.ReadUInt16(); return true;
   case TypeCode.Int32: if (writing) w!.Write((int)value); else value = r!.ReadInt32(); return true;
   case TypeCode.UInt32: if (writing) w!.Write((uint)value); else value = r!.ReadUInt32(); return true;
   case TypeCode.Int64: if (writing) w!.Write((long)value); else value = r!.ReadInt64(); return true;
   case TypeCode.UInt64: if (writing) w!.Write((ulong)value); else value = r!.ReadUInt64(); return true;
   case TypeCode.Single: if (writing) w!.Write((float)value); else value = r!.ReadSingle(); return true;
   case TypeCode.Double: if (writing) w!.Write((double)value); else value = r!.ReadDouble(); return true;
   case TypeCode.Char: if (writing) w!.Write((char)value); else value = r!.ReadChar(); return true;
   case TypeCode.String: if (writing) w!.Write((string)value); else value = r!.ReadString(); return true;
   default: return false;
  }
 }

 // ---- Multiplayer API workers ----

 /// <summary>Invokes a mod's SyncWorkerDelegate&lt;T&gt;(SyncWorker sync, ref T obj).</summary>
 static void CallWorker(Worker worker, bool writing, BinaryWriter? w, BinaryReader? r, ref object value) {
  var workerType = worker.Bind.Method.GetParameters()[0].ParameterType;
  var sw = WorkerFactory?.Invoke(workerType, writing, w, r) ?? throw new InvalidOperationException("Multiplayer API is not active");
  var args = new object?[] { sw, value };
  try { worker.Bind.DynamicInvoke(args); } catch (TargetInvocationException e) { throw e.InnerException ?? e; }
  value = args[1]!;
 }

 internal static void CallSynchronizable(object value, bool writing, BinaryWriter? w, BinaryReader? r) {
  var sync = value.GetType().GetInterfaces().First(i => i.FullName == "Multiplayer.API.ISynchronizable").GetMethod("Sync")!;
  var sw = WorkerFactory?.Invoke(sync.GetParameters()[0].ParameterType, writing, w, r) ?? throw new InvalidOperationException("Multiplayer API is not active");
  try { sync.Invoke(value, new[] { sw }); } catch (TargetInvocationException e) { throw e.InnerException ?? e; }
 }

 /// <summary>
 /// The calls a SyncWorker proxy receives (Bind of every kind), against a stream: the same order of
 /// Bind calls on the writing and the reading peer gives the same values.
 /// </summary>
 public static object? WorkerCall(ProxyCall call, BinaryWriter? w, BinaryReader? r) {
  bool writing = w != null;
  var ps = call.Method.GetParameters();
  switch (call.Name) {
   case "Bind" when call.GenericArguments.Length == 1: {
    var t = call.GenericArguments[0];
    bool expose = ps.Length == 2 && call.Args[1] is object syncType && syncType.GetType().GetField("expose")?.GetValue(syncType) is true;
    if (writing) Write(w!, call.Args[0], t, expose); else call.Args[0] = Read(r!, t, expose);
    return null;
   }
   case "Bind" when ps.Length == 2 && ps[1].ParameterType == typeof(string): {
    // Bind(object obj, string name): a field or property of obj, by name.
    var obj = call.Args[0]!; string name = (string)call.Args[1]!;
    var f = obj.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
    var p = f == null ? obj.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic) : null;
    var type = f?.FieldType ?? p?.PropertyType ?? throw new MissingMemberException(obj.GetType().FullName, name);
    if (writing) Write(w!, f != null ? f.GetValue(obj) : p!.GetValue(obj), type);
    else { var v = Read(r!, type); if (f != null) f.SetValue(obj, v); else p!.SetValue(obj, v); }
    return null;
   }
   case "Bind" when ps.Length == 1 && ps[0].ParameterType.IsByRef: {
    var t = ps[0].ParameterType.GetElementType()!;
    object v = call.Args[0]!;
    if (!Primitive(w, r, t, ref v)) throw new NotSupportedException("Bind(ref " + t + ")");
    if (!writing) call.Args[0] = v;
    return null;
   }
   case "BindType": {
    if (writing) w!.Write(TypeName((Type)call.Args[0]!));
    else call.Args[0] = NamedType(r!.ReadString());
    return null;
   }
   default: throw new NotSupportedException("SyncWorker." + call.Name);
  }
 }

 // ---- whole payloads ----

 public static byte[] Pack(Action<BinaryWriter> body) {
  using var ms = new MemoryStream();
  using (var w = new BinaryWriter(ms)) body(w);
  return ms.ToArray();
 }

 public static T Unpack<T>(byte[] bytes, Func<BinaryReader, T> body) {
  using var r = new BinaryReader(new MemoryStream(bytes));
  var result = body(r);
  if (r.BaseStream.Position != r.BaseStream.Length) throw new InvalidDataException("Trailing bytes in a synchronized call");
  return result;
 }
}
}
