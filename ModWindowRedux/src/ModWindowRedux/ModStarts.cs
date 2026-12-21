using System;
using System.Collections.Generic;
using System.Linq;

namespace ModWindowRedux {
/// <summary>The mod lists of the last starts that reached the main menu, newest first: one "when|id,id" per line.</summary>
public static class ModStarts {
 public const int Kept = 5;

 public struct Start { public string When; public string[] Ids; }

 public static List<Start> Read(IEnumerable<string> lines) {
  var result = new List<Start>();
  foreach (var line in lines) {
   int bar = line.IndexOf('|');
   if (bar <= 0) continue;
   var ids = line.Substring(bar + 1).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
   if (ids.Length > 0) result.Add(new Start { When = line.Substring(0, bar), Ids = ids });
  }
  return result;
 }

 /// <summary>The lines with this start first; the same list is kept once, with its latest time.</summary>
 public static List<string> Add(IEnumerable<string> lines, string when, IReadOnlyList<string> ids) =>
  new[] { when + "|" + string.Join(",", ids) }
   .Concat(Read(lines).Where(s => !s.Ids.SequenceEqual(ids, StringComparer.OrdinalIgnoreCase)).Select(s => s.When + "|" + string.Join(",", s.Ids)))
   .Take(Kept).ToList();

 /// <summary>The newest start whose list differs from this one, or null.</summary>
 public static Start? Other(IEnumerable<string> lines, IReadOnlyList<string> current) {
  foreach (var start in Read(lines)) if (!start.Ids.SequenceEqual(current, StringComparer.OrdinalIgnoreCase)) return start;
  return null;
 }
}
}
