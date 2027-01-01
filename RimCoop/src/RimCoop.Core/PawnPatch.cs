using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace RimCoop.Core {
/// <summary>
/// One finished draft of a pawn edited with Character Editor: the draft as it was made (<see cref="Before"/>)
/// and as the player left it (<see cref="After"/>), both in the editor's own text form of a pawn. Only what
/// differs between the two goes into the game, so what happened to the real pawn meanwhile stays.
/// </summary>
public sealed class PawnPatch {
 public int PawnId; public string Label = "", Before = "", After = "";
 /// <summary>The longest text of one pawn, in UTF-8 bytes: both texts and the header fit one message.</summary>
 public const int MaxTextBytes = 400 * 1024;

 public byte[] Encode() => Wire.Payload(w => { w.Write(PawnId); Wire.Text(w, Label); Long(w, Before); Long(w, After); });
 public static PawnPatch Decode(byte[] data) => Wire.Decode(data, r => new PawnPatch { PawnId = r.ReadInt32(), Label = Wire.Text(r), Before = Long(r), After = Long(r) });

 static void Long(BinaryWriter w, string text) {
  var bytes = Encoding.UTF8.GetBytes(text);
  if (bytes.Length > MaxTextBytes) throw new InvalidDataException("Pawn text too long");
  w.Write(bytes.Length); w.Write(bytes);
 }
 static string Long(BinaryReader r) {
  int n = r.ReadInt32();
  if (n < 0 || n > MaxTextBytes) throw new InvalidDataException("Invalid pawn text size");
  var bytes = r.ReadBytes(n);
  if (bytes.Length != n) throw new EndOfStreamException();
  return new UTF8Encoding(false, true).GetString(bytes);
 }

 // ---- the editor's text of a pawn: parameters joined by '*', list entries by ':', entry fields by '|' ----

 public static string[] Parameters(string pawn) => pawn.Split('*');
 public static string Parameter(string[] parameters, int index) => index < parameters.Length ? parameters[index] : "";
 public static List<int> Changed(string before, string after) {
  var a = Parameters(before); var b = Parameters(after);
  return Enumerable.Range(0, Math.Max(a.Length, b.Length)).Where(i => Parameter(a, i) != Parameter(b, i)).ToList();
 }
 public static string[] Entries(string section) => section.Split(new[] { ':' }, StringSplitOptions.RemoveEmptyEntries);
 public static string[] Fields(string entry) => entry.Split('|');

 /// <summary>What a list section lost and gained. Entries with the same key pair up as changed; equal entries are left out.</summary>
 public static (List<string> Removed, List<string> Added, List<(string From, string To)> Altered) Diff(string before, string after, Func<string[], string> key) {
  var removed = Entries(before).ToList(); var added = new List<string>();
  foreach (var entry in Entries(after)) if (!removed.Remove(entry)) added.Add(entry);
  var altered = new List<(string, string)>();
  for (int i = 0; i < added.Count; ) {
   string k = key(Fields(added[i]));
   int j = removed.FindIndex(r => key(Fields(r)) == k);
   if (j < 0) { i++; continue; }
   altered.Add((removed[j], added[i]));
   removed.RemoveAt(j); added.RemoveAt(i);
  }
  return (removed, added, altered);
 }
}
}
