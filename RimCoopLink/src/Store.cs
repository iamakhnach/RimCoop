using System;
using System.IO;
using System.Security.Cryptography;

namespace RimCoopLink {
/// <summary>What Link remembers, as small files of its own. Not in the mod settings: RimCoop sends the host's
/// settings files to guests.</summary>
internal sealed class Store {
 internal readonly string Folder;
 internal Store(string folder) { Folder = folder; }

 internal string StateFolder => Path.Combine(Folder, "state");
 internal string LogFile => Path.Combine(Folder, "helper.log");

 internal string Load(string name) {
  try { var path = Path.Combine(Folder, name); return File.Exists(path) ? File.ReadAllText(path).Trim() : ""; }
  catch (IOException) { return ""; }
  catch (UnauthorizedAccessException) { return ""; }
 }

 internal void Save(string name, string value) {
  Directory.CreateDirectory(Folder);
  var path = Path.Combine(Folder, name);
  File.WriteAllText(path, value);
  if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
 }

 /// <summary>Days since the file was written, -1 when there is none.</summary>
 internal int AgeDays(string name) {
  var path = Path.Combine(Folder, name);
  return File.Exists(path) ? Math.Max(0, (int)(DateTime.UtcNow - File.GetLastWriteTimeUtc(path)).TotalDays) : -1;
 }

 /// <summary>The room code stays the same between sessions, so a friend pastes the invite once.</summary>
 internal int Room(bool renew = false) {
  if (!renew && int.TryParse(Load("room.txt"), out var saved) && saved >= 0 && saved <= 999999) return saved;
  int room = RandomNumberGenerator.GetInt32(1_000_000);
  Save("room.txt", room.ToString("D6"));
  return room;
 }

 internal void Forget() { if (Directory.Exists(Folder)) Directory.Delete(Folder, true); }
}
}
