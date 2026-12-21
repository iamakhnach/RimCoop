using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using RimWorld;
using RimCoop.Core;
using Steamworks;
using UnityEngine;
using Verse;
using Verse.Steam;

namespace RimCoop {
/// <summary>
/// Translations of one mod found on the Workshop: those that list it as required, and those named after it, in the
/// chosen language; to read about and subscribe to.
/// </summary>
internal sealed class ModTranslationWindow : Window {
 sealed class Item {
  internal ulong Id, Subscribers;
  internal string Title = "", Description = "", PreviewUrl = "", Tags = "";
  internal bool Requires;
  internal Texture2D? Preview;
  internal Task<byte[]>? Loading;
  internal bool PreviewDone;
 }

 static readonly HttpClient web = new HttpClient { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 8 * 1024 * 1024 };
 readonly string name;
 readonly ulong original;
 int language = ModTranslations.Of(LanguageDatabase.activeLanguage?.folderName ?? "English");
 bool onlySure = true, onlyVersion;
 readonly Dictionary<ulong, Item> found = new Dictionary<ulong, Item>();
 readonly List<CallResult<SteamUGCQueryCompleted_t>> queries = new List<CallResult<SteamUGCQueryCompleted_t>>();
 int waiting, generation;
 bool failed;
 Item? chosen;
 Vector2 listScroll, textScroll;

 internal ModTranslationWindow(ModMetaData mod) {
  name = mod.Name;
  original = mod.GetPublishedFileId().m_PublishedFileId;
  doCloseX = true; absorbInputAroundWindow = true; closeOnClickedOutside = false;
 }

 public override Vector2 InitialSize => new Vector2(Mathf.Min(1040f, UI.screenWidth - 20f), Mathf.Min(820f, UI.screenHeight - 40f));
 public override void PreOpen() { base.PreOpen(); Ask(); }

 static string T(string key) => CoopUi.T("Translations." + key);

 void Ask() {
  generation++; found.Clear(); chosen = null; failed = false; waiting = 0;
  if (!SteamManager.Initialized) return;
  var word = ModTranslations.Languages[language].Search;
  // Tagged translations of this mod, and untagged ones whose text names the language.
  Query(name, true);
  Query(name + " " + word, false);
  Query(name + " " + word, true);
 }

 void Query(string text, bool tagged) {
  try {
   var app = SteamUtils.GetAppID();
   var query = SteamUGC.CreateQueryAllUGCRequest(EUGCQuery.k_EUGCQuery_RankedByTextSearch, EUGCMatchingUGCType.k_EUGCMatchingUGCType_Items_ReadyToUse, app, app, 1);
   SteamUGC.SetSearchText(query, text.Length > 120 ? text.Substring(0, 120) : text);
   if (tagged) SteamUGC.AddRequiredTag(query, "Translation");
   SteamUGC.SetReturnChildren(query, true);
   SteamUGC.SetReturnLongDescription(query, true);
   var call = SteamUGC.SendQueryUGCRequest(query);
   int asked = generation;
   var answer = CallResult<SteamUGCQueryCompleted_t>.Create((result, broken) => Answered(result, broken, asked));
   answer.Set(call);
   queries.Add(answer);
   waiting++;
  } catch (Exception e) { failed = true; Log.Warning("[RimCoop] The Workshop could not be asked about translations: " + e.Message); }
 }

 void Answered(SteamUGCQueryCompleted_t result, bool broken, int asked) {
  try {
   if (asked != generation) return;
   waiting = Math.Max(0, waiting - 1);
   if (broken || result.m_eResult != EResult.k_EResultOK) { failed = true; return; }
   for (uint i = 0; i < result.m_unNumResultsReturned; i++) {
    if (!SteamUGC.GetQueryUGCResult(result.m_handle, i, out var d) || d.m_eResult != EResult.k_EResultOK) continue;
    ulong id = d.m_nPublishedFileId.m_PublishedFileId;
    if (id == original || found.ContainsKey(id)) continue;
    var item = new Item { Id = id, Title = Plain(d.m_rgchTitle), Description = Plain(d.m_rgchDescription), Tags = d.m_rgchTags ?? "" };
    var children = new PublishedFileId_t[d.m_unNumChildren];
    if (original != 0 && children.Length > 0 && SteamUGC.GetQueryUGCChildren(result.m_handle, i, children, (uint)children.Length))
     item.Requires = children.Any(c => c.m_PublishedFileId == original);
    if (SteamUGC.GetQueryUGCPreviewURL(result.m_handle, i, out var url, 1024)) item.PreviewUrl = url;
    SteamUGC.GetQueryUGCStatistic(result.m_handle, i, EItemStatistic.k_EItemStatistic_NumSubscriptions, out item.Subscribers);
    found[id] = item;
   }
  } finally { SteamUGC.ReleaseQueryUGCRequest(result.m_handle); }
 }

