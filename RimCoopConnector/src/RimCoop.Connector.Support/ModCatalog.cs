using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using RimCoop.Core;
using RimWorld;
using Steamworks;
using UnityEngine;
using Verse;
using Verse.Steam;

namespace RimCoop {
/// <summary>One mod of the catalog: RimCoop's own verdict and note, plus what the Workshop says about it.</summary>
internal sealed class CatalogItem {
 internal ModCompatEntry Entry = null!;
 internal ulong Id;
 internal string Title = "", Description = "", PreviewUrl = "", Tags = "";
 internal ulong Subscribers;
 internal Texture2D? Preview;
 internal Task<byte[]>? Loading;
 internal bool PreviewDone;
 internal string Name => Title.Length > 0 ? Title : Entry.Name.Length > 0 ? Entry.Name : Entry.PackageId;
 /// <summary>The Workshop page names its game versions in tags; unknown tags say nothing.</summary>
 internal bool ForThisGame => Tags.Length == 0 || Tags.Split(',').Any(t => t.Trim() == VersionControl.CurrentMajor + "." + VersionControl.CurrentMinor);
}

/// <summary>
/// The mods RimCoop's compatibility list marks as working, in the full or with limits. Titles, descriptions,
/// pictures and subscriber numbers come from the Workshop when Steam is running; without it the list still shows
/// the names and RimCoop's notes.
/// </summary>
internal static class CatalogData {
 static List<CatalogItem>? items;
 static readonly List<CallResult<SteamUGCQueryCompleted_t>> queries = new List<CallResult<SteamUGCQueryCompleted_t>>();
 static readonly HttpClient web = new HttpClient { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 8 * 1024 * 1024 };
 static int waiting;
 // What the Workshop lists as required by a mod, and the names of everything it has answered about.
 static readonly Dictionary<ulong, ulong[]> required = new Dictionary<ulong, ulong[]>();
 static readonly Dictionary<ulong, string> titles = new Dictionary<ulong, string>();
 // The mods of the subscription in progress, and those among them whose requirements are still asked for.
 static readonly HashSet<ulong> taken = new HashSet<ulong>(), awaited = new HashSet<ulong>();
 internal static bool Failed;
 internal static bool Waiting => waiting > 0;

 internal static List<CatalogItem> Items {
  get {
   if (items != null) return items;
   items = new List<CatalogItem>();
   foreach (var entry in ModCompatBook.Table.Entries) {
    if (entry.Status != ModCompatStatus.Native && entry.Status != ModCompatStatus.Limited && entry.Status != ModCompatStatus.CodeOnly) continue;
    if (ulong.TryParse(entry.SteamId, out var id) && id != 0) items.Add(new CatalogItem { Entry = entry, Id = id });
   }
   items.Sort((a, b) => string.Compare(a.Entry.Name, b.Entry.Name, StringComparison.OrdinalIgnoreCase));
   return items;
  }
 }

 /// <summary>Asks the Workshop about the mods it has not answered for yet.</summary>
 internal static void Ask() {
  if (!SteamManager.Initialized || waiting > 0) return;
  Failed = false;
  Query(Items.Where(i => i.Title.Length == 0).Select(i => i.Id).ToList());
 }

 /// <summary>Details of the given mods, 50 at a time (Steam's limit).</summary>
 static void Query(List<ulong> ids) {
  try {
   for (int from = 0; from < ids.Count; from += 50) {
    var batch = ids.Skip(from).Take(50).Select(id => new PublishedFileId_t(id)).ToArray();
    var query = SteamUGC.CreateQueryUGCDetailsRequest(batch, (uint)batch.Length);
    SteamUGC.SetReturnLongDescription(query, true);
    SteamUGC.SetReturnChildren(query, true);
    SteamUGC.SetLanguage(query, LanguageDatabase.activeLanguage?.folderName.StartsWith("Russian") == true ? "russian" : "english");
    var call = SteamUGC.SendQueryUGCRequest(query);
    var answer = CallResult<SteamUGCQueryCompleted_t>.Create(Answered);
    answer.Set(call);
    queries.Add(answer);
    waiting++;
   }
  } catch (Exception e) { Failed = true; Log.Warning("[RimCoop] Mod catalog: the Workshop could not be asked: " + e.Message); }
 }

