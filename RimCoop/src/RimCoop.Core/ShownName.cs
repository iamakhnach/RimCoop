using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace RimCoop.Core {
/// <summary>A name written by someone else (a host, a mod's author), as it is shown in a question the player answers:
/// short, on one line and without addresses, so that the only address on screen is the one the game wrote.</summary>
public static class ShownName {
 public const int MaxLength = 80;
 static readonly Regex address = new Regex(@"\S*(://|www\.|steam:|steamcommunity|steampowered|filedetails|[?&]id=|\bid=\d)\S*", RegexOptions.IgnoreCase);
 public static string Plain(string text) {
  // Control and format characters (line breaks, right-to-left overrides) could rearrange the lines around the name.
  text = new string((text ?? "").Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) != UnicodeCategory.Format
   && c != '\u2028' && c != '\u2029').ToArray());
  text = address.Replace(text, "[…]").Replace('<', '‹').Replace('>', '›').Trim();
  return text.Length > MaxLength ? text.Substring(0, MaxLength) + "…" : text;
 }
}
}
