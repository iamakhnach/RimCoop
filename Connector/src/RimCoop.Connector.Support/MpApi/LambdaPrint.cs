using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;

namespace RimCoop.MpApi {
/// <summary>
/// What a compiler-made method (a lambda of a button or menu) does, as a short hash of the names it uses. The catalogue
/// finds such methods by name, and the name carries an ordinal number that an update of the mod can give to another
/// lambda of the same class: the hash tells whether the method under the name is still the one that was listed, and
/// finds it again when only its number changed. Plain reflection: tools/catalogfp compiles this same file.
/// </summary>
internal static class LambdaPrint {
 static readonly Dictionary<short, OpCode> codes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
  .Select(f => (OpCode)f.GetValue(null)!).ToDictionary(o => o.Value);

 /// <summary>A compiler-made name without its ordinal numbers ("&lt;GetGizmos&gt;b__25_1" → "&lt;GetGizmos&gt;b__").</summary>
 internal static string Stable(string name) {
  if (name.IndexOf('<') < 0) return name;
  var sb = new StringBuilder(name.Length);
  foreach (var c in name) if (!char.IsDigit(c)) sb.Append(c);
  return sb.ToString().TrimEnd('_').Replace("__" + "_", "__");
 }

 static bool Foreign(string? space) => space != null && (space.StartsWith("UnityEngine", StringComparison.Ordinal) ||
  space.StartsWith("System", StringComparison.Ordinal) || space.StartsWith("Unity.", StringComparison.Ordinal) || space.StartsWith("Waylith", StringComparison.Ordinal));

 /// <summary>The hash, or null when the body cannot be read or a name in it cannot be resolved.</summary>
 internal static string? Of(MethodBase method) {
  byte[]? il;
  try { il = method.GetMethodBody()?.GetILAsByteArray(); } catch { return null; }
  if (il == null) return null;
  var module = method.Module;
  Type[]? typeArgs = method.DeclaringType?.IsGenericType == true ? method.DeclaringType.GetGenericArguments() : null;
  Type[]? methodArgs = method.IsGenericMethod ? method.GetGenericArguments() : null;
  var text = new StringBuilder();
  int i = 0;
  while (i < il.Length) {
   short value = il[i++];
   if (value == 0xFE) value = (short)(0xFE00 | il[i++]);
   if (!codes.TryGetValue(value, out var op)) return null;
   try {
    switch (op.OperandType) {
     case OperandType.InlineNone:
      if (op.Name!.StartsWith("ldc.i4.", StringComparison.Ordinal)) text.Append(op.Name).Append(';');
      break;
     case OperandType.ShortInlineI: text.Append("ldc.i4.").Append((sbyte)il[i]).Append(';'); i += 1; break;
     case OperandType.ShortInlineBrTarget: case OperandType.ShortInlineVar: i += 1; break;
     case OperandType.InlineVar: i += 2; break;
     case OperandType.InlineI: if (op == OpCodes.Ldc_I4) text.Append("ldc.i4.").Append(BitConverter.ToInt32(il, i)).Append(';'); i += 4; break;
     case OperandType.InlineI8: text.Append(BitConverter.ToInt64(il, i)).Append(';'); i += 8; break;
     case OperandType.InlineR: text.Append(BitConverter.ToInt64(il, i)).Append(';'); i += 8; break;
     case OperandType.ShortInlineR: text.Append(BitConverter.ToInt32(il, i)).Append(';'); i += 4; break;
     case OperandType.InlineSwitch: i += 4 + 4 * BitConverter.ToInt32(il, i); break;
     case OperandType.InlineString: text.Append('"').Append(module.ResolveString(BitConverter.ToInt32(il, i))).Append(';'); i += 4; break;
     case OperandType.InlineMethod: case OperandType.InlineField: case OperandType.InlineType: case OperandType.InlineTok: {
      // Only names of the game's and the mods' members: a game port may point Unity and system calls elsewhere when
      // it loads a mod, and catalogfp has no Unity library to resolve them with.
      MemberInfo? member = null;
      try { member = module.ResolveMember(BitConverter.ToInt32(il, i), typeArgs, methodArgs); } catch { }
      var owner = member as Type ?? member?.DeclaringType;
      if (member != null && !Foreign(owner?.Namespace)) {
       if (member is not Type && owner != null) text.Append(Stable(owner.Name)).Append('.');
       text.Append(Stable(member.Name)).Append(';');
      }
      i += 4; break;
     }
     default: i += 4; break;
    }
   } catch { return null; }
  }
  unchecked {
   ulong h = 14695981039346656037UL;
   foreach (char c in text.ToString()) { h ^= c; h *= 1099511628211UL; }
   return h.ToString("x16");
  }
 }
}
}