 static string Plain(string? text) {
  if (string.IsNullOrEmpty(text)) return "";
  text = Regex.Replace(text, @"\[img[^\]]*\].*?\[/img\]", "", RegexOptions.IgnoreCase | RegexOptions.Singleline);
  text = Regex.Replace(text, @"\[/?(\*|h\d|b|i|u|s|url|list|olist|code|quote|noparse|strike|spoiler|hr|table|tr|td|th|previewyoutube)(=[^\]]*)?\]", "", RegexOptions.IgnoreCase);
  text = Regex.Replace(text, @"<[^<>\n]{1,100}>", "");
  text = Regex.Replace(text.Replace("\r", ""), "\n{3,}", "\n\n").Trim();
  return text.Length > 8000 ? text.Substring(0, 8000) + "…" : text;
 }

 static bool Subscribed(ulong id) => (SteamUGC.GetItemState(new PublishedFileId_t(id)) & (uint)EItemState.k_EItemStateSubscribed) != 0;
 static string Version => VersionControl.CurrentMajor + "." + VersionControl.CurrentMinor;
 static bool ForThisGame(Item i) => i.Tags.Split(',').Any(t => t.Trim() == Version);

 List<Item> Shown() {
  var speech = ModTranslations.Languages[language];
  return found.Values
   .Where(i => ModTranslations.Speaks(speech, i.Title, i.Description))
   .Where(i => !onlySure || i.Requires || ModTranslations.Names(i.Title, name))
   .Where(i => !onlyVersion || ForThisGame(i))
   .OrderByDescending(i => i.Requires).ThenByDescending(i => ModTranslations.Names(i.Title, name)).ThenByDescending(i => i.Subscribers).ToList();
 }

