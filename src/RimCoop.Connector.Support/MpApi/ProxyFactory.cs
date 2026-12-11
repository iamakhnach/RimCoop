using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;

namespace RimCoop.MpApi {
/// <summary>One call on a generated proxy: the interface (or abstract) method, its generic arguments and its arguments.</summary>
public sealed class ProxyCall {
 public object Self = null!;
 public MethodInfo Method = null!;
 public Type[] GenericArguments = Type.EmptyTypes;
 /// <summary>Boxed arguments; a handler may replace an element to write back a ref/out parameter.</summary>
 public object?[] Args = Array.Empty<object?>();
 public string Name => Method.Name;
}

public delegate object? ProxyHandler(ProxyCall call);

/// <summary>
/// Generates, at run time, classes that implement an interface or extend an abstract class and send
/// every call to a <see cref="ProxyHandler"/>. RimCoop uses it for the Multiplayer API: the interface
/// types come from whichever copy of 0MultiplayerAPI.dll the game loaded, so they cannot be compiled
/// against. Generic methods, ref/out parameters, constraints and inherited interfaces are supported.
/// This file does not depend on the game (it is unit-tested outside it).
/// </summary>
public static class ProxyFactory {
 static ModuleBuilder? module;
 static readonly Dictionary<string, (Type type, MethodInfo[] methods)> built = new Dictionary<string, (Type, MethodInfo[])>();
 static int counter;

 static ModuleBuilder Module {
  get {
   if (module != null) return module;
   var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("RimCoop.MpApiProxies"), AssemblyBuilderAccess.Run);
   return module = assembly.DefineDynamicModule("RimCoop.MpApiProxies");
  }
 }

 /// <summary>A new proxy. For an abstract class, <paramref name="baseArgs"/> go to its protected or public constructor.</summary>
 public static object Create(Type type, ProxyHandler handler, params object?[] baseArgs) {
  var proxy = Build(new[] { type }, baseArgs.Select(a => a?.GetType() ?? typeof(object)).ToArray()).type;
  return Activator.CreateInstance(proxy, new object?[] { handler }.Concat(baseArgs).ToArray())!;
 }

 /// <summary>One proxy implementing several interfaces (e.g. the IAPI of every loaded copy of the API).</summary>
 public static object Create(Type[] interfaces, ProxyHandler handler) {
  if (interfaces.Length == 0 || interfaces.Any(i => !i.IsInterface)) throw new ArgumentException("Interfaces only");
  return Activator.CreateInstance(Build(interfaces, Type.EmptyTypes).type, handler)!;
 }

