using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Verse;

namespace RimCoop {
/// <summary>
/// Settings of mods built on HugsLib: they live in one shared file (Config/HugsLib/ModSettings.xml) with one element per
/// mod, not in a Mod_*.xml of their own. Each element of an active mod is compared between players like a settings file
/// ("hugslib/&lt;element&gt;" in the list's values) and can be taken from the host's. Allow Tool keeps its own narrower check
/// (AllowToolSupport.SharedSettings) and HugsLib's own element holds personal options, so both are left out.
/// </summary>
internal static class HugsLibSync {
 const string Prefix = "hugslib/", HugsLibPackage = "UnlimitedHugs.HugsLib";
 const int MaxElementText = 48 * 1024;

 static string FilePath => Path.Combine(Path.Combine(GenFilePaths.SaveDataFolderPath, "HugsLib"), "ModSettings.xml");
 internal static bool IsKey(string key) => key.StartsWith(Prefix, StringComparison.Ordinal);

 internal static string Name(string key) => key.Substring(Prefix.Length);

 static string Norm(string s) => new string((s ?? "").Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

 static bool BelongsToActiveMod(string element) {
  string n = Norm(element);
  if (n.Length < 3) return false;
  foreach (var pack in LoadedModManager.RunningModsListForReading) {
   string id = Norm(pack.PackageId), name = Norm(pack.Name);
   if (id.Contains(n) || (id.Length >= 6 && n.Contains(id)) || name.Contains(n)) return true;
  }
  return false;
 }

 /// <summary>An element with its children in a fixed order and no formatting, so equal settings give equal text.</summary>
 static string Canonical(XElement el) {
  return RimCoop.Core.XmlCanonical.Text(el);
 }

 internal static IEnumerable<KeyValuePair<string, string>> Collect() {
  var result = new List<KeyValuePair<string, string>>();
  try {
   if (!ModSupport.Active(HugsLibPackage) || !File.Exists(FilePath)) return result;
   var root = XDocument.Load(FilePath).Root;
   if (root == null) return result;
   foreach (var el in root.Elements()) {
    string name = el.Name.LocalName;
    if (!Shared(name)) continue;
    // Keys, folders and server addresses are neither sent nor compared.
    string stripped = RimCoop.Core.SecretSettings.StripElement(el.ToString(SaveOptions.DisableFormatting));
    if (stripped.Length == 0) continue;
    string text = Canonical(XElement.Parse(stripped));
    if (text.Length <= MaxElementText) result.Add(new KeyValuePair<string, string>(Prefix + name, text));
   }
  } catch (Exception e) { Log.Warning("[RimCoop] Could not read HugsLib mod settings: " + e.Message); }
  return result;
 }

 static bool Shared(string name) => !name.Equals("HugsLib", StringComparison.OrdinalIgnoreCase)
  && !name.Equals("AllowTool", StringComparison.OrdinalIgnoreCase) && BelongsToActiveMod(name);

 static bool backedUp;

 /// <summary>Puts the host's element into this player's file (an empty value removes the element).</summary>
 internal static void Apply(string key, string value) {
  string name = key.Substring(Prefix.Length);
  var doc = File.Exists(FilePath) ? XDocument.Load(FilePath) : new XDocument(new XElement("ModSettings"));
  var root = doc.Root ?? throw new InvalidDataException("HugsLib settings file has no root");
  // The host names the element: only those this player would compare may change.
  if (!Shared(name)) throw new InvalidDataException("Not a shared settings element: " + key);
  var own = root.Elements().FirstOrDefault(e => e.Name.LocalName == name);
  value = RimCoop.Core.SecretSettings.KeepOwnElement(value, own?.ToString(SaveOptions.DisableFormatting) ?? "");
  root.Elements().Where(e => e.Name.LocalName == name).ToList().ForEach(e => e.Remove());
  if (value.Length > 0) {
   var parsed = XElement.Parse(value);
   if (parsed.Name.LocalName != name) throw new InvalidDataException("Host settings element mismatch for " + key);
   root.Add(parsed);
  }
  Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
  string temp = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
  try {
   doc.Save(temp);
   if (!File.Exists(FilePath)) File.Move(temp, FilePath);
   else {
    // One copy of the player's own file, made before the first change (the game restarts after the sync).
    File.Replace(temp, FilePath, backedUp ? null : FilePath + "." + Guid.NewGuid().ToString("N") + ".bak");
    backedUp = true;
   }
  } finally { if (File.Exists(temp)) File.Delete(temp); }
 }
}
}
