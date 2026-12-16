using System;
using System.IO;
using System.Security.Cryptography;

namespace RimCoop.Core {

public static class ModSettingsSync {
 static readonly System.Text.RegularExpressions.Regex secretName = new System.Text.RegularExpressions.Regex(
  @"<[\w.]*(api_?key|(access|auth|bot|oauth)_?token|password|passwd|secret|webhook|private_?key)[\w.]*(\s[^>]*)?>\s*[^<\s]",
  System.Text.RegularExpressions.RegexOptions.IgnoreCase);

 // "<OpenAIKey>", "<token>", "<DiscordToken>": a name ending in key or token holding something long with digits in it
 // (a key binding or a setting's name has none).
 static readonly System.Text.RegularExpressions.Regex secretValue = new System.Text.RegularExpressions.Regex(
  @"<[\w.]*([Kk][Ee][Yy]|[Tt][Oo][Kk][Ee][Nn])(\s[^>]*)?>\s*(?=[^<\s]*\d)[A-Za-z0-9_\-.:+/=]{16,}\s*<");
 // Well-known forms of keys wherever they are, so also inside lists and dictionaries.
 static readonly System.Text.RegularExpressions.Regex secretForm = new System.Text.RegularExpressions.Regex(
  @">\s*(sk-[A-Za-z0-9_\-]{16,}|gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|xox[baprs]-[A-Za-z0-9\-]{10,}|AIza[A-Za-z0-9_\-]{30,}|eyJ[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]+|[MNO][A-Za-z0-9_\-]{23,}\.[A-Za-z0-9_\-]{6}\.[A-Za-z0-9_\-]{27,}|https://(\w+\.)?discord(app)?\.com/api/webhooks/)");

 // A key of no known form under a name that says nothing: told by how it looks. Letters and digits of a random key
 // keep changing kind (a, B, 7, c…), in a name made of words (VFE_PowerGenerator2) they change only here and there.
 static readonly System.Text.RegularExpressions.Regex longValue = new System.Text.RegularExpressions.Regex(@">\s*([A-Za-z0-9_\-+/=]{20,})\s*<");
 static bool LooksRandom(string value) {
  int digits = 0, letters = 0, changes = 0, last = 0, counted = 0;
  foreach (char ch in value) {
   int kind = char.IsDigit(ch) ? 1 : char.IsLower(ch) ? 2 : char.IsUpper(ch) ? 3 : 0;
   if (kind == 0) continue;
   if (kind == 1) digits++; else letters++;
   if (last != 0 && kind != last) changes++;
   last = kind; counted++;
  }
  return digits >= 3 && letters >= 6 && changes >= counted * 0.35;
 }
 static bool HasRandomValue(string text) {
  foreach (System.Text.RegularExpressions.Match match in longValue.Matches(text)) if (LooksRandom(match.Groups[1].Value)) return true;
  return false;
 }

 /// <summary>Whether a settings file seems to keep a key or a password: such a file is not sent to another player.</summary>
 public static bool LooksSecret(ModSettingsFile file) {
  if (string.IsNullOrEmpty(file.Content)) return false;
  try {
   string text = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(file.Content));
   return secretName.IsMatch(text) || secretValue.IsMatch(text) || secretForm.IsMatch(text) || HasRandomValue(text);
  }
  catch (FormatException) { return true; }
 }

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
 public static string? Apply(string path, ModSettingsFile? hostFile) {
  if (!CanApply(hostFile)) return null;
  if (hostFile == null) {
   if (!File.Exists(path)) return null;
   string backup = path + "." + Guid.NewGuid().ToString("N") + ".bak";
   File.Move(path, backup);
   PruneBackups(path);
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
  PruneBackups(path);
  return previous;
 }
}

}
