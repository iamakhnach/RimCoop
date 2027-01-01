using System;
using System.IO;

namespace RimCoop.Core {

public static class ModSettingsSync {
 // A missing file and a listed file whose contents could not be sent have different meanings.
 public static bool CanApply(ModSettingsFile? hostFile) =>
  hostFile == null || !string.IsNullOrEmpty(hostFile.Content);

 /// <summary>Of backups with the same contents only the newest is kept: nothing a player had is lost, and switching
 /// between a host's settings and one's own does not pile up files.</summary>
 static void PruneBackups(string path) {
  try {
   var folder = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(path))!);
   var backups = folder.GetFiles(Path.GetFileName(path) + ".*.bak");
   Array.Sort(backups, (a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
   var seen = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
   foreach (var file in backups) if (!seen.Add(Convert.ToBase64String(File.ReadAllBytes(file.FullName)))) file.Delete();
  } catch (IOException) { } catch (UnauthorizedAccessException) { }
 }

 /// <summary>Applies an available host file, or removes a guest-only file from its active XML path. The player's
 /// previous file is never lost: returns the path of its backup (null when there was no file or nothing changed).</summary>
 public static string? Apply(string path, ModSettingsFile? hostFile, Action<string>? beforeChange = null) {
  if (!CanApply(hostFile)) return null;
  if (hostFile == null) {
   if (!File.Exists(path)) return null;
   // Keys and passwords stay where the mod reads them.
   var secrets = SecretSettings.OnlySecrets(File.ReadAllBytes(path));
   string backup = path + "." + Guid.NewGuid().ToString("N") + ".bak";
   beforeChange?.Invoke(path);
   File.Move(path, backup);
   if (secrets != null) File.WriteAllBytes(path, secrets);
   PruneBackups(path);
   return backup;
  }

  byte[] bytes = Convert.FromBase64String(hostFile.Content);
  var digest = SecretSettings.Digest(bytes);
  if (hostFile.Hash.Length != 12 || digest == null || !digest.StartsWith(hostFile.Hash, StringComparison.OrdinalIgnoreCase))
   throw new InvalidDataException("Host settings checksum mismatch for " + hostFile.Key);
  // Another player's file may carry keys or server addresses (the host does not have to cut them): never take them.
  bytes = SecretSettings.Strip(bytes) ?? throw new InvalidDataException("Host settings hold a key and cannot be read: " + hostFile.Key);
  if (File.Exists(path)) {
   var own = File.ReadAllBytes(path);
   bytes = SecretSettings.KeepOwn(bytes, own);
   // Already the same: no rewrite and no backup.
   if (System.Linq.Enumerable.SequenceEqual(own, bytes)) return null;
  }

  beforeChange?.Invoke(path);
  string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
  string? previous = File.Exists(path) ? path + "." + Guid.NewGuid().ToString("N") + ".bak" : null;
  try {
   File.WriteAllBytes(temp, bytes);
   if (previous != null) File.Replace(temp, path, previous);
   else File.Move(temp, path);
  } finally {
   if (File.Exists(temp)) File.Delete(temp);
  }
  PruneBackups(path);
  return previous;
 }
}

}
