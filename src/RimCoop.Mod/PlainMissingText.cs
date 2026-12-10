using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>
/// With developer mode on, the game marks a string that has no translation by swapping its Latin letters for
/// accented ones (Translator.PseudoTranslated). The result is hard to read, the rare glyphs look broken in the
/// game's font, and the string is rebuilt letter by letter every time the interface asks for it.
/// Here the text is handed back as it was, the same as with developer mode off.
/// </summary>
[HarmonyPatch(typeof(Translator),"PseudoTranslated")]
static class PlainMissingTextPatch {
 static bool Prefix(string original,ref string __result){__result=original;return false;}
}
}
