using System;
using System.IO;
using System.Security.Cryptography;

namespace RimCoop.Core {

public static class ModSettingsSync {
 static readonly System.Text.RegularExpressions.Regex secretName = new System.Text.RegularExpressions.Regex(
  @"<[\w.]*(api_?key|(access|auth|bot|oauth)_?token|password|passwd|secret|webhook|private_?key)[\w.]*(\s[^>]*)?>\s*[^<\s]",
  System.Text.RegularExpressions.RegexOptions.IgnoreCase);

 /// <summary>Whether a settings file seems to keep a key or a password: such a file is not sent to another player.</summary>
 public static bool LooksSecret(ModSettingsFile file) {
  if (string.IsNullOrEmpty(file.Content)) return false;
  try { return secretName.IsMatch(System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(file.Content))); }
  catch (FormatException) { return true; }
 }

 // A missing file and a listed file whose contents could not be sent have different meanings.
 public static bool CanApply(ModSettingsFile? hostFile) =>
  hostFile == null || !string.IsNullOrEmpty(hostFile.Content);

 /// <summary>Applies an available host file, or removes a guest-only file from its active XML path. The player's
 /// previous file is never lost: returns the path of its backup (null when there was no file or nothing changed).</summary>
 public static string? Apply(string path, ModSettingsFile? hostFile) {
  if (!CanApply(hostFile)) return null;
  if (hostFile == null) {
   if (!File.Exists(path)) return null;
   string backup = path + "." + Guid.NewGuid().ToString("N") + ".bak";
   File.Move(path, backup);
   return backup;
  }

  byte[] bytes = Convert.FromBase64String(hostFile.Content);
  using (var sha = SHA256.Create()) {
   string hash = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
   if (hostFile.Hash.Length != 12 || !hash.StartsWith(hostFile.Hash, StringComparison.OrdinalIgnoreCase))
    throw new InvalidDataException("Host settings checksum mismatch for " + hostFile.Key);
  }

  string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
  string? previous = File.Exists(path) ? path + "." + Guid.NewGuid().ToString("N") + ".bak" : null;
  try {
   File.WriteAllBytes(temp, bytes);
   if (previous != null) File.Replace(temp, path, previous);
   else File.Move(temp, path);
  } finally {
   if (File.Exists(temp)) File.Delete(temp);
  }
  return previous;
 }
}

}
