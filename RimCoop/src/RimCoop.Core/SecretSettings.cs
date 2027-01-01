using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace RimCoop.Core {
/// <summary>
/// Keys and passwords kept in mod settings. Only the value itself is personal: the rest of the file is sent to the
/// other player and compared as before, while a secret is neither sent nor compared, and whoever takes the host's
/// file keeps their own. A folder on this computer kept in settings (a log directory) is treated the same way: it
/// differs between players and means nothing on the other computer. A server address is personal too: a mod sends
/// the player's key to it, so another player's file must never choose it.
/// </summary>
public static class SecretSettings {
 static readonly Regex pathName = new Regex(@"(dir|directory|path|folder)$", RegexOptions.IgnoreCase);
 // Starts at a disk or at the root; a path inside the game's content ("Things/Item/…") does not.
 static readonly Regex machinePath = new Regex(@"^(/|~[/\\]|[A-Za-z]:[/\\]|\\\\)");
 static readonly Regex strongName = new Regex(@"api_?key|(access|auth|bot|oauth)_?token|password|passwd|secret|webhook|private_?key", RegexOptions.IgnoreCase);
 static readonly Regex weakName = new Regex(@"([Kk][Ee][Yy]|[Tt][Oo][Kk][Ee][Nn])$");
 static readonly Regex longToken = new Regex(@"^[A-Za-z0-9_\-.:+/=]{16,}$");
 static readonly Regex knownForm = new Regex(@"^(sk-[A-Za-z0-9_\-]{16,}|gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|xox[baprs]-[A-Za-z0-9\-]{10,}|AIza[A-Za-z0-9_\-]{30,}|eyJ[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]+|[MNO][A-Za-z0-9_\-]{23,}\.[A-Za-z0-9_\-]{6}\.[A-Za-z0-9_\-]{27,}|https://(\w+\.)?discord(app)?\.com/api/webhooks/\S+)$");
 static readonly Regex randomShape = new Regex(@"^[A-Za-z0-9_\-+/=]{20,}$");
 // A dashed identifier (GUID) names a thing, it opens nothing.
 static readonly Regex guid = new Regex(@"^[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}$");

 static readonly Regex addressName = new Regex(@"((?i:url|uri|endpoint|host|hostname|server|proxy|address|domain|api_?base)|^ip|Ip|IP|_ip)$");
 static readonly Regex withScheme = new Regex(@"^(https?|wss?|tcp|udp|ftp)://\S+$", RegexOptions.IgnoreCase);
 static readonly Regex hostLike = new Regex(@"^(localhost|\[[0-9a-fA-F:]+\]|(\d{1,3}\.){3}\d{1,3}|([A-Za-z0-9_\-]+\.)+[A-Za-z]{2,})(:\d{1,5})?([/?]\S*)?$");

 /// <summary>Whether a value under this name is the address of a server.</summary>
 static bool IsAddress(string name, string value) {
  value = value.Trim();
  return withScheme.IsMatch(value) || addressName.IsMatch(name) && hostLike.IsMatch(value);
 }

 /// <summary>Whether a value under this name is a folder or a file on this computer.</summary>
 static bool IsMachinePath(string name, string value) => pathName.IsMatch(name) && machinePath.IsMatch(value.Trim());

 /// <summary>Whether a value under this name is a key or a password.</summary>
 public static bool IsSecret(string name, string value) {
  value = value.Trim();
  if (value.Length == 0) return false;
  // Switches and amounts are never secrets, whatever they are called (a password may be digits).
  if (bool.TryParse(value, out _)) return false;
  bool number = double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _);
  if (strongName.IsMatch(name)) return !number || name.IndexOf("passw", StringComparison.OrdinalIgnoreCase) >= 0;
  if (knownForm.IsMatch(value)) return true;
  if (number || guid.IsMatch(value)) return false;
  if (weakName.IsMatch(name) && longToken.IsMatch(value) && value.Any(char.IsDigit)) return true;
  return randomShape.IsMatch(value) && LooksRandom(value);
 }

 // Letters and digits of a random key keep changing kind (a, B, 7, c…); in a name made of words
 // (VFE_PowerGenerator2) they change only here and there.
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

 static XmlDocument? Read(byte[] bytes, bool keepSpace) {
  try {
   var document = new XmlDocument { PreserveWhitespace = keepSpace, XmlResolver = null };
   using (var stream = new MemoryStream(bytes, false)) document.Load(stream);
   return document;
  } catch (XmlException) { return null; }
 }

 static IEnumerable<XmlElement> Children(XmlElement parent) => parent.ChildNodes.OfType<XmlElement>();

 /// <summary>The elements whose text is a secret. A dictionary is two lists, names and values, side by side.</summary>
 static List<XmlElement> Secrets(XmlDocument document) {
  var found = new List<XmlElement>();
  if (document.DocumentElement != null) Look(document.DocumentElement, found);
  return found;
 }
 static void Look(XmlElement element, List<XmlElement> found) {
  var children = Children(element).ToList();
  if (children.Count == 0) {
   // An empty field of a secret's or a path's name says the same as no field.
   if (IsSecret(element.Name, element.InnerText) || IsMachinePath(element.Name, element.InnerText) || IsAddress(element.Name, element.InnerText)
    || element.InnerText.Trim().Length == 0 && element.Name != "li" && element.ParentNode is XmlElement && (strongName.IsMatch(element.Name) || pathName.IsMatch(element.Name) || addressName.IsMatch(element.Name))) found.Add(element);
   return;
  }
  var keys = children.FirstOrDefault(c => c.Name == "keys");
  var values = children.FirstOrDefault(c => c.Name == "values");
  if (keys != null && values != null) {
   var names = Children(keys).ToList(); var held = Children(values).ToList();
   for (int i = 0; i < names.Count && i < held.Count; i++)
    if (!Children(held[i]).Any() && held[i].InnerText.Trim().Length > 0 && (strongName.IsMatch(names[i].InnerText) || IsAddress(names[i].InnerText, held[i].InnerText))) found.Add(held[i]);
  }
  foreach (var child in children) if (!found.Contains(child)) Look(child, found);
 }

 // A list keeps its length: its item is emptied. A named field is taken out, as if it had never been written, and so
 // is a block that held nothing else: the other player may not have that block at all.
 static void Cut(XmlElement element) {
  if (element.Name == "li") { element.IsEmpty = true; return; }
  while (element.ParentNode is XmlElement parent) {
   if (element.PreviousSibling is XmlNode before && (before is XmlWhitespace || before is XmlSignificantWhitespace)) parent.RemoveChild(before);
   parent.RemoveChild(element);
   if (Children(parent).Any() || parent.InnerText.Trim().Length > 0 || parent.Name == "li" || parent == parent.OwnerDocument.DocumentElement) return;
   element = parent;
  }
 }

 /// <summary>The file as it may be sent: without its secrets (the same bytes when it has none). Null when the file
 /// cannot be read as XML and looks to hold one: then it is not sent at all.</summary>
 public static byte[]? Strip(byte[] file, List<string>? cut = null) {
  var document = Read(file, keepSpace: true);
  if (document == null) return HoldsSecretText(file) ? null : file;
  var secrets = Secrets(document);
  if (secrets.Count == 0) return file;
  foreach (var element in secrets) { if (element.InnerText.Trim().Length > 0) cut?.Add(element.Name); Cut(element); }
  return new UTF8Encoding(false).GetBytes(document.OuterXml);
 }

 static bool HoldsSecretText(byte[] file) {
  foreach (var word in Encoding.UTF8.GetString(file).Split(new[] { ' ', '\n', '\r', '\t', '"', '\'', '<', '>', ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
   if (knownForm.IsMatch(word)) return true;
  return false;
 }

 /// <summary>A file the game wrote with every value at its default: it has the mod's block and nothing in it.</summary>
 static bool HoldsNoValues(XmlDocument document) {
  var root = document.DocumentElement;
  if (root == null || root.Name != "SettingsBlock") return false;
  var blocks = Children(root).ToList();
  return blocks.Count == 1 && blocks[0].Name == "ModSettings" && !Children(blocks[0]).Any() && blocks[0].InnerText.Trim().Length == 0;
 }

 /// <summary>What two players' settings are compared by: the content without secrets, whatever its layout. Null
 /// when a file holds nothing but secrets or no values at all: it counts as no file.</summary>
 public static string? Digest(byte[] file) {
  var document = Read(file, keepSpace: false);
  byte[] shared;
  if (document == null) {
   int start = file.Length >= 3 && file[0] == 0xEF && file[1] == 0xBB && file[2] == 0xBF ? 3 : 0;
   shared = file.Skip(start).Where(b => b != (byte)'\r').ToArray();
  } else {
   if (HoldsNoValues(document)) return null;
   var secrets = Secrets(document);
   foreach (var element in secrets) Cut(element);
   var root = document.DocumentElement!;
   if (secrets.Count > 0 && !root.SelectNodes("descendant-or-self::*[not(*)]")!.OfType<XmlElement>().Any(e => e.InnerText.Trim().Length > 0)) return null;
   foreach (var element in root.SelectNodes("descendant-or-self::*")!.OfType<XmlElement>()) if (!element.HasChildNodes) element.IsEmpty = true;
   shared = Encoding.UTF8.GetBytes(root.OuterXml.Replace("\r", ""));
  }
  using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(shared)).Replace("-", "");
 }

 static List<(string name, int index)> PathOf(XmlElement element) {
  var path = new List<(string, int)>();
  for (XmlNode node = element; node.ParentNode is XmlElement parent; node = parent)
   path.Insert(0, (node.Name, Children(parent).Where(c => c.Name == node.Name).TakeWhile(c => c != node).Count()));
  return path;
 }

 /// <summary>The host's file with this player's own secrets put back in their places.</summary>
 public static byte[] KeepOwn(byte[] hostFile, byte[] ownFile) {
  var own = Read(ownFile, keepSpace: false);
  var host = Read(hostFile, keepSpace: true);
  if (own?.DocumentElement == null || host?.DocumentElement == null || host.DocumentElement.Name != own.DocumentElement.Name) return hostFile;
  bool changed = false;
  foreach (var secret in Secrets(own).Where(e => e.InnerText.Trim().Length > 0)) {
   // A dictionary's value belongs to its name, not to its place in the list.
   if (NameInDictionary(secret) is (XmlElement holder, string name)) {
    var there = Follow(host, holder);
    var target = there == null ? null : ValueNamed(there, name);
    if (target != null && !Children(target).Any() && target.InnerText.Trim().Length == 0) { target.InnerText = secret.InnerText; changed = true; }
    continue;
   }
   XmlElement at = host.DocumentElement;
   var mine = own.DocumentElement;
   foreach (var (step, index) in PathOf(secret)) {
    mine = Children(mine).Where(c => c.Name == step).Skip(index).First();
    var next = Children(at).Where(c => c.Name == step).Skip(index).FirstOrDefault();
    // Items of a list are not made up: an item the host does not have is not added.
    if (next == null && step == "li") { at = null!; break; }
    if (next == null) {
     next = host.CreateElement(step);
     foreach (XmlAttribute attribute in mine.Attributes) next.SetAttribute(attribute.Name, attribute.Value);
     if (at.IsEmpty) at.IsEmpty = false;
     at.AppendChild(next);
    }
    at = next;
   }
   if (at == null || Children(at).Any() || at.InnerText.Trim().Length > 0) continue;
   at.InnerText = secret.InnerText; changed = true;
  }
  return changed ? new UTF8Encoding(false).GetBytes(host.OuterXml) : hostFile;
 }

 /// <summary>For a value of a dictionary: the element holding its two lists, and the value's name.</summary>
 static (XmlElement holder, string name)? NameInDictionary(XmlElement value) {
  if (value.ParentNode is not XmlElement values || values.Name != "values" || values.ParentNode is not XmlElement holder) return null;
  var keys = Children(holder).FirstOrDefault(c => c.Name == "keys");
  if (keys == null) return null;
  var name = Children(keys).Skip(Children(values).TakeWhile(c => c != value).Count()).FirstOrDefault();
  return name == null ? null : (holder, name.InnerText);
 }
 static XmlElement? ValueNamed(XmlElement holder, string name) {
  var keys = Children(holder).FirstOrDefault(c => c.Name == "keys");
  var values = Children(holder).FirstOrDefault(c => c.Name == "values");
  if (keys == null || values == null) return null;
  int at = Children(keys).TakeWhile(c => c.InnerText != name).Count();
  return at >= Children(keys).Count() ? null : Children(values).Skip(at).FirstOrDefault();
 }
 /// <summary>The element of another document at the same path.</summary>
 static XmlElement? Follow(XmlDocument other, XmlElement element) {
  XmlElement? at = other.DocumentElement;
  foreach (var (step, index) in PathOf(element)) {
   if (at == null) return null;
   at = Children(at).Where(c => c.Name == step).Skip(index).FirstOrDefault();
  }
  return at;
 }

 /// <summary>This player's file with everything but the secrets removed, for a setting the host does not have at all.
 /// Null when it has no secrets.</summary>
 public static byte[]? OnlySecrets(byte[] ownFile) {
  var own = Read(ownFile, keepSpace: false);
  if (own?.DocumentElement == null) return null;
  var secrets = Secrets(own).Where(e => e.InnerText.Trim().Length > 0).ToList();
  if (secrets.Count == 0) return null;
  var keep = new HashSet<XmlNode>();
  var needed = new List<XmlElement>(secrets);
  foreach (var secret in secrets)
   if (NameInDictionary(secret) is (XmlElement holder, _)) needed.AddRange(Children(holder).Where(c => c.Name == "keys" || c.Name == "values").SelectMany(c => c.GetElementsByTagName("li").OfType<XmlElement>()));
  foreach (var element in needed) for (XmlNode? node = element; node != null; node = node.ParentNode) keep.Add(node);
  Prune(own.DocumentElement, keep);
  return new UTF8Encoding(false).GetBytes(own.OuterXml);
 }
 // One element of a shared settings file (HugsLib's), handled like a file: inside a root of its own.
 static byte[] Wrap(string element) => Encoding.UTF8.GetBytes("<w>" + element + "</w>");
 static string Unwrap(byte[]? file) {
  if (file == null) return "";
  var document = Read(file, keepSpace: false);
  return document?.DocumentElement == null ? "" : Children(document.DocumentElement).FirstOrDefault()?.OuterXml ?? "";
 }
 /// <summary>The element as it may be sent; empty when nothing of it may be.</summary>
 public static string StripElement(string element) => Unwrap(Strip(Wrap(element)));
 /// <summary>The host's element (empty: the host has none) with this player's own secrets in it; empty removes it.</summary>
 public static string KeepOwnElement(string hostElement, string ownElement) {
  var host = hostElement.Length == 0 ? "" : StripElement(hostElement);
  if (ownElement.Length == 0) return host;
  if (host.Length == 0) return Unwrap(OnlySecrets(Wrap(ownElement)));
  return Unwrap(KeepOwn(Wrap(host), Wrap(ownElement)));
 }

 static void Prune(XmlElement element, HashSet<XmlNode> keep) {
  foreach (var child in Children(element).ToList()) if (!keep.Contains(child)) element.RemoveChild(child); else Prune(child, keep);
 }
}
}