 static IEnumerable<MethodInfo> MethodsToImplement(Type[] types) {
  var type = types[0];
  if (type.IsInterface) {
   foreach (var i in types.SelectMany(t => new[] { t }.Concat(t.GetInterfaces())).Distinct())
    foreach (var m in i.GetMethods()) yield return m;
   yield break;
  }
  var seen = new HashSet<string>();
  for (var t = type; t != null && t != typeof(object); t = t.BaseType)
   foreach (var m in t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
    if (m.IsAbstract && seen.Add(Signature(m))) yield return m;
 }

 static string Signature(MethodInfo m) => m.Name + "`" + m.GetGenericArguments().Length + "(" + string.Join(",", m.GetParameters().Select(p => p.ParameterType.Name)) + ")";

 static (Type type, MethodInfo[] methods) Build(Type[] targets, Type[] baseArgTypes) {
  var target = targets[0];
  string cacheKey = string.Join("|", targets.Select(t => t.AssemblyQualifiedName));
  lock (built) {
   if (built.TryGetValue(cacheKey, out var done)) return done;
   var tb = Module.DefineType("RimCoop.MpApiProxies." + target.Name.Replace('`', '_') + "_" + (++counter),
    TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.Class,
    target.IsInterface ? typeof(object) : target,
    target.IsInterface ? targets : Type.EmptyTypes);
   var handlerField = tb.DefineField("handler", typeof(ProxyHandler), FieldAttributes.Private | FieldAttributes.InitOnly);
   var methodsField = tb.DefineField("methods", typeof(MethodInfo[]), FieldAttributes.Public | FieldAttributes.Static);

   // Constructor: (handler, base constructor arguments...)
   ConstructorInfo baseCtor = target.IsInterface
    ? typeof(object).GetConstructor(Type.EmptyTypes)!
    : target.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
       .FirstOrDefault(c => !c.IsPrivate && c.GetParameters().Length == baseArgTypes.Length
         && c.GetParameters().Select(p => p.ParameterType).Zip(baseArgTypes, (p, a) => p.IsAssignableFrom(a) || a == typeof(object)).All(x => x))
      ?? throw new MissingMethodException("No constructor of " + target + " takes " + baseArgTypes.Length + " arguments");
   var baseParams = baseCtor.GetParameters().Select(p => p.ParameterType).ToArray();
   var ctor = tb.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, new[] { typeof(ProxyHandler) }.Concat(baseParams).ToArray());
   var cil = ctor.GetILGenerator();
   cil.Emit(OpCodes.Ldarg_0);
   for (int i = 0; i < baseParams.Length; i++) cil.Emit(OpCodes.Ldarg, (short)(i + 2));
   cil.Emit(OpCodes.Call, baseCtor);
   cil.Emit(OpCodes.Ldarg_0); cil.Emit(OpCodes.Ldarg_1); cil.Emit(OpCodes.Stfld, handlerField);
   cil.Emit(OpCodes.Ret);

   var methods = MethodsToImplement(targets).ToArray();
   var invoke = typeof(ProxyFactory).GetMethod(nameof(Dispatch), BindingFlags.Public | BindingFlags.Static)!;
   var getType = typeof(Type).GetMethod(nameof(Type.GetTypeFromHandle))!;
   for (int k = 0; k < methods.Length; k++) {
    var m = methods[k];
    var attrs = MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig | MethodAttributes.Final;
    if (target.IsInterface) attrs |= MethodAttributes.NewSlot;
    // An interface method is implemented under a unique name and mapped explicitly (two inherited
    // interfaces may declare methods with the same name and signature).
    string name = target.IsInterface ? m.DeclaringType!.FullName + "." + m.Name + "#" + k : m.Name;
    var mb = tb.DefineMethod(name, attrs, CallingConventions.HasThis);
    Type[] map = Type.EmptyTypes;
    GenericTypeParameterBuilder[] gps = Array.Empty<GenericTypeParameterBuilder>();
    var generics = m.GetGenericArguments();
    if (generics.Length > 0) {
     gps = mb.DefineGenericParameters(generics.Select(g => g.Name).ToArray());
     map = gps;
     for (int g = 0; g < generics.Length; g++) {
      gps[g].SetGenericParameterAttributes(generics[g].GenericParameterAttributes);
      var constraints = generics[g].GetGenericParameterConstraints().Select(c => Substitute(c, generics, map)).ToArray();
      var baseConstraint = constraints.FirstOrDefault(c => !c.IsInterface);
      if (baseConstraint != null) gps[g].SetBaseTypeConstraint(baseConstraint);
      var ifaces = constraints.Where(c => c.IsInterface).ToArray();
      if (ifaces.Length > 0) gps[g].SetInterfaceConstraints(ifaces);
     }
    }
    var ps = m.GetParameters();
    var paramTypes = ps.Select(p => Substitute(p.ParameterType, generics, map)).ToArray();
    var returnType = Substitute(m.ReturnType, generics, map);
    mb.SetReturnType(returnType);
    mb.SetParameters(paramTypes);
    for (int i = 0; i < ps.Length; i++) mb.DefineParameter(i + 1, ps[i].Attributes, ps[i].Name);

    var il = mb.GetILGenerator();
    var args = il.DeclareLocal(typeof(object[]));
    var gargs = il.DeclareLocal(typeof(Type[]));
    // object[] args = { arg0, arg1, ... } (by-ref arguments by their current value)
    il.Emit(OpCodes.Ldc_I4, ps.Length); il.Emit(OpCodes.Newarr, typeof(object)); il.Emit(OpCodes.Stloc, args);
    for (int i = 0; i < ps.Length; i++) {
     var pt = paramTypes[i];
     bool byRef = pt.IsByRef;
     var et = byRef ? pt.GetElementType()! : pt;
     il.Emit(OpCodes.Ldloc, args); il.Emit(OpCodes.Ldc_I4, i);
     il.Emit(OpCodes.Ldarg, (short)(i + 1));
     if (byRef) il.Emit(OpCodes.Ldobj, et);
     if (et.IsValueType || et.IsGenericParameter) il.Emit(OpCodes.Box, et);
     il.Emit(OpCodes.Stelem_Ref);
    }
    // Type[] generic arguments
    il.Emit(OpCodes.Ldc_I4, gps.Length); il.Emit(OpCodes.Newarr, typeof(Type)); il.Emit(OpCodes.Stloc, gargs);
    for (int g = 0; g < gps.Length; g++) {
     il.Emit(OpCodes.Ldloc, gargs); il.Emit(OpCodes.Ldc_I4, g);
     il.Emit(OpCodes.Ldtoken, gps[g]); il.Emit(OpCodes.Call, getType);
     il.Emit(OpCodes.Stelem_Ref);
    }
    // result = Dispatch(handler, this, methods[k], gargs, args)
    il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, handlerField);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldsfld, methodsField); il.Emit(OpCodes.Ldc_I4, k); il.Emit(OpCodes.Ldelem_Ref);
    il.Emit(OpCodes.Ldloc, gargs);
    il.Emit(OpCodes.Ldloc, args);
    il.Emit(OpCodes.Call, invoke);
    // write back ref/out arguments
    for (int i = 0; i < ps.Length; i++) {
     if (!paramTypes[i].IsByRef) continue;
     var et = paramTypes[i].GetElementType()!;
     il.Emit(OpCodes.Ldarg, (short)(i + 1));
     il.Emit(OpCodes.Ldloc, args); il.Emit(OpCodes.Ldc_I4, i); il.Emit(OpCodes.Ldelem_Ref);
     il.Emit(OpCodes.Unbox_Any, et);
     il.Emit(OpCodes.Stobj, et);
    }
    if (returnType == typeof(void)) il.Emit(OpCodes.Pop);
    else il.Emit(OpCodes.Unbox_Any, returnType);
    il.Emit(OpCodes.Ret);
    if (target.IsInterface) tb.DefineMethodOverride(mb, m);
   }
   var type = tb.CreateTypeInfo()!.AsType();
   type.GetField("methods")!.SetValue(null, methods);
   var result = (type, methods);
   built[cacheKey] = result;
   return result;
  }
 }

 /// <summary>Replaces the interface method's generic parameters by the proxy method's.</summary>
 static Type Substitute(Type t, Type[] from, Type[] to) {
  if (from.Length == 0) return t;
  if (t.IsGenericParameter && t.DeclaringMethod != null) { int i = Array.IndexOf(from, t); return i >= 0 ? to[i] : t; }
  if (t.IsByRef) return Substitute(t.GetElementType()!, from, to).MakeByRefType();
  if (t.IsArray) { var e = Substitute(t.GetElementType()!, from, to); return t.GetArrayRank() == 1 ? e.MakeArrayType() : e.MakeArrayType(t.GetArrayRank()); }
  if (t.IsGenericType && t.ContainsGenericParameters) return t.GetGenericTypeDefinition().MakeGenericType(t.GetGenericArguments().Select(a => Substitute(a, from, to)).ToArray());
  return t;
 }

 /// <summary>Called by generated code (public: the generated assembly cannot see internal members). A null result for a value-type return becomes its default.</summary>
 public static object? Dispatch(ProxyHandler handler, object self, MethodInfo method, Type[] generics, object?[] args) {
  var call = new ProxyCall { Self = self, Method = method, GenericArguments = generics, Args = args };
  var result = handler(call);
  // ref/out arguments that the handler left empty become their type's default value
  var ps = method.GetParameters();
  for (int i = 0; i < ps.Length; i++) {
   if (!ps[i].ParameterType.IsByRef || args[i] != null) continue;
   var et = Resolve(ps[i].ParameterType.GetElementType()!, method, generics);
   if (et.IsValueType) args[i] = Activator.CreateInstance(et);
  }
  var ret = Resolve(method.ReturnType, method, generics);
  if (result == null && ret != typeof(void) && ret.IsValueType) return Activator.CreateInstance(ret);
  return result;
 }

 internal static Type Resolve(Type t, MethodInfo method, Type[] generics) => generics.Length == 0 ? t : Substitute(t, method.GetGenericArguments(), generics);
}
}
