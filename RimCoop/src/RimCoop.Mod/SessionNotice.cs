using System.Linq;
using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// Tells the local player, in the game's own message feed, that a co-op order of theirs did not happen:
/// a native action the mod blocked, an order the host refused, or an order that failed when the shared
/// batch executed it. <see cref="Session.CommandStatus"/> alone is only visible inside the RimCoop window.
/// Messages are shown from <see cref="Session.Update"/>, never inside the shared simulation, and with the
/// Rand state saved, because vanilla Message construction draws Rand.Int.
/// </summary>
public static partial class Session {
 static readonly Queue<string> notices = new Queue<string>();
 static string lastNotice = "";
 static string lastLoggedNotice = "";
 static float lastNoticeAt = -10f;

 /// <summary>Sets the status line and shows the text to this player as a rejected-input message.</summary>
 internal static void Notify(string text) {
  CommandStatus = text;
  // Refusals are written to the log too (once per distinct text in a row), so a report can name them.
  if (!string.IsNullOrEmpty(text) && text != lastLoggedNotice) { lastLoggedNotice = text; Log.Message("[RimCoop] Refused: " + text); }
  if (string.IsNullOrEmpty(text) || notices.Count >= 8) return;
  notices.Enqueue(text);
 }

 /// <summary>Tells this player something another player did (a neutral message, not a refusal).</summary>
 internal static void Inform(string text) {
  if (string.IsNullOrEmpty(text) || notices.Count >= 8) return;
  notices.Enqueue(InformMark + text);
 }
 const char InformMark = '\u0001';

 static void FlushNotices() {
  while (notices.Count > 0) {
   string text = notices.Dequeue();
   bool inform = text.Length > 0 && text[0] == InformMark;
   if (inform) text = text.Substring(1);
   float now = Time.realtimeSinceStartup;
   // The same refusal repeated within two seconds (a drag, a held key) is shown once.
   if (text == lastNotice && now - lastNoticeAt < 2f) continue;
   lastNotice = text;
   lastNoticeAt = now;
   if (Current.ProgramState != ProgramState.Playing) continue;
   Rand.PushState();
   try { Messages.Message(CoopUi.T("MessagePrefix") + Localize(text), inform ? MessageTypeDefOf.NeutralEvent : MessageTypeDefOf.RejectInput, false); }
   finally { Rand.PopState(); }
#if RIMCOOP_QA
   Log.Message("[RimCoop QA NOTICE] " + text);
   NoticesShown.Add(text);
#endif
  }
 }

#if RIMCOOP_QA
 /// <summary>Every message shown this session (QA checks read it).</summary>
 internal static readonly List<string> NoticesShown = new List<string>();
#endif

 static void ClearNotices() { notices.Clear(); lastNotice = ""; lastNoticeAt = -10f; }

 // ---- translation of messages ----
 // The code writes messages in English (a refusal can come from the host, whose game may use another
 // language). Languages/*/Keyed/RimCoopMessages.xml maps each English text to a key; every player's game
 // shows the message in its own language. Texts that continue with a value (a name, a reason) are
 // matched by their beginning.
 static Dictionary<string, string>? messageKeys;
 static List<KeyValuePair<string, string>>? messagePrefixes;

 static void LoadMessageKeys() {
  messageKeys = new Dictionary<string, string>();
  messagePrefixes = new List<KeyValuePair<string, string>>();
  var english = LanguageDatabase.defaultLanguage;
  if (english == null) return;
  foreach (var key in english.keyedReplacements.Keys) {
   if (!key.StartsWith("RimCoop.Msg.", System.StringComparison.Ordinal) || !english.TryGetTextFromKey(key, out TaggedString value)) continue;
   string text = value.RawText.Replace("{SP}", " ");
   if (text.EndsWith(" ", System.StringComparison.Ordinal) || text.EndsWith("(", System.StringComparison.Ordinal)) messagePrefixes.Add(new KeyValuePair<string, string>(text, key));
   else messageKeys[text] = key;
  }
  messagePrefixes.Sort((a, b) => b.Key.Length.CompareTo(a.Key.Length));
 }

 /// <summary>Several lines (a lobby summary, a refusal with details), each in this player's language.</summary>
 internal static string LocalizeLines(string text) => string.IsNullOrEmpty(text) || text.IndexOf('\n') < 0 ? Localize(text) : string.Join("\n", text.Split('\n').Select(Localize));

 /// <summary>The message in this player's language (unchanged when it has no translation).</summary>
 internal static string Localize(string text) {
  if (string.IsNullOrEmpty(text)) return text;
  if (messageKeys == null) { try { LoadMessageKeys(); } catch { messageKeys = new Dictionary<string, string>(); messagePrefixes = new List<KeyValuePair<string, string>>(); } }
  if (messageKeys!.TryGetValue(text, out var key)) return key.Translate().RawText.Replace("{SP}", " ");
  foreach (var p in messagePrefixes!)
   if (text.StartsWith(p.Key, System.StringComparison.Ordinal)) {
    // The part after the prefix may itself be a known message ("… retrying in 2s: <reason>").
    string rest = text.Substring(p.Key.Length);
    int colon = rest.IndexOf(": ", System.StringComparison.Ordinal);
    if (colon >= 0) rest = rest.Substring(0, colon + 2) + Localize(rest.Substring(colon + 2));
    return p.Value.Translate().RawText.Replace("{SP}", " ") + rest;
   }
  return text;
 }
}
}
