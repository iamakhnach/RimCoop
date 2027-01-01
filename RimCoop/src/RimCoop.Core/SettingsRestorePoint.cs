using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace RimCoop.Core {

/// <summary>Local, persistent originals of only the files changed by host settings sync. The first
/// capture of a path wins, even across restarts and multiple syncs. A missing original is recorded too.</summary>
public sealed class SettingsRestorePoint {
 readonly string journal;
 readonly Func<string, bool> allowed;

 public SettingsRestorePoint(string journal, Func<string, bool> allowed) {
  this.journal = journal;
  this.allowed = allowed;
 }

 public bool Exists => File.Exists(journal);

 XElement Read() {
  var root = Exists ? XElement.Load(journal) : new XElement("SettingsRestorePoint");
  if (root.Name != "SettingsRestorePoint") throw new InvalidDataException("Invalid settings restore point");
  return root;
 }

 string CheckedPath(string path) {
  path = Path.GetFullPath(path);
  if (!allowed(path)) throw new InvalidDataException("Invalid settings restore path: " + path);
  return path;
 }

 public void Capture(string path) {
  path = CheckedPath(path);
  var root = Read();
  if (root.Elements("File").Any(e => (string?)e.Attribute("path") == path)) return;
  bool existed = File.Exists(path);
  root.Add(new XElement("File", new XAttribute("path", path), new XAttribute("existed", existed),
   existed ? Convert.ToBase64String(File.ReadAllBytes(path)) : ""));
  // Persist the original before changing the live file.
  WriteAtomic(journal, temp => root.Save(temp));
 }

 public void Restore() {
  if (!Exists) return;
  // Validate and decode all entries before modifying any file. Keep the journal on failure so a retry is safe.
  var entries = Read().Elements("File").Select(e => (
   path: CheckedPath((string?)e.Attribute("path") ?? throw new InvalidDataException("Missing settings path")),
   bytes: (bool?)e.Attribute("existed") == true ? Convert.FromBase64String(e.Value) :
    (bool?)e.Attribute("existed") == false ? null : throw new InvalidDataException("Missing original existence")
  )).ToList();
  foreach (var e in entries) {
   if (e.bytes == null) { if (File.Exists(e.path)) File.Delete(e.path); }
   else WriteAtomic(e.path, temp => File.WriteAllBytes(temp, e.bytes));
  }
  File.Delete(journal);
 }

 static void WriteAtomic(string path, Action<string> write) {
  Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
  string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
  try {
   write(temp);
   if (File.Exists(path)) File.Replace(temp, path, null);
   else File.Move(temp, path);
  } finally { if (File.Exists(temp)) File.Delete(temp); }
 }
}

}
