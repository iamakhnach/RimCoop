using System.Collections.Generic;
using System.Reflection;

namespace RimCoop {
/// <summary>RimCoop's own assemblies (this one and RimCoop Connector's): their windows are never treated as
/// another mod's.</summary>
internal static class OwnCode {
 static readonly HashSet<Assembly> assemblies = new HashSet<Assembly> { typeof(OwnCode).Assembly };
 internal static void Add(Assembly assembly) => assemblies.Add(assembly);
 internal static bool Is(Assembly assembly) => assemblies.Contains(assembly);
}
}
