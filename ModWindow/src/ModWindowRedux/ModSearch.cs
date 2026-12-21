using System;
using System.Collections.Generic;
using System.Text;

namespace ModWindowRedux {
[Flags]
public enum ModSearchField { None = 0, Name = 1, Author = 2, PackageId = 4, Description = 8, Dependency = 16, Tag = 32 }

/// <summary>What one mod offers to the search; normalized once.</summary>
public sealed class ModSearchDoc {
 internal readonly string Name, Author, PackageId, Description, RawDescription, Dependencies, Tags;
 public ModSearchDoc(string? name, string? authors, string? packageId, string? description, string? dependencies = null, string? tags = null) {
  Dependencies = ModSearch.Normalize(dependencies);
  Tags = ModSearch.Normalize(tags);
  Name = ModSearch.Normalize(name);
  Author = ModSearch.Normalize(authors);
  PackageId = ModSearch.Normalize(packageId);
  RawDescription = (description ?? "").Replace('\n', ' ').Replace('\r', ' ');
  Description = ModSearch.Normalize(RawDescription);
 }
}

public struct ModSearchHit {
 /// <summary>Every field that answered at least one word of the query.</summary>
 public ModSearchField Fields;
 public int Score;
 /// <summary>A word matched only with a typo or in the other keyboard layout.</summary>
 public bool Inexact;
 /// <summary>The part of the description around the match ("" when the description did not answer).</summary>
 public string Snippet;
}

/// <summary>
/// Search of the mod lists. Every word of the query must be found somewhere: in the name, the authors, the package id
/// or the description. Beside exact parts it accepts the start of a word, initials ("vfe"), words written together,
/// one or two typos and a query typed in the wrong keyboard layout. "author:", "name:", "id:", "desc:" (also in
/// Russian, and "@" for authors) limit a word to one field; "-word" hides mods that have it. "tag:" looks among the
/// player's own tags and notes; "dep:" finds the mods that need the named one, and only it looks there.
/// </summary>
public sealed class ModSearch {
 struct Term { public string Text, Swapped; public ModSearchField Where; public bool Not; }
 readonly List<Term> terms = new List<Term>();

 public bool Empty => terms.Count == 0;

 static readonly KeyValuePair<string, ModSearchField>[] prefixes = {
  P("author:", ModSearchField.Author), P("автор:", ModSearchField.Author), P("@", ModSearchField.Author),
  P("name:", ModSearchField.Name), P("название:", ModSearchField.Name), P("имя:", ModSearchField.Name),
  P("id:", ModSearchField.PackageId), P("tag:", ModSearchField.Tag), P("тег:", ModSearchField.Tag),
  P("dep:", ModSearchField.Dependency), P("зависимость:", ModSearchField.Dependency), P("требует:", ModSearchField.Dependency), P("desc:", ModSearchField.Description), P("описание:", ModSearchField.Description),
 };
 static KeyValuePair<string, ModSearchField> P(string key, ModSearchField value) => new KeyValuePair<string, ModSearchField>(key, value);
 const ModSearchField Anywhere = ModSearchField.Name | ModSearchField.Author | ModSearchField.PackageId | ModSearchField.Description | ModSearchField.Tag;

 public ModSearch(string? query) {
  var pending = ModSearchField.None;
  foreach (var part in (query ?? "").ToLowerInvariant().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)) {
   string word = part;
   bool not = word.Length > 1 && word[0] == '-';
   if (not) word = word.Substring(1);
   var where = ModSearchField.None;
   foreach (var prefix in prefixes)
    if (word.StartsWith(prefix.Key, StringComparison.Ordinal)) { where = prefix.Value; word = word.Substring(prefix.Key.Length); break; }
   // "author: name" with a space: the prefix waits for the next word.
   if (word.Length == 0) { pending = where; continue; }
   if (where == ModSearchField.None) where = pending == ModSearchField.None ? Anywhere : pending;
   pending = ModSearchField.None;
   foreach (var text in Normalize(word).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
    terms.Add(new Term { Text = text, Swapped = Normalize(SwapLayout(word)).Trim(), Where = where, Not = not });
  }
 }

 /// <summary>Lower case, "ё" as "е", punctuation as spaces. The length stays the same.</summary>
 public static string Normalize(string? text) {
  if (string.IsNullOrEmpty(text)) return "";
  var result = new StringBuilder(text!.Length);
  foreach (char c in text) {
   char l = char.ToLowerInvariant(c);
   result.Append(l == 'ё' ? 'е' : char.IsLetterOrDigit(l) ? l : ' ');
  }
  return result.ToString();
 }

 const string Latin = "qwertyuiop[]asdfghjkl;'zxcvbnm,.`", Cyrillic = "йцукенгшщзхъфывапролджэячсмитьбюё";

