using System;
using System.Linq;

namespace RimCoop.Core {

/// <summary>A synchronized mod call may name the type of an argument, and the reader then creates it. Game and mod
/// types are what such calls carry; of the .NET libraries only plain values and collections are allowed, so a
/// changed client cannot make another computer create a file stream, a process and the like.</summary>
public static class CommandTypes {
 /// <summary>Whether every object a piece of game XML from another player asks to be made is one a save holds: a type
 /// of the game or a mod that is <paramref name="saved"/> (IExposable). The game would create whatever type the
 /// Class attribute names before looking at what it is.</summary>
 public static bool ClassesAllowed(System.Xml.XmlNode node, Func<string, Type?> resolve, Type saved) {
  if (node.Attributes?["Class"]?.Value is string name) {
   var type = resolve(name);
   if (type == null || !saved.IsAssignableFrom(type) || !MayBeNamed(type)) return false;
  }
  foreach (System.Xml.XmlNode child in node.ChildNodes) if (!ClassesAllowed(child, resolve, saved)) return false;
  return true;
 }

 public static bool MayBeNamed(Type type) {
  if (type.IsArray) return MayBeNamed(type.GetElementType()!);
  string space = type.Namespace ?? "";
  bool library = space == "System" || space.StartsWith("System.", StringComparison.Ordinal)
   || space.StartsWith("Microsoft.", StringComparison.Ordinal) || space.StartsWith("Mono.", StringComparison.Ordinal);
  if (library && !(type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal) || type == typeof(Guid)
   || type == typeof(DateTime) || type == typeof(TimeSpan) || space == "System.Collections.Generic"
   || type.FullName!.StartsWith("System.Nullable`1", StringComparison.Ordinal) || type.FullName.StartsWith("System.Tuple`", StringComparison.Ordinal)
   || type.FullName.StartsWith("System.ValueTuple`", StringComparison.Ordinal))) return false;
  return !type.IsGenericType || type.GetGenericArguments().All(MayBeNamed);
 }
}
}
