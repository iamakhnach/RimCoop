using System.Text.RegularExpressions;

namespace RimCoop.Core {
/// <summary>Takes addresses, Steam ids and room codes out of a log line before a player hands the report to someone.</summary>
public static class Redact {
 // Host names have no shape of their own: they are found by the words the mod writes before them.
 static readonly Regex afterWords = new Regex(@"\b(Connecting to |joining |(?:lobby|colony) on )[^\s,]+", RegexOptions.IgnoreCase);
 static readonly Regex ipv4 = new Regex(@"\b\d{1,3}(\.\d{1,3}){3}(:\d+)?\b");
 // Eight groups, or a shortened form with "::" (a time of day has neither).
 static readonly Regex ipv6 = new Regex(@"(?<![\w:])(?:(?:[0-9a-f]{1,4}:){7}[0-9a-f]{1,4}|(?:[0-9a-f]{1,4}:){1,6}:(?:[0-9a-f]{1,4}(?::[0-9a-f]{1,4}){0,5})?|::(?:[0-9a-f]{1,4}:){0,5}[0-9a-f]{1,4})(?![\w:])", RegexOptions.IgnoreCase);
 static readonly Regex steam = new Regex(@"steam:\d+|\b7656119\d{10}\b", RegexOptions.IgnoreCase);
 static readonly Regex code = new Regex(@"(code\D{0,4})\d{6}\b", RegexOptions.IgnoreCase);

 public static string Line(string line) {
  line = steam.Replace(line, "<steam id>");
  line = afterWords.Replace(line, "$1<address>");
  line = ipv4.Replace(line, "<address>");
  line = ipv6.Replace(line, "<address>");
  return code.Replace(line, "$1<code>");
 }
}
}
