using System;
using System.Collections.Generic;
using System.Linq;

namespace ModWindowRedux {
/// <summary>Whether a Workshop item looks like a translation of a mod, and into which language.</summary>
public static class ModTranslations {
 public struct Language {
  public readonly string Code, Name, Search;
  internal readonly string[] Words;
  internal readonly Func<char, bool>? Script;
  internal Language(string code, string name, string search, Func<char, bool>? script, params string[] words) { Code = code; Name = name; Search = search; Script = script; Words = words; }
 }

 static bool Cyrillic(char c) => c >= 'а' && c <= 'я' || c == 'ё';
 static bool Han(char c) => c >= '一' && c <= '鿿';
 static bool Kana(char c) => c >= 'ぁ' && c <= 'ヿ';
 static bool Hangul(char c) => c >= '가' && c <= '힣';

 // Words authors put in a translation's title or description. "Search" is added to the mod's name in a query.
 public static readonly Language[] Languages = {
  new Language("ru", "Русский", "russian", Cyrillic, "russian", "русск", "русиф", "перевод", " rus", "[ru]", "(ru)"),
  new Language("uk", "Українська", "ukrainian", c => "іїєґ".IndexOf(c) >= 0, "ukrainian", "україн", "переклад"),
  new Language("zh", "中文", "chinese", Han, "chinese", "汉化", "漢化", "中文", "繁中", "简中"),
  new Language("ja", "日本語", "japanese", Kana, "japanese", "日本語"),
  new Language("ko", "한국어", "korean", Hangul, "korean", "한글", "한국어"),
  new Language("de", "Deutsch", "german", null, "german", "deutsch", "übersetz"),
  new Language("fr", "Français", "french", null, "french", "français", "francais", "traduction"),
  new Language("es", "Español", "spanish", null, "spanish", "español", "espanol", "traducción"),
  new Language("pt", "Português", "portuguese", null, "portuguese", "português", "ptbr", "pt-br", "tradução"),
  new Language("pl", "Polski", "polish", null, "polish", "polski", "spolszcz", "tłumaczenie"),
  new Language("tr", "Türkçe", "turkish", null, "turkish", "türkçe", "turkce"),
  new Language("en", "English", "english", null, "english translation", "eng translation"),
 };

 /// <summary>The language of the game, by the name of its folder.</summary>
 public static int Of(string folder) {
  var head = folder.Split(' ', '(')[0];
  if (head.StartsWith("ChineseS", StringComparison.OrdinalIgnoreCase) || head.StartsWith("ChineseT", StringComparison.OrdinalIgnoreCase)) head = "Chinese";
  if (head.StartsWith("Portuguese", StringComparison.OrdinalIgnoreCase)) head = "Portuguese";
  if (head.StartsWith("Spanish", StringComparison.OrdinalIgnoreCase)) head = "Spanish";
  for (int i = 0; i < Languages.Length; i++) if (string.Equals(Languages[i].Search, head, StringComparison.OrdinalIgnoreCase)) return i;
  return Languages.Length - 1;
 }

 /// <summary>Its title or description is in the language or says it is a translation into it.</summary>
 public static bool Speaks(Language language, string title, string description) {
  string name = " " + title.ToLowerInvariant();
  if (language.Words.Any(name.Contains)) return true;
  if (language.Script != null && name.Count(language.Script) >= 2) return true;
  string body = " " + description.ToLowerInvariant();
  return language.Words.Where(w => w.Length > 4).Any(body.Contains) || language.Script != null && body.Count(language.Script) >= 40;
 }

 /// <summary>The title carries the mod's name: translations are usually called after it.</summary>
 public static bool Names(string title, string mod) {
  var words = ModSearch.Normalize(mod).Split(new[] { ' ', '[', ']', '(', ')', '-', ':', '!', '\'' }, StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length > 1).ToList();
  var found = ModSearch.Normalize(title);
  return words.Count > 0 && words.All(found.Contains);
 }
}
}