 public override void DoWindowContents(Rect rect) {
  var color = GUI.color;
  Text.Font = GameFont.Medium;
  var title = CoopUi.T("Translations.Title", name);
  Widgets.Label(new Rect(rect.x, rect.y, rect.width - 40f, 34f), title.Truncate(rect.width - 40f));
  Text.Font = GameFont.Small;

  float x = rect.x, top = rect.y + 42f;
  if (Widgets.ButtonText(new Rect(x, top, 200f, 32f), CoopUi.T("Translations.Language", ModTranslations.Languages[language].Name)))
   Find.WindowStack.Add(new FloatMenu(Enumerable.Range(0, ModTranslations.Languages.Length)
    .Select(n => new FloatMenuOption(ModTranslations.Languages[n].Name, () => { language = n; Ask(); })).ToList()));
  Widgets.CheckboxLabeled(new Rect(x + 216f, top + 4f, 290f, 26f), T("OnlySure"), ref onlySure);
  Widgets.CheckboxLabeled(new Rect(x + 530f, top + 4f, 200f, 26f), CoopUi.T("Translations.OnlyVersion", Version), ref onlyVersion);

  var shown = Shown();
  GUI.color = CoopUi.Subtle;
  Widgets.Label(new Rect(rect.x, top + 40f, rect.width, 24f),
   !SteamManager.Initialized ? T("NoSteam") : waiting > 0 ? T("Loading") : shown.Count == 0 ? failed ? T("Failed") : T("None") : CoopUi.T("Translations.Count", shown.Count.ToString()));
  GUI.color = color;

  float body = top + 68f;
  var list = new Rect(rect.x, body, Mathf.Round(rect.width * 0.5f), rect.yMax - body);
  var details = new Rect(list.xMax + 12f, body, rect.width - list.width - 12f, list.height);
  const float row = 76f;
  var view = new Rect(0f, 0f, list.width - 16f, shown.Count * row);
  Widgets.BeginScrollView(list, ref listScroll, view);
  for (int n = 0; n < shown.Count; n++) {
   var r = new Rect(0f, n * row, view.width, row - 4f);
   if (r.yMax < listScroll.y || r.y > listScroll.y + list.height) continue;
   var item = shown[n];
   CoopUi.Panel(r);
   if (item == chosen) Widgets.DrawHighlightSelected(r);
   Picture(new Rect(r.x + 4f, r.y + 4f, 96f, r.height - 8f), item);
   var wrap = Text.WordWrap; Text.WordWrap = false;
   float left = r.x + 108f, width = r.xMax - left - 6f;
   Widgets.Label(new Rect(left, r.y + 10f, width, 24f), item.Title.Truncate(width));
   var line = (item.Requires ? T("Requires") : ModTranslations.Names(item.Title, name) ? T("ByName") : T("Similar")) + " · " + CoopUi.T("Translations.Subscribers", item.Subscribers.ToString("N0"));
   if (Subscribed(item.Id)) line = T("Subscribed") + " · " + line;
   GUI.color = CoopUi.Subtle;
   Widgets.Label(new Rect(left, r.y + 38f, width, 24f), line.Truncate(width));
   GUI.color = color; Text.WordWrap = wrap;
   Widgets.DrawHighlightIfMouseover(r);
   if (Widgets.ButtonInvisible(r)) { chosen = item; textScroll = Vector2.zero; }
  }
  Widgets.EndScrollView();

  CoopUi.Panel(details);
  if (chosen == null) return;
  var inner = details.ContractedBy(10f);
  float high = Mathf.Min(220f, inner.height * 0.32f);
  Picture(new Rect(inner.x, inner.y, inner.width, high), chosen);
  float y = inner.y + high + 8f;
  float h = Text.CalcHeight(chosen.Title, inner.width);
  Widgets.Label(new Rect(inner.x, y, inner.width, h), chosen.Title);
  y += h + 6f;
  float half = (inner.width - 8f) / 2f;
  var first = new Rect(inner.x, y, half, 32f);
  if (Subscribed(chosen.Id)) Widgets.Label(first, T("Subscribed"));
  else if (Widgets.ButtonText(first, T("Subscribe"))) {
   SteamUGC.SubscribeItem(new PublishedFileId_t(chosen.Id));
   Messages.Message(T("WillAppear"), MessageTypeDefOf.NeutralEvent, false);
  }
  if (Widgets.ButtonText(new Rect(inner.x + half + 8f, y, half, 32f), T("Page"))) Application.OpenURL("steam://url/CommunityFilePage/" + chosen.Id);
  y += 40f;
  var area = new Rect(inner.x, y, inner.width, inner.yMax - y);
  float text = Text.CalcHeight(chosen.Description, area.width - 16f);
  Widgets.BeginScrollView(area, ref textScroll, new Rect(0f, 0f, area.width - 16f, text));
  Widgets.Label(new Rect(0f, 0f, area.width - 16f, text), chosen.Description);
  Widgets.EndScrollView();
 }

 void Picture(Rect r, Item item) {
  Widgets.DrawBoxSolid(r, new Color(0f, 0f, 0f, 0.35f));
  if (item.Preview != null) { GUI.DrawTexture(r, item.Preview, ScaleMode.ScaleToFit); return; }
  if (item.PreviewDone || !item.PreviewUrl.StartsWith("https://", StringComparison.Ordinal)) return;
  if (item.Loading == null) {
   if (found.Values.Count(i => i.Loading != null) < 4) item.Loading = web.GetByteArrayAsync(item.PreviewUrl);
   return;
  }
  if (!item.Loading.IsCompleted || Event.current.type != EventType.Repaint) return;
  item.PreviewDone = true;
  if (item.Loading.Status == TaskStatus.RanToCompletion) {
   var texture = new Texture2D(2, 2);
   if (texture.LoadImage(item.Loading.Result)) item.Preview = texture; else UnityEngine.Object.Destroy(texture);
  } else item.Loading.Exception?.Handle(_ => true);
  item.Loading = null;
 }

 public override void PostClose() {
  base.PostClose();
  generation++;
  foreach (var item in found.Values) if (item.Preview != null) UnityEngine.Object.Destroy(item.Preview);
 }
}
}
