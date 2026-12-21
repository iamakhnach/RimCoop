using System;
using System.Linq;

namespace RimCoop.Core {

/// <summary>A synchronized mod call may name the type of an argument, and the reader then creates it. Game and mod
/// types are what such calls carry; of the .NET libraries only plain values and collections are allowed, so a
/// changed client cannot make another computer create a file stream, a process and the like.</summary>
public static class CommandTypes {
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
