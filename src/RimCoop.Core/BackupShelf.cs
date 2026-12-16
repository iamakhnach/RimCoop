using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace RimCoop.Core {
/// <summary>The copies RimCoop saves by itself (a guest's copy, the colony before an edit) would fill the list of
/// saved games. Older ones are moved to a folder next to it, never deleted.</summary>
public static class BackupShelf {
 public const string Folder = "RimCoopBackups";
 public const int Keep = 5;
 // Only names RimCoop makes: "RimCoop [before edit ]<colony> <date> <time>".
 static readonly Regex name = new Regex(@"^(RimCoop (?:before edit )?.*?) \d{4}-\d{2}-\d{2} \d{2}-\d{2}(-\d{2})?\.rws$");

 /// <summary>Returns how many files were moved.</summary>
 public static int Tidy(string saves, int keep = Keep) {
  var older = new DirectoryInfo(saves).GetFiles("RimCoop *.rws")
   .Select(f => (file: f, match: name.Match(f.Name))).Where(x => x.match.Success)
   .GroupBy(x => x.match.Groups[1].Value)
   .SelectMany(g => g.OrderByDescending(x => x.file.LastWriteTimeUtc).Skip(keep)).Select(x => x.file).ToList();
  if (older.Count == 0) return 0;
  string shelf = Path.Combine(saves, Folder);
  Directory.CreateDirectory(shelf);
  int moved = 0;
  foreach (var file in older) {
   string target = Path.Combine(shelf, file.Name);
   if (File.Exists(target)) continue;
   file.MoveTo(target); moved++;
  }
  return moved;
 }
}
}
