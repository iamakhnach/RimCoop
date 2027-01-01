using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;

namespace RimCoop.Core {

/// <summary>Disk-only transaction. The serializer never receives the destination path. Only a
/// complete save document is published; the old file is kept outside the normal load menu.</summary>
public sealed class ProtectedColonySave : IDisposable {
 public const string AutosavePrefix = "RimCoop Autosave-";
 public const int PreviousCount = 3;
 static readonly Regex StageName = new Regex(@"^\.rimcoop-save-[0-9a-f]{32}\.tmp$", RegexOptions.CultureInvariant);
 static readonly Regex PreviousName = new Regex(@"^previous-\d{17}-[0-9a-f]{32}\.rws$", RegexOptions.CultureInvariant);
 readonly string destination;
 public string StagePath { get; }
 public bool Published { get; private set; }

 public ProtectedColonySave(string destination) {
  this.destination = Path.GetFullPath(destination);
  var directory = Path.GetDirectoryName(this.destination)!;
  StagePath = Path.Combine(directory, ".rimcoop-save-" + Guid.NewGuid().ToString("N") + ".tmp");
 }

 /// <summary>Check the entire XML stream (not just the header), and require the core game sections.
 /// This is a structural check, not a proof that every mod's game state can be loaded.</summary>
 public static void Validate(string path) {
  using var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
  bool root = false, meta = false, game = false, world = false, maps = false;
  bool insideGame = false;
  while (reader.Read()) {
   if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == 1) insideGame = false;
   if (reader.NodeType != XmlNodeType.Element) continue;
   if (reader.Depth == 0) {
    if (reader.Name != "savegame" || reader.IsEmptyElement) throw new InvalidDataException("Not a RimWorld save document");
    root = true;
   } else if (reader.Depth == 1) {
    bool present = !reader.IsEmptyElement && reader.GetAttribute("IsNull") != "True" && reader.GetAttribute("IsNull") != "true";
    if (reader.Name == "meta") meta |= present;
    insideGame = reader.Name == "game" && present;
    if (insideGame) game = true;
   } else if (reader.Depth == 2 && insideGame) {
    if (reader.Name == "world" && !reader.IsEmptyElement && !string.Equals(reader.GetAttribute("IsNull"), "true", StringComparison.OrdinalIgnoreCase)) world = true;
    if (reader.Name == "maps" && !string.Equals(reader.GetAttribute("IsNull"), "true", StringComparison.OrdinalIgnoreCase)) maps = true;
   }
  }
  if (!root || !meta || !game || !world || !maps) throw new InvalidDataException("Save is missing required game data");
 }

 /// <summary>Publish only after serialization succeeded. The first overwritten version stays
 /// permanently; subsequent previous versions are rotated independently for each destination.</summary>
 public void Publish(bool serializationSucceeded = true, bool allowOverwrite = true) {
  if (Published) throw new InvalidOperationException("Save was already published");
  if (!serializationSucceeded) throw new InvalidDataException("Serialization reported an error");
  Validate(StagePath);
  // Flush pending file data before the rename. The old destination has not been opened for writing.
  using (var stream = new FileStream(StagePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) stream.Flush(true);
  if (!File.Exists(destination)) {
   File.Move(StagePath, destination); // never overwrite a file that appeared after the check
   Published = true;
   return;
  }
  if (!allowOverwrite) throw new IOException("Recovery or checkpoint destination already exists");
  string folder = Path.Combine(Path.GetDirectoryName(destination)!, BackupShelf.Folder, "Previous", Path.GetFileName(destination));
  Directory.CreateDirectory(folder);
  string original = Path.Combine(folder, "original.rws");
  string backup = !File.Exists(original) ? original : Path.Combine(folder,
   "previous-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", System.Globalization.CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N") + ".rws");
  // Finish and flush the separate backup before touching the destination, even if the native
  // replacement operation itself fails. Never fall back to deleting the live file.
  CopyAtomically(destination, backup);
  try { File.Replace(StagePath, destination, null); }
  catch {
   // Some filesystems can fail a replacement after removing a directory entry. Recover only
   // if the name is absent; the separately flushed backup is retained either way.
   if (!File.Exists(destination)) CopyAtomically(backup, destination);
   throw;
  }
  Published = true;
  try {
   foreach (var old in new DirectoryInfo(folder).GetFiles("previous-*.rws")
    .Where(f => PreviousName.IsMatch(f.Name)).OrderByDescending(f => f.Name, StringComparer.Ordinal).Skip(PreviousCount))
    old.Delete();
  } catch (IOException) { } catch (UnauthorizedAccessException) { } // retention failure cannot invalidate a published save
 }

 static void CopyAtomically(string source, string destination) {
  string temp = Path.Combine(Path.GetDirectoryName(destination)!, ".rimcoop-save-" + Guid.NewGuid().ToString("N") + ".tmp");
  try {
   File.Copy(source, temp);
   using (var stream = new FileStream(temp, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) stream.Flush(true);
   File.Move(temp, destination);
  } finally {
   try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
  }
 }

 public void Dispose() {
  try { if (File.Exists(StagePath)) File.Delete(StagePath); }
  catch (IOException) { } catch (UnauthorizedAccessException) { }
 }

 /// <summary>Separate slots, filled first and then rotated by age; ordinary Autosave-N is never inspected.</summary>
 public static string NextAutosave(string saves, int count) {
  var names = Enumerable.Range(1, Math.Max(1, count)).Select(i => AutosavePrefix + i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();
  string PathOf(string name) => Path.Combine(saves, name + ".rws");
  return names.FirstOrDefault(name => !File.Exists(PathOf(name))) ??
   names.OrderBy(name => File.GetLastWriteTimeUtc(PathOf(name))).First();
 }

 public static int CleanStages(string saves) {
  int removed = 0;
  foreach (var file in Directory.GetFiles(saves, ".rimcoop-save-*.tmp")) {
   if (!StageName.IsMatch(Path.GetFileName(file))) continue;
   try { File.Delete(file); removed++; } catch (IOException) { } catch (UnauthorizedAccessException) { }
  }
  return removed;
 }
}
}