 /// <summary>Subscribes to a mod and to everything it requires, and what those require.</summary>
 internal static void Subscribe(ulong id) {
  if (!SteamManager.Initialized) return;
  if (awaited.Count == 0) taken.Clear();
  Take(id, false);
 }

 static void Take(ulong id, bool dependency) {
  if (!taken.Add(id)) return;
  var file = new PublishedFileId_t(id);
  if ((SteamUGC.GetItemState(file) & (uint)EItemState.k_EItemStateSubscribed) == 0) {
   SteamUGC.SubscribeItem(file);
   if (dependency && titles.ContainsKey(id)) Told(id);
  }
  if (required.TryGetValue(id, out var more)) { foreach (var next in more) Take(next, true); return; }
  awaited.Add(id);
  Query(new List<ulong> { id });
 }

 static void Told(ulong id) => Messages.Message(CoopUi.T("Catalog.AlsoSubscribed", titles[id]), MessageTypeDefOf.NeutralEvent, false);

 /// <summary>The Workshop mods a mod requires that this computer is not subscribed to.</summary>
 internal static List<ulong> Missing(ulong id) =>
  SteamManager.Initialized && required.TryGetValue(id, out var more)
   ? more.Where(m => (SteamUGC.GetItemState(new PublishedFileId_t(m)) & (uint)EItemState.k_EItemStateSubscribed) == 0).ToList()
   : new List<ulong>();

 static void Answered(SteamUGCQueryCompleted_t result, bool ioFailure) {
  waiting = Math.Max(0, waiting - 1);
  try {
   if (ioFailure || result.m_eResult != EResult.k_EResultOK) { Failed = true; awaited.Clear(); return; }
   for (uint i = 0; i < result.m_unNumResultsReturned; i++) {
    if (!SteamUGC.GetQueryUGCResult(result.m_handle, i, out var d) || d.m_eResult != EResult.k_EResultOK) continue;
    ulong id = d.m_nPublishedFileId.m_PublishedFileId;
    titles[id] = Plain(d.m_rgchTitle);
    var children = new PublishedFileId_t[d.m_unNumChildren];
    if (children.Length == 0 || SteamUGC.GetQueryUGCChildren(result.m_handle, i, children, (uint)children.Length))
     required[id] = children.Select(c => c.m_PublishedFileId).ToArray();
    // A requirement asked for during a subscription: name it and follow its own requirements.
    if (awaited.Remove(id)) {
     var item0 = Items.FirstOrDefault(x => x.Id == id);
     if (item0 == null) Told(id);
     if (required.TryGetValue(id, out var more)) foreach (var next in more) Take(next, true);
    }
    var item = Items.FirstOrDefault(x => x.Id == id);
    if (item == null) continue;
    item.Title = Plain(d.m_rgchTitle);
    item.Description = Plain(d.m_rgchDescription);
    item.Tags = d.m_rgchTags ?? "";
    if (SteamUGC.GetQueryUGCPreviewURL(result.m_handle, i, out var url, 1024)) item.PreviewUrl = url;
    if (SteamUGC.GetQueryUGCStatistic(result.m_handle, i, EItemStatistic.k_EItemStatistic_NumSubscriptions, out ulong subscribers)) item.Subscribers = subscribers;
   }
  } finally {
   SteamUGC.ReleaseQueryUGCRequest(result.m_handle);
   // Nothing is being asked any more: an ID the Workshop gave no row for must not stay awaited and block a new subscription.
   if (waiting == 0) awaited.Clear();
  }
 }

