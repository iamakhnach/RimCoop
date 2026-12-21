using System;
using System.Collections.Generic;
using System.Linq;

namespace RimCoop.Core {
/// <summary>
/// What a finished draft does to its pawn, as a list of small operations every player runs at the same tick.
/// An operation is a name and its values; as text, one per line with tabs between them, cut into pieces that
/// each fit one command.
/// </summary>
public static class DraftOps {
 /// <summary>UTF-8 bytes of one piece: under the limit of a command's text.</summary>
 public const int PieceBytes = Wire.MaxTextBytes - 192;

 static string Clean(string value) => value.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');
 static string Line(string[] op) => string.Join("\t", op.Select(Clean));

 public static List<string> Pieces(IEnumerable<string[]> ops) {
  var pieces = new List<string>(); var lines = new List<string>(); int size = 0;
  foreach (var op in ops) {
   string line = Line(op); int bytes = Wire.TextBytes(line) + 1;
   if (bytes > PieceBytes) throw new System.IO.InvalidDataException("A draft operation is too long");
   if (size + bytes > PieceBytes) { pieces.Add(string.Join("\n", lines)); lines.Clear(); size = 0; }
   lines.Add(line); size += bytes;
  }
  if (lines.Count > 0) pieces.Add(string.Join("\n", lines));
  return pieces;
 }

 public static List<string[]> Read(string piece) => piece.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('\t')).ToList();

 /// <summary>FNV-1a of a pawn's printed state: what two computers compare after running the operations.</summary>
 public static string Digest(string text) {
  ulong hash = 14695981039346656037UL;
  foreach (char c in text) { hash ^= c; hash *= 1099511628211UL; }
  return hash.ToString("x16");
 }
}
}