 /// <summary>The same keys typed in the other layout (English and Russian).</summary>
 public static string SwapLayout(string text) {
  var result = new StringBuilder(text.Length);
  foreach (char c in text) {
   int at = Latin.IndexOf(c);
   if (at >= 0) { result.Append(Cyrillic[at]); continue; }
   at = Cyrillic.IndexOf(c);
   result.Append(at >= 0 ? Latin[at] : c);
  }
  return result.ToString();
 }

 /// <summary>False when the mod does not answer the query.</summary>
 public bool Match(ModSearchDoc doc, out ModSearchHit hit) {
  hit = new ModSearchHit { Snippet = "" };
  foreach (var term in terms) {
   int best = 0, at = -1; var field = ModSearchField.None; bool inexact = false;
   void Try(ModSearchField which, string text, int weight, bool typos, bool initials) {
    if ((term.Where & which) == 0 || text.Length == 0) return;
    int level = Level(text, term.Text, typos && !term.Not, initials, out int found);
    bool rough = level > 0 && level <= TypoLevel;
    if (level == 0 && term.Swapped.Length > 1 && term.Swapped != term.Text && term.Swapped.IndexOf(' ') < 0) {
     level = Level(text, term.Swapped, false, false, out found) - 15;
     rough = level > 0;
    }
    int score = level * weight / 10;
    if (score <= best) return;
    best = score; field = which; inexact = rough;
    if (which == ModSearchField.Description) at = found;
   }
   Try(ModSearchField.Name, doc.Name, 10, true, true);
   Try(ModSearchField.Author, doc.Author, 8, true, false);
   Try(ModSearchField.PackageId, doc.PackageId, 7, false, false);
   Try(ModSearchField.Tag, doc.Tags, 9, true, false);
   Try(ModSearchField.Dependency, doc.Dependencies, 8, true, false);
   // A better answer already exists: the long description is not read.
   if (best == 0) Try(ModSearchField.Description, doc.Description, 4, false, false);
   if (term.Not) { if (best > 0) return false; continue; }
   if (best == 0) return false;
   hit.Fields |= field;
   hit.Score += best;
   hit.Inexact |= inexact;
   if (field == ModSearchField.Description && hit.Snippet.Length == 0 && at >= 0) hit.Snippet = Around(doc.RawDescription, at);
  }
  return true;
 }

 static string Around(string text, int at) {
  int from = Math.Max(0, at - 30), to = Math.Min(text.Length, at + 50);
  // Tags of the game's rich text would be cut in half.
  return (from > 0 ? "…" : "") + text.Substring(from, to - from).Replace('<', '‹').Replace('>', '›').Trim() + (to < text.Length ? "…" : "");
 }

 const int TypoLevel = 40;

 static int Level(string text, string term, bool typos, bool initials, out int at) {
  at = text.IndexOf(term, StringComparison.Ordinal);
  if (at >= 0) {
   if (at == 0) return text.Length == term.Length ? 100 : 90;
   for (int i = at; i >= 0; i = text.IndexOf(term, i + 1, StringComparison.Ordinal))
    if (text[i - 1] == ' ') { at = i; return 80; }
   // A part of one or two letters inside a word says nothing.
   return term.Length >= 3 ? 70 : 0;
  }
  if (!typos && !initials) return 0;
  var words = text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
  if (term.Length >= 4 && string.Concat(words).IndexOf(term, StringComparison.Ordinal) >= 0) return 65;
  if (initials && term.Length >= 2 && words.Length >= term.Length) {
   var first = new StringBuilder();
   foreach (var word in words) first.Append(word[0]);
   if (first.ToString().IndexOf(term, StringComparison.Ordinal) >= 0) return 60;
  }
  if (!typos || term.Length < 4) return 0;
  int allowed = term.Length >= 8 ? 2 : 1;
  foreach (var word in words) {
   // The whole word, or its start while the word is still being typed.
   if (Distance(word, term, allowed) <= allowed) return TypoLevel;
   if (word.Length > term.Length && term.Length >= 5 && Distance(word.Substring(0, term.Length), term, 1) <= 1) return TypoLevel - 5;
  }
  return 0;
 }

 /// <summary>Edits between two words, a swap of neighbours counted as one; anything above the limit is limit + 1.</summary>
 static int Distance(string a, string b, int limit) {
  if (Math.Abs(a.Length - b.Length) > limit) return limit + 1;
  var two = new int[b.Length + 1]; var one = new int[b.Length + 1]; var row = new int[b.Length + 1];
  for (int j = 0; j <= b.Length; j++) one[j] = j;
  for (int i = 1; i <= a.Length; i++) {
   row[0] = i;
   for (int j = 1; j <= b.Length; j++) {
    row[j] = Math.Min(Math.Min(row[j - 1] + 1, one[j] + 1), one[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
    if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) row[j] = Math.Min(row[j], two[j - 2] + 1);
   }
   var free = two; two = one; one = row; row = free;
  }
  return one[b.Length];
 }
}
}