 /// <summary>Workshop text without its BBCode and without tags the game's labels would read as formatting.</summary>
 static string Plain(string? text) {
  if (string.IsNullOrEmpty(text)) return "";
  text = Regex.Replace(text, @"\[img[^\]]*\].*?\[/img\]", "", RegexOptions.IgnoreCase | RegexOptions.Singleline);
  text = Regex.Replace(text, @"\[\*\]", "• ");
  text = Regex.Replace(text, @"\[/?(h\d|b|i|u|s|url|list|olist|code|quote|noparse|strike|spoiler|hr|table|tr|td|th|previewyoutube)(=[^\]]*)?\]", "", RegexOptions.IgnoreCase);
  text = Regex.Replace(text, @"<[^<>\n]{1,100}>", "");
  text = Regex.Replace(text.Replace("\r", ""), "\n{3,}", "\n\n").Trim();
  return text.Length > 12000 ? text.Substring(0, 12000) + "…" : text;
 }

 /// <summary>Called for the pictures on screen: starts a download and turns a finished one into a texture.</summary>
 internal static void NeedPreview(CatalogItem item) {
  if (item.PreviewDone || !item.PreviewUrl.StartsWith("https://", StringComparison.Ordinal)) return;
  if (item.Loading == null) {
   if (Items.Count(i => i.Loading != null && !i.PreviewDone) < 4) item.Loading = web.GetByteArrayAsync(item.PreviewUrl);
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
}

/// <summary>The catalog window: cards of the mods on the left, the chosen mod in full on the right.</summary>
internal sealed class ModCatalogWindow : Window {
 const float CardWidth = 196f, CardHeight = 184f, Gap = 8f;
 static string search = "";
 static int tab;
 static CatalogItem? chosen;
 Vector2 listScroll, textScroll;
 // The answers to the search, made again when the search or the Workshop's texts change.
 readonly Dictionary<CatalogItem, ModSearchHit> hits = new Dictionary<CatalogItem, ModSearchHit>();
 readonly Dictionary<CatalogItem, ModSearchDoc> docs = new Dictionary<CatalogItem, ModSearchDoc>();
 List<ModMetaData> installed = new List<ModMetaData>();
 float installedAt = -10f;

 internal ModCatalogWindow() { doCloseX = true; absorbInputAroundWindow = true; closeOnClickedOutside = false; }

 public override Vector2 InitialSize => new Vector2(Mathf.Min(1160f, UI.screenWidth - 20f), Mathf.Min(880f, UI.screenHeight - 40f));

 public override void PreOpen() { base.PreOpen(); CatalogData.Ask(); }

 static string T(string key) => CoopUi.T(key);

 ModMetaData? Installed(CatalogItem item) =>
  installed.FirstOrDefault(m => m.GetPublishedFileId().m_PublishedFileId == item.Id) ??
  installed.FirstOrDefault(m => string.Equals(m.PackageIdNonUnique, item.Entry.PackageId, StringComparison.OrdinalIgnoreCase));

 static uint State(CatalogItem item) => SteamManager.Initialized ? SteamUGC.GetItemState(new PublishedFileId_t(item.Id)) : 0u;
 static bool Has(uint state, EItemState flag) => (state & (uint)flag) != 0;

 public override void DoWindowContents(Rect rect) {
  // The Workshop adds and removes mods while the window is open.
  if (Time.realtimeSinceStartup - installedAt > 1f) { docs.Clear(); installedAt = Time.realtimeSinceStartup; installed = ModLister.AllInstalledMods.ToList(); }

  Text.Font = GameFont.Medium;
  Widgets.Label(new Rect(rect.x, rect.y, rect.width - 40f, 32f), T("Catalog.Title"));
  Text.Font = GameFont.Small;
  GUI.color = CoopUi.Subtle;
  string note = !SteamManager.Initialized ? T("Catalog.NoSteam") : CatalogData.Waiting ? T("Catalog.Loading") : CatalogData.Failed ? T("Catalog.Failed") : T("Catalog.Honest");
  Widgets.Label(new Rect(rect.x, rect.y + 32f, rect.width, 44f), note);
  GUI.color = Color.white;

  float top = rect.y + 80f;
  float detailsWidth = Mathf.Clamp(rect.width * 0.38f, 340f, 440f);
  var list = new Rect(rect.x, top, rect.width - detailsWidth - 12f, rect.yMax - top);
  var details = new Rect(list.xMax + 12f, top, detailsWidth, list.height);

  var all = CatalogData.Items;
  bool Fits(CatalogItem i, int t) => t == 0 || t == 1 && i.Entry.Status == ModCompatStatus.Native || t == 2 && i.Entry.Status != ModCompatStatus.Native || t == 3 && Installed(i) != null;
  var labels = new[] { "Catalog.All", "Catalog.Full", "Catalog.Limited", "Catalog.Installed" }.Select((k, t) => T(k) + " (" + all.Count(i => Fits(i, t)) + ")").ToArray();
  int clicked = CoopUi.Tabs(new Rect(list.x, list.y, list.width, 32f), labels, tab);
  if (clicked >= 0) { tab = clicked; listScroll = Vector2.zero; }

  var field = new Rect(list.x, list.y + 40f, list.width, 28f);
  string typed = Widgets.TextField(field, search);
  if (typed != search) { search = typed; listScroll = Vector2.zero; }
  if (search.Length == 0) { GUI.color = CoopUi.Subtle; Widgets.Label(new Rect(field.x + 8f, field.y + 3f, field.width, 24f), T("Catalog.Search")); GUI.color = Color.white; }

  var query = new ModSearch(search);
  hits.Clear();
  bool Answers(CatalogItem i) {
   if (query.Empty) return true;
   if (!docs.TryGetValue(i, out var doc)) {
    var own = Installed(i);
    docs[i] = doc = new ModSearchDoc(i.Name + " " + i.Entry.Name, own?.AuthorsString, i.Entry.PackageId, i.Description.Length > 0 ? i.Description : own?.Description);
   }
   if (!query.Match(doc, out var hit)) return false;
   if (hit.Fields != ModSearchField.None) hits[i] = hit;
   return true;
  }
  var shown = all.Where(i => Fits(i, tab) && Answers(i)).OrderByDescending(i => hits.TryGetValue(i, out var h) ? h.Score : 0).ToList();
  DrawCards(new Rect(list.x, list.y + 76f, list.width, list.height - 76f), shown);

  CoopUi.Panel(details);
  if (chosen != null) DrawDetails(details.ContractedBy(10f), chosen);
  else {
   Text.Anchor = TextAnchor.MiddleCenter; GUI.color = CoopUi.Subtle;
   Widgets.Label(details.ContractedBy(20f), T("Catalog.Choose"));
   GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft;
  }
 }

 void DrawCards(Rect area, List<CatalogItem> shown) {
  int columns = Math.Max(1, (int)((area.width - 16f + Gap) / (CardWidth + Gap)));
  float width = (area.width - 16f - Gap * (columns - 1)) / columns;
  var view = new Rect(0f, 0f, area.width - 16f, Mathf.Ceil(shown.Count / (float)columns) * (CardHeight + Gap));
  Widgets.BeginScrollView(area, ref listScroll, view);
  for (int n = 0; n < shown.Count; n++) {
   var card = new Rect(n % columns * (width + Gap), n / columns * (CardHeight + Gap), width, CardHeight);
   if (card.yMax < listScroll.y || card.y > listScroll.y + area.height) continue;
   DrawCard(card, shown[n]);
  }
  Widgets.EndScrollView();
 }

 void DrawCard(Rect r, CatalogItem item) {
  CoopUi.Panel(r);
  if (item == chosen) { GUI.color = CoopUi.Accent; Widgets.DrawBox(r, 2); GUI.color = Color.white; }
  DrawPicture(new Rect(r.x + 4f, r.y + 4f, r.width - 8f, 108f), item);
  var wrap = Text.WordWrap; Text.WordWrap = false;
  Widgets.Label(new Rect(r.x + 8f, r.y + 116f, r.width - 16f, 24f), item.Name.Truncate(r.width - 16f));
  GUI.color = ModCompatBook.ColorOf(item.Entry.Status);
  Widgets.Label(new Rect(r.x + 8f, r.y + 138f, r.width - 16f, 22f), T(item.Entry.Status == ModCompatStatus.Native ? "Catalog.CardFull" : item.Entry.Status == ModCompatStatus.CodeOnly ? "Catalog.CardCodeOnly" : "Catalog.CardLimited").Truncate(r.width - 16f));
  var mod = Installed(item);
  string line = !item.ForThisGame ? CoopUi.T("Catalog.OtherVersion", VersionControl.CurrentMajor + "." + VersionControl.CurrentMinor)
   : mod != null ? T(mod.Active ? "Catalog.IsActive" : "Catalog.IsInstalled")
   : Has(State(item), EItemState.k_EItemStateSubscribed) ? T("Catalog.Downloading")
   : item.Subscribers > 0 ? CoopUi.T("Catalog.Subscribers", item.Subscribers.ToString("N0")) : "";
  GUI.color = !item.ForThisGame ? CoopUi.Warn : CoopUi.Subtle;
  if (hits.TryGetValue(item, out var found)) {
   line = (found.Inexact ? "≈ " : "") + CoopUi.T("ModList.FoundBy", ModManager.FieldNames(found.Fields));
   GUI.color = CoopUi.Accent;
   TooltipHandler.TipRegion(r, found.Snippet.Length > 0 ? line + "\n\n" + found.Snippet : line);
  }
  Widgets.Label(new Rect(r.x + 8f, r.y + 159f, r.width - 16f, 22f), line.Truncate(r.width - 16f));
  GUI.color = Color.white; Text.WordWrap = wrap;
  Widgets.DrawHighlightIfMouseover(r);
  if (Widgets.ButtonInvisible(r)) { chosen = item; textScroll = Vector2.zero; CoopUi.Click(); }
 }

 void DrawPicture(Rect r, CatalogItem item) {
  CatalogData.NeedPreview(item);
  var picture = item.Preview != null ? item.Preview : Installed(item)?.PreviewImage;
  Widgets.DrawBoxSolid(r, new Color(0f, 0f, 0f, 0.35f));
  if (picture != null) GUI.DrawTexture(r, picture, ScaleMode.ScaleToFit);
 }

 /// <summary>
 /// Turns a mod on together with what it requires. A requirement that is not installed is subscribed to. When
 /// something else had to be turned on, the list is put in order as the "sort mods" button would.
 /// </summary>
 void Enable(ModMetaData mod) {
  var seen = new HashSet<ModMetaData>();
  bool added = false;
  void With(ModMetaData one) {
   if (!seen.Add(one)) return;
   one.Active = true;
   foreach (var need in one.Dependencies) {
    if (need.IsSatisfied) continue;
    // Another installed mod may stand in for the required one (alternativePackageIds).
    var found = new[] { need.packageId }.Concat(need.alternativePackageIds ?? Enumerable.Empty<string>())
     .Select(pid => installed.FirstOrDefault(m => string.Equals(m.PackageIdNonUnique, pid, StringComparison.OrdinalIgnoreCase)))
     .FirstOrDefault(m => m != null);
    if (found != null) { added = true; With(found); continue; }
    var url = Regex.Match(need.steamWorkshopUrl ?? "", @"(?:id=|CommunityFilePage/)(\d+)");
    if (url.Success && ulong.TryParse(url.Groups[1].Value, out var id) && SteamManager.Initialized) {
     CatalogData.Subscribe(id);
     Messages.Message(CoopUi.T("Catalog.Downloads", need.displayName ?? need.packageId), MessageTypeDefOf.CautionInput, false);
    } else Messages.Message(CoopUi.T("Catalog.NotInstalled", need.displayName ?? need.packageId), MessageTypeDefOf.RejectInput, false);
   }
  }
  With(mod);
  if (added) ModsConfig.TrySortMods();
 }

 void DrawDetails(Rect r, CatalogItem item) {
  var mod = Installed(item);
  uint state = State(item);
  bool subscribed = Has(state, EItemState.k_EItemStateSubscribed);

  float y = r.y;
  DrawPicture(new Rect(r.x, y, r.width, Mathf.Min(210f, r.height * 0.28f)), item);
  y += Mathf.Min(210f, r.height * 0.28f) + 8f;
  Text.Font = GameFont.Medium;
  float h = Text.CalcHeight(item.Name, r.width);
  Widgets.Label(new Rect(r.x, y, r.width, h), item.Name);
  y += h + 2f;
  Text.Font = GameFont.Small;
  if (item.Subscribers > 0) y += CoopUi.Hint(new Rect(r.x, y, r.width, 24f), CoopUi.T("Catalog.Subscribers", item.Subscribers.ToString("N0")));

  float half = (r.width - 8f) / 2f;
  var first = new Rect(r.x, y + 4f, half, 32f);
  var second = new Rect(r.x + half + 8f, y + 4f, half, 32f);
  // RimCoop cannot run without Harmony, so the catalog does not offer to remove or turn it off.
  bool needed = string.Equals(item.Entry.PackageId, "brrainz.harmony", StringComparison.OrdinalIgnoreCase);
  if (subscribed && !needed) {
   if (CoopUi.DangerButton(first, T("Catalog.Unsubscribe"))) {
    var id = new PublishedFileId_t(item.Id);
    Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(CoopUi.T("Catalog.UnsubscribeConfirm", item.Name), () => { SteamUGC.UnsubscribeItem(id); installedAt = -10f; }, true));
   }
  } else if (mod == null && SteamManager.Initialized) {
   if (CoopUi.PrimaryButton(first, T("Catalog.Subscribe"))) CatalogData.Subscribe(item.Id);
  } else CoopUi.SecondaryButton(first, T(mod != null || subscribed ? "Catalog.IsInstalled" : "Catalog.Subscribe"), false);
  if (CoopUi.SecondaryButton(second, T("Catalog.OpenPage")))
   Application.OpenURL(SteamManager.Initialized ? "steam://url/CommunityFilePage/" + item.Id : "https://steamcommunity.com/sharedfiles/filedetails/?id=" + item.Id);
  y = first.yMax + 6f;
  // Subscribed or installed, but something it needs is not: offer to fetch it.
  var missing = (subscribed || mod != null) ? CatalogData.Missing(item.Id) : new List<ulong>();
  if (missing.Count > 0) {
   var fetch = new Rect(r.x, y, r.width, 32f);
   if (CoopUi.PrimaryButton(fetch, CoopUi.T("Catalog.FetchRequired", missing.Count.ToString()))) { foreach (var need in missing) CatalogData.Subscribe(need); }
   y = fetch.yMax + 6f;
  }
  if (mod != null && !needed) {
   var toggle = new Rect(r.x, y, r.width, 32f);
   if (CoopUi.SecondaryButton(toggle, T(mod.Active ? "Catalog.Disable" : "Catalog.Enable"))) {
    if (mod.Active) mod.Active = false; else Enable(mod);
   }
   TooltipHandler.TipRegion(toggle, T("Catalog.EnableTip"));
   y = toggle.yMax + 6f;
  }

  // RimCoop's verdict, the note and the Workshop description scroll together.
  var area = new Rect(r.x, y, r.width, r.yMax - y);
  float width = area.width - 16f;
  string verdict = T("ModCompat.Status." + item.Entry.Status);
  if (!item.ForThisGame) verdict += "\n" + CoopUi.T("Catalog.OtherVersion", VersionControl.CurrentMajor + "." + VersionControl.CurrentMinor);
  string compat = item.Entry.Note(Session.LanguageName(LanguageDatabase.activeLanguage?.folderName ?? "English"));
  string text = item.Description.Length > 0 ? item.Description : mod?.Description ?? T("Catalog.NoDescription");
  float a = Text.CalcHeight(verdict, width), b = Text.CalcHeight(compat, width), c = Text.CalcHeight(text, width);
  Widgets.BeginScrollView(area, ref textScroll, new Rect(0f, 0f, width, a + b + c + 24f));
  GUI.color = ModCompatBook.ColorOf(item.Entry.Status);
  Widgets.Label(new Rect(0f, 0f, width, a), verdict);
  GUI.color = CoopUi.Subtle;
  Widgets.Label(new Rect(0f, a + 4f, width, b), compat);
  Widgets.DrawLineHorizontal(0f, a + b + 12f, width);
  GUI.color = Color.white;
  Widgets.Label(new Rect(0f, a + b + 20f, width, c), text);
  Widgets.EndScrollView();
 }
}
}
