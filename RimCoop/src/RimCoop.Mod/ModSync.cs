using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RimCoop.Core;
using RimWorld;
using Steamworks;
using UnityEngine;
using Verse;
using Verse.Steam;

namespace RimCoop {
/// <summary>
/// Joining a host with other mods. The host refuses the join with its mod list attached; the guest
/// sees, in plain words, which mods are missing, which are extra, which have another version and which
/// settings differ, and can make its own list the same as the host's in one go: missing Workshop mods
/// are subscribed and downloaded, outdated ones updated, the active list and its order set like the
/// host's, the host's mod settings written, and the game restarts and joins the host again by itself.
/// </summary>
public static partial class Session {
 /// <summary>This computer's mod list, built with the compatibility fingerprint.</summary>
 internal static ModListInfo? LocalModList;
 /// <summary>The last refusal from a host, and for a mod refusal the host's list and what differs.</summary>
 internal static JoinRefusedException? Refusal;
 internal static ModListInfo? HostModList;
 internal static ModListReport? ModDiff;

 /// <summary>Builds <see cref="LocalModList"/> from the fingerprint's report ("mod id N files HASH", "settings key HASH").</summary>
 static void BuildModList(List<string> report, List<KeyValuePair<string, string>> settingsFiles, List<KeyValuePair<string, string>> values) {
  var info = new ModListInfo { Game = VersionControl.CurrentVersionString, RimCoop = OwnVersion() };
  var files = new Dictionary<string, string>(StringComparer.Ordinal);
  var settingHashes = new Dictionary<string, string>(StringComparer.Ordinal);
  foreach (var line in report) {
   var p = line.Split(' ');
   if (p.Length >= 3 && p[0] == "mod") files[p[1]] = string.Join(" ", p.Skip(2));
   else if (p.Length >= 3 && p[0] == "settings") settingHashes[p[1]] = p[2];
  }
  foreach (var pack in LoadedModManager.RunningModsListForReading) {
   if (ModListDiff.Ignored(pack.PackageId)) continue;
   var meta = pack.ModMetaData;
   ulong workshop = 0;
   try { var id = meta?.GetPublishedFileId() ?? PublishedFileId_t.Invalid; if (id != PublishedFileId_t.Invalid && id.m_PublishedFileId != 0) workshop = id.m_PublishedFileId; } catch { }
   info.Mods.Add(new ModEntry {
    Id = pack.PackageId, Name = pack.Name ?? pack.PackageId, Version = meta?.ModVersion ?? "", Workshop = workshop,
    Official = pack.IsOfficialMod || pack.PackageId.StartsWith("ludeon.rimworld", StringComparison.OrdinalIgnoreCase),
    Files = files.TryGetValue(pack.PackageId, out var f) ? f : "",
   });
  }
  foreach (var s in settingsFiles) {
   if (!settingHashes.TryGetValue(s.Key, out var hash)) continue;
   string content = "";
   try { var fi = new FileInfo(s.Value); if (fi.Exists && fi.Length <= 8 * 1024 * 1024) {
     // Keys and passwords are cut out here: nothing that leaves this computer is made from the whole file.
     var cut = new List<string>();
     var bytes = SecretSettings.Strip(File.ReadAllBytes(s.Value), cut);
     if (bytes != null) content = Convert.ToBase64String(bytes);
     if (bytes == null) CoopLog.Write("NET", "Mod settings \"" + s.Key + "\" cannot be read and seem to hold a key: not sent to other players.");
     else if (cut.Count > 0) CoopLog.Write("NET", "Mod settings \"" + s.Key + "\": these keys, passwords or folder paths are not sent to other players: " + string.Join(", ", cut.Distinct()) + ".");
    } } catch { }
   info.Settings.Add(new ModSettingsFile { Key = s.Key, Hash = hash, Content = content });
  }
  info.Values.AddRange(values);
  LocalModList = info;
  try { Wire.LocalModList = ModListWire.Encode(info); } catch { Wire.LocalModList = Array.Empty<byte>(); }
 }

 internal static string OwnVersion() {
  try { return LoadedModManager.RunningModsListForReading.FirstOrDefault(m => m.PackageId.StartsWith(ModListDiff.RimCoopId, StringComparison.OrdinalIgnoreCase))?.ModMetaData?.ModVersion ?? ""; } catch { return ""; }
 }

 /// <summary>A refusal in this player's words (and language).</summary>
 static string ExplainRefusal(JoinRefusedException e) {
  Refusal = e; HostModList = null; ModDiff = null;
  switch (e.Code) {
   case Wire.RefuseCode: return CoopUi.T(string.IsNullOrEmpty(joinTarget?.Token) ? "Refused.NeedCode" : "Refused.Code");
   case Wire.RefuseDeclined: return CoopUi.T("Refused.Declined");
   case Wire.RefuseKicked: return CoopUi.T("Refused.Kicked");
   case Wire.RefuseFull: return CoopUi.T("Refused.Full");
   case Wire.RefuseStopped: return CoopUi.T("Refused.Stopped");
   case Wire.RefuseHostKey: return CoopUi.T("Refused.HostKey");
   case Wire.RefuseProtocol: {
    var p = e.Detail.Split('|');
    string host = p.Length > 1 && p[1].Length > 0 ? p[1] : (p.Length > 0 ? "#" + p[0] : "?");
    string mine = OwnVersion();
    return CoopUi.T("Refused.Protocol", host, mine.Length > 0 ? mine : "#" + Wire.Version);
   }
   case Wire.RefuseMods: {
    try {
     Fingerprint();
     HostModList = e.Extra.Length > 0 ? ModListWire.Decode(e.Extra) : null;
     // A few compressed kilobytes can unpack to many megabytes: what is kept has a limit.
     long unpacked = 0;
     if (HostModList != null) foreach (var frame in e.Settings) {
      try {
       var file = ModListWire.DecodeSettingsFile(frame);
       if ((unpacked += file.Content.Length) > 96L * 1024 * 1024) break;
       var entry = HostModList.Settings.FirstOrDefault(x => x.Key == file.Key && x.Hash == file.Hash);
       if (entry != null) entry.Content = file.Content;
      } catch (Exception x) { Log.Warning("[RimCoop] A settings file of the host could not be read: " + x.Message); }
     }
     if (HostModList != null && LocalModList != null) ModDiff = ModListDiff.Compare(HostModList, LocalModList);
    } catch (Exception x) { Log.Warning("[RimCoop] Could not read the host's mod list: " + x.Message); }
    if (HostModList != null) Log.Message("[RimCoop] Host mods:\n  " + string.Join("\n  ", HostModList.Mods.Select(m => m.Id + " " + m.Files)));
    return ModDiff == null ? CoopUi.T("Refused.ModsUnknown") : ModSummary(ModDiff);
   }
   case Wire.RefuseHandshake: return CoopUi.T("Refused.Handshake");
   default: return e.Detail.Length > 0 ? Localize(e.Detail) : CoopUi.T("Refused.Handshake");
  }
 }

 /// <summary>"Your mods differ from the host's: 3 missing, 1 extra…" for the join tab.</summary>
 internal static string ModSummary(ModListReport d) {
  string joined = ModSummaryParts(d);
  return CoopUi.T("Refused.Mods") + "\n" + joined + ".";
 }

 internal static string ModSummaryParts(ModListReport d) {
  var parts = new List<string>();
  if (d.GameDiffers) parts.Add(CoopUi.T("ModSync.SumGame"));
  if (d.RimCoopDiffers) parts.Add(CoopUi.T("ModSync.SumRimCoop"));
  if (d.Missing.Count > 0) parts.Add(CoopUi.T("ModSync.SumMissing", d.Missing.Count));
  if (d.Extra.Count > 0) parts.Add(CoopUi.T("ModSync.SumExtra", d.Extra.Count));
  if (d.Different.Count > 0) parts.Add(CoopUi.T("ModSync.SumDifferent", d.Different.Count));
  if (d.OrderDiffers) parts.Add(CoopUi.T("ModSync.SumOrder"));
  foreach (var v in d.Values) if (v.Key == ModListDiff.LanguageKey) parts.Add(CoopUi.T("ModSync.SumLanguage", v.Value));
  int settings = d.Settings.Count + d.Values.Count(v => v.Key != ModListDiff.LanguageKey);
  if (settings > 0) parts.Add(CoopUi.T("ModSync.SumSettings", settings));
  if (parts.Count == 0) parts.Add(CoopUi.T("ModSync.SumUnclear"));
  return string.Join("; ", parts);
 }

 /// <summary>Host: tells the host about guests it had to turn away (every frame).</summary>
 static void ReportRefusals() {
  if (server == null) return;
  while (server.Refused.TryDequeue(out var code)) {
   string text = code switch {
    Wire.RefuseCode => CoopUi.T("HostRefused.Code"),
    Wire.RefuseMods => CoopUi.T("HostRefused.Mods"),
    Wire.RefuseProtocol => CoopUi.T("HostRefused.Protocol"),
    Wire.RefuseDeclined => CoopUi.T("HostRefused.Declined"),
    Wire.RefuseKicked => CoopUi.T("HostRefused.Kicked"),
    Wire.RefuseFull => CoopUi.T("HostRefused.Full"),
    Wire.RefuseStopped => CoopUi.T("HostRefused.Stopped"),
    _ => CoopUi.T("HostRefused.Other"),
   };
   string why = "";
   if (code == Wire.RefuseMods && server.RefusedModLists.TryDequeue(out var guestList)) { lastRefusedList = guestList; why = DescribeGuestMods(guestList); }
   if (code == Wire.RefuseMods && why.Length == 0) why = "No details: the guest's mod list did not arrive.";
   Log.Message("[RimCoop] Join refused (" + code + ")." + (why.Length > 0 ? " " + why : ""));
   if (code == Wire.RefuseMods) DiagGuestRefused(code, text, GuestModsPlain(why));
   if (lobbyActive) AddLobbyLine("RimCoop", text);
   else Inform(text);
  }
 }

 static byte[]? lastRefusedList;
 /// <summary>The same facts as the guest sees, in the host's language.</summary>
 static string GuestModsPlain(string fallback) {
  try {
   if (lastRefusedList == null || lastRefusedList.Length == 0 || LocalModList == null) return "";
   var guest = ModListWire.Decode(lastRefusedList);
   var r = ModListDiff.Compare(LocalModList, guest);
   if (r.Same) return CoopUi.T("Diag.GuestSameLists", guest.Game, LocalModList.Game);
   return ModSummaryParts(r) + ".";
  } catch { return ""; }
 }

 /// <summary>For the host's log: how a refused guest's mods differ from the host's, in plain words.</summary>
 static string DescribeGuestMods(byte[] list) {
  if (list.Length == 0) return "The guest did not send its mod list (an older RimCoop).";
  if (LocalModList == null) return "The host's own mod list is not ready, so the guest's list cannot be compared.";
  try {
   var guest = ModListWire.Decode(list);
   var r = ModListDiff.Compare(LocalModList, guest);
   var parts = new List<string>();
   if (r.GameDiffers) parts.Add("game version: host " + LocalModList.Game + ", guest " + guest.Game);
   if (r.RimCoopDiffers) parts.Add("RimCoop files differ (host " + LocalModList.RimCoop + ", guest " + guest.RimCoop + ")");
   if (r.Missing.Count > 0) parts.Add("guest lacks: " + string.Join(", ", r.Missing.Select(m => m.Name + " (" + m.Id + ")")));
   if (r.Extra.Count > 0) parts.Add("guest also has: " + string.Join(", ", r.Extra.Select(m => m.Name + " (" + m.Id + ")")));
   if (r.Different.Count > 0) parts.Add("other files: " + string.Join(", ", r.Different.Select(d => d.host.Name)));
   if (r.OrderDiffers) parts.Add("load order differs");
   if (r.Settings.Count > 0) parts.Add("mod settings differ: " + string.Join(", ", r.Settings));
   if (r.Values.Count > 0) parts.Add("shared settings differ: " + string.Join(", ", r.Values.Select(v => v.Key)));
   return parts.Count > 0 ? "Differences — " + string.Join("; ", parts) + "." : "The lists match, but the compatibility hash does not (guest " + guest.Mods.Count + " mods).";
  } catch (Exception e) { return "Could not read the guest's mod list: " + e.Message; }
 }

 // ---- joining again after the restart ----

 internal static void RememberRejoin(string address, int port, string code) {
  RimCoopSettings.Current.pendingJoin = address + "|" + port + "|" + code;
  RimCoopSettings.Current.Write();
 }

 static bool rejoinChecked;
 /// <summary>In the main menu after a restart for the host's mods: joins the host again by itself.</summary>
 internal static void RejoinAfterRestart() {
  if (rejoinChecked || Current.ProgramState != ProgramState.Entry || LongEventHandler.AnyEventNowOrWaiting) return;
  rejoinChecked = true;
  var pending = RimCoopSettings.Current.pendingJoin;
  if (string.IsNullOrEmpty(pending)) return;
  RimCoopSettings.Current.pendingJoin = "";
  RimCoopSettings.Current.Write();
  var p = pending.Split('|');
  if (p.Length != 3 || !int.TryParse(p[1], out int port)) return;
  Log.Message("[RimCoop] Joining " + p[0] + " again after the restart for the host's mods.");
  try { Find.WindowStack.Add(new CoopMenuWindow(join: true)); Join(p[0], port, p[2]); }
  catch (Exception e) { Log.Warning("[RimCoop] Could not join again: " + e.Message); }
 }

 internal static string? LastJoinAddress => joinTargetAddress;
 static string? joinTargetAddress;
 static int joinTargetPort;
 static string joinTargetCode = "";
 internal static void NoteJoin(string address, int port, string code) { joinTargetAddress = address; joinTargetPort = port; joinTargetCode = code; }
 internal static void RememberLastJoin() { if (joinTargetAddress != null) RememberRejoin(joinTargetAddress, joinTargetPort, joinTargetCode); }
}

/// <summary>The differences from the host's mods, and the button that makes this player's list the same.</summary>
internal sealed class Dialog_ModSync : Window {
 readonly ModListInfo host;
 readonly ModListReport diff;
 Vector2 scroll;
 bool settingsConfirmed;
 // Syncing: Workshop items to download, then the list and settings, then a restart.
 enum Phase { Review, Downloading, Done }
 Phase phase = Phase.Review;
 readonly List<ulong> downloads = new List<ulong>();
 float downloadStarted;
 string problem = "";

 public Dialog_ModSync(ModListInfo host, ModListReport diff) {
  this.host = host; this.diff = diff;
  doCloseX = true; doCloseButton = false; forcePause = true; absorbInputAroundWindow = true; closeOnClickedOutside = false;
 }
 public override Vector2 InitialSize => new Vector2(Math.Min(820f, UI.screenWidth - 40f), Math.Min(760f, UI.screenHeight - 40f));

 static bool Steam => SteamManager.Initialized;
 static ModMetaData? Installed(ModEntry e) {
  var all = ModLister.AllInstalledMods.Where(m => ModListDiff.Normalize(m.PackageId) == ModListDiff.Normalize(e.Id)).ToList();
  if (all.Count == 0) return null;
  // Several copies (a local one and the Workshop one): the Workshop item the host uses, else this player's own.
  return all.FirstOrDefault(m => e.Workshop != 0 && m.OnSteamWorkshop && ItemOf(m) == e.Workshop) ?? all.FirstOrDefault(m => !m.OnSteamWorkshop) ?? all[0];
 }
 static ulong ItemOf(ModMetaData m) => m.GetPublishedFileId().m_PublishedFileId;

 /// <summary>An installed mod is updated only from the item this player already has it from: the host cannot point
 /// an installed mod at another one.</summary>
 static bool MayUpdate(ModEntry e) => e.Workshop != 0 && ModLister.AllInstalledMods.Any(m => ModListDiff.Normalize(m.PackageId) == ModListDiff.Normalize(e.Id) && ItemOf(m) == e.Workshop);
 IEnumerable<ModEntry> Fetched => !Steam ? Enumerable.Empty<ModEntry>() : diff.Missing.Where(e => FixFor(e) == Fix.Download).Concat(diff.Different.Select(d => d.Item1).Where(MayUpdate));

 /// <summary>What the sync does for a missing mod: enable it, download it, or nothing it can do.</summary>
 enum Fix { Enable, Download, Manual, Dlc }
 static Fix FixFor(ModEntry e) {
  if (Installed(e) != null) return Fix.Enable;
  if (e.Official) return Fix.Dlc;
  return e.Workshop != 0 && Steam ? Fix.Download : Fix.Manual;
 }

 bool SettingsOnly => !diff.GameDiffers && !diff.RimCoopDiffers && !diff.OrderDiffers
  && diff.Missing.Count == 0 && diff.Extra.Count == 0 && diff.Different.Count == 0;

 IEnumerable<KeyValuePair<string, string>> HugsValues => diff.Values.Where(v => ModHooks.SettingName?.Invoke(v.Key) != null);

 /// <summary>The installed language with the host's name; null when the languages match or this one is not installed.</summary>
 LoadedLanguage? HostLanguage {
  get {
   var wanted = diff.Values.FirstOrDefault(v => v.Key == ModListDiff.LanguageKey).Value;
   return string.IsNullOrEmpty(wanted) ? null : LanguageDatabase.AllLoadedLanguages.FirstOrDefault(l => string.Equals(Session.LanguageName(l.folderName), wanted, StringComparison.OrdinalIgnoreCase));
  }
 }

 bool SettingsAvailable => diff.Settings.Any(CanApplySettings) || HugsValues.Any();

 ModSettingsFile? HostSettings(string key) => host.Settings.FirstOrDefault(s => Same(s.Key, key));

 bool CanApplySettings(string key) => ModSettingsSync.CanApply(HostSettings(key));

 bool Blocked => diff.GameDiffers || diff.Missing.Any(e => FixFor(e) == Fix.Dlc);

 public override void DoWindowContents(Rect rect) {
  Text.Font = GameFont.Medium;
  Widgets.Label(new Rect(rect.x, rect.y, rect.width, 34f), CoopUi.T("ModSync.Title"));
  Text.Font = GameFont.Small;
  float y = rect.y + 38f;
  y += CoopUi.Hint(new Rect(rect.x, y, rect.width, 60f), CoopUi.T("ModSync.Intro")) + 8f;

  var list = new Rect(rect.x, y, rect.width, rect.yMax - y - 92f);
  float h = MeasureList(list.width - 16f);
  var view = new Rect(0f, 0f, list.width - 16f, Math.Max(h, list.height));
  Widgets.DrawMenuSection(list);
  Widgets.BeginScrollView(list.ContractedBy(4f), ref scroll, view);
  DrawList(view.width);
  Widgets.EndScrollView();

  float by = rect.yMax - 84f;
  if (phase == Phase.Downloading) { DrawDownloads(new Rect(rect.x, by, rect.width, 84f)); return; }
  if (problem.Length > 0) { GUI.color = CoopUi.Bad; Widgets.Label(new Rect(rect.x, by + 26f, rect.width, 24f), problem); GUI.color = Color.white; }
  WaitForSteam();
  var button = new Rect(rect.xMax - 330f, rect.yMax - 40f, 330f, 40f);
  if (Blocked) {
   GUI.color = CoopUi.Warn; Widgets.Label(new Rect(rect.x, rect.yMax - 36f, rect.width - 340f, 36f), CoopUi.T("ModSync.Blocked")); GUI.color = Color.white;
   Widgets.ButtonText(button, CoopUi.T("ModSync.Apply"), active: false);
  } else if (Widgets.ButtonText(button, CoopUi.T("ModSync.Apply"), active: !SettingsOnly || HostLanguage != null || SettingsAvailable)) ConfirmApply();
  if (Widgets.ButtonText(new Rect(button.x - 170f, button.y, 160f, 40f), CoopUi.T("ModSync.Close"))) Close();
 }

 // ---- the list of differences ----

 float MeasureList(float width) => DrawList(width, measure: true);
 void DrawList(float width) => DrawList(width, measure: false);

 /// <summary>Draws (or only measures) the differences; returns the height.</summary>
 float DrawList(float width, bool measure) {
  float y = 0f;
  void Header(string text, Color color) { if (!measure) { GUI.color = color; Widgets.Label(new Rect(4f, y + 6f, width, 26f), text); GUI.color = Color.white; } y += 32f; }
  void Line(string name, string note) {
   float noteHeight = note.Length == 0 ? 0f : Text.CalcHeight(note, width - 40f);
   if (!measure) {
    Widgets.Label(new Rect(16f, y, width - 20f, 24f), "• " + name);
    if (note.Length > 0) { GUI.color = CoopUi.Subtle; Widgets.Label(new Rect(32f, y + 22f, width - 40f, noteHeight), note); GUI.color = Color.white; }
   }
   y += 24f + noteHeight + 2f;
  }
  if (diff.GameDiffers) { Header(CoopUi.T("ModSync.GameHeader"), CoopUi.Bad); Line(CoopUi.T("ModSync.GameLine", ShownName.Plain(host.Game), LocalVersion()), CoopUi.T("ModSync.GameNote")); }
  if (diff.RimCoopDiffers) { Header(CoopUi.T("ModSync.RimCoopHeader"), CoopUi.Bad); Line(CoopUi.T("ModSync.RimCoopLine", Or(host.RimCoop), Or(Session.LocalModList?.RimCoop ?? "")), CoopUi.T("ModSync.RimCoopNote")); }
  if (diff.Missing.Count > 0) {
   Header(CoopUi.T("ModSync.MissingHeader", diff.Missing.Count), CoopUi.Warn);
   foreach (var e in diff.Missing) {
    string note = FixFor(e) switch {
     Fix.Enable => CoopUi.T("ModSync.WillEnable"),
     Fix.Download => CoopUi.T("ModSync.WillDownload") + " " + WorkshopPage(e.Workshop),
     Fix.Dlc => CoopUi.T("ModSync.NeedDlc"),
     _ => e.Workshop != 0 ? CoopUi.T("ModSync.NeedSteam", e.Workshop.ToString()) : CoopUi.T("ModSync.NeedFiles"),
    };
    Line(Label(e), note);
   }
  }
  if (diff.Different.Count > 0) {
   Header(CoopUi.T("ModSync.DifferentHeader", diff.Different.Count), CoopUi.Warn);
   foreach (var (h, m) in diff.Different) {
    string versions = h.Version.Length > 0 || m.Version.Length > 0 ? CoopUi.T("ModSync.Versions", Or(h.Version), Or(m.Version)) + " " : "";
    string note = Steam && MayUpdate(h) ? CoopUi.T("ModSync.WillUpdate") + " " + WorkshopPage(h.Workshop) : CoopUi.T("ModSync.NeedSameFiles");
    // One mod name, two Workshop items: the player is told, whether or not anything is downloaded.
    if (h.Workshop != 0 && h.Workshop != m.Workshop) note += " " + CoopUi.T(Steam && MayUpdate(h) ? "ModSync.OtherItemSwitch" : "ModSync.OtherItem", WorkshopPage(h.Workshop));
    Line(Label(h), versions + note);
   }
  }
  if (diff.Extra.Count > 0) {
   Header(CoopUi.T("ModSync.ExtraHeader", diff.Extra.Count), CoopUi.Subtle);
   foreach (var e in diff.Extra) Line(Label(e), CoopUi.T("ModSync.WillDisable"));
  }
  if (diff.OrderDiffers) { Header(CoopUi.T("ModSync.OrderHeader"), CoopUi.Subtle); Line(CoopUi.T("ModSync.OrderLine"), ""); }
  if (diff.Settings.Count > 0) {
   Header(CoopUi.T("ModSync.SettingsHeader", diff.Settings.Count), CoopUi.Subtle);
   foreach (var key in diff.Settings) {
    var settings = HostSettings(key);
    Line(SettingsName(key), CoopUi.T(settings == null ? "ModSync.SettingsReset"
     : ModSettingsSync.CanApply(settings) ? "ModSync.SettingsTake" : "ModSync.SettingsManual"));
   }
  }
  if (diff.Values.Count > 0) {
   Header(CoopUi.T("ModSync.ValuesHeader", diff.Values.Count), CoopUi.Subtle);
   foreach (var v in diff.Values) Line(v.Key == ModListDiff.LanguageKey ? CoopUi.T("ModSync.Language") : ShownName.Plain(ModHooks.SettingName?.Invoke(v.Key) ?? v.Key), ModHooks.SettingName?.Invoke(v.Key) != null ? CoopUi.T("ModSync.SettingsTake") : CoopUi.T("ModSync.ValueHost", ShownName.Plain(v.Value)));
  }
  return y;
 }

 static string Or(string v) => v.Length > 0 ? ShownName.Plain(v) : "?";
 static string LocalVersion() => VersionControl.CurrentVersionString;
 static bool Same(string a, string b) => ModListDiff.Normalize(a.Split('/')[0]) == ModListDiff.Normalize(b.Split('/')[0]) && a.Substring(a.IndexOf('/') + 1) == b.Substring(b.IndexOf('/') + 1);
 // The host's words: no rich text tags, which could hide or restyle what is shown, and no addresses of their own.
 static string Label(ModEntry e) => ShownName.Plain(e.Name.Length > 0 && e.Name != e.Id ? e.Name : e.Id);
 string SettingsName(string key) {
  string id = key.Split('/')[0];
  var mod = host.Mods.FirstOrDefault(m => ModListDiff.Normalize(m.Id) == ModListDiff.Normalize(id)) ?? Session.LocalModList?.Mods.FirstOrDefault(m => ModListDiff.Normalize(m.Id) == ModListDiff.Normalize(id));
  return mod != null ? Label(mod) : ShownName.Plain(id);
 }

 // ---- syncing ----

 static string WorkshopPage(ulong id) => "steamcommunity.com/sharedfiles/filedetails/?id=" + id;

 /// <summary>A mod is a program, and the host chooses which ones are downloaded: the player sees each page first.</summary>
 void ConfirmApply() {
  var fetched = Fetched.ToList();
  if (fetched.Count == 0) { ConfirmSettings(); return; }
  Describe(fetched);
 }

 // What Steam itself says about the items, asked before the player agrees: the names in the list are the host's.
 // Nothing is downloaded that Steam has not described.
 CallResult<SteamUGCQueryCompleted_t>? query;
 List<ModEntry>? asked;
 readonly Queue<ulong> toAsk = new Queue<ulong>();
 readonly Dictionary<ulong, (string title, ulong owner, ulong subscribers)> found = new Dictionary<ulong, (string title, ulong owner, ulong subscribers)>();
 float askedAt;
 bool namingAuthors;
 const int ItemsPerQuery = 50;

 void Describe(List<ModEntry> fetched) {
  if (asked != null) return;
  asked = fetched; found.Clear(); toAsk.Clear(); namingAuthors = false;
  foreach (var id in fetched.Select(e => e.Workshop).Distinct()) toAsk.Enqueue(id);
  AskNext();
 }

 /// <summary>Steam answers about a page of items at a time.</summary>
 void AskNext() {
  askedAt = Time.realtimeSinceStartup;
  if (toAsk.Count == 0) { namingAuthors = true; return; }
  try {
   var ids = new List<PublishedFileId_t>();
   while (toAsk.Count > 0 && ids.Count < ItemsPerQuery) ids.Add(new PublishedFileId_t(toAsk.Dequeue()));
   var handle = SteamUGC.CreateQueryUGCDetailsRequest(ids.ToArray(), (uint)ids.Count);
   query = CallResult<SteamUGCQueryCompleted_t>.Create((result, failed) => {
    bool answered = !failed && result.m_eResult == EResult.k_EResultOK;
    if (answered)
     for (uint i = 0; i < result.m_unNumResultsReturned; i++) {
      if (!SteamUGC.GetQueryUGCResult(result.m_handle, i, out var d) || d.m_eResult != EResult.k_EResultOK) continue;
      SteamUGC.GetQueryUGCStatistic(result.m_handle, i, EItemStatistic.k_EItemStatistic_NumUniqueSubscriptions, out ulong subscribers);
      found[d.m_nPublishedFileId.m_PublishedFileId] = (d.m_rgchTitle, d.m_ulSteamIDOwner, subscribers);
     }
    SteamUGC.ReleaseQueryUGCRequest(result.m_handle);
    if (answered) AskNext(); else AskDownload();
   });
   query.Set(SteamUGC.SendQueryUGCRequest(handle));
  } catch (Exception e) {
   Log.Warning("[RimCoop] Could not ask Steam about the items: " + e.Message);
   AskDownload();
  }
 }

 /// <summary>Every frame while a question to Steam is open.</summary>
 void WaitForSteam() {
  if (asked == null) return;
  float waited = Time.realtimeSinceStartup - askedAt;
  if (namingAuthors) {
   // Authors' names arrive on their own; a name that does not is shown as unknown.
   bool loading = false;
   foreach (var item in found.Values) loading |= SteamFriends.RequestUserInformation(new CSteamID(item.owner), true);
   if (!loading || waited > 5f) AskDownload();
  } else if (waited > 10f) { query?.Cancel(); AskDownload(); }
 }

 static string Author(ulong owner) {
  var name = ShownName.Plain(SteamFriends.GetFriendPersonaName(new CSteamID(owner)));
  return name.Length == 0 || name == "[unknown]" ? "?" : name;
 }

 void AskDownload() {
  var fetched = asked;
  if (fetched == null || !Find.WindowStack.IsOpen(this)) return;
  asked = null;
  var unknown = fetched.Where(e => !found.ContainsKey(e.Workshop)).Select(e => WorkshopPage(e.Workshop)).Distinct().ToList();
  // The address first: it is the one thing on the line that no one else wrote.
  string list = string.Join("\n\n", fetched.Select(e => {
   if (!found.TryGetValue(e.Workshop, out var item)) return WorkshopPage(e.Workshop) + "\n" + CoopUi.T("ModSync.ItemUnknown", Label(e));
   string title = ShownName.Plain(item.title);
   string line = WorkshopPage(e.Workshop) + "\n" + CoopUi.T("ModSync.ItemKnown", title, Author(item.owner), item.subscribers.ToString());
   return string.Equals(title.Trim(), Label(e).Trim(), StringComparison.OrdinalIgnoreCase) ? line : line + " " + CoopUi.T("ModSync.ItemHostName", Label(e));
  }));
  if (unknown.Count == 0) {
   Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(CoopUi.T("ModSync.DownloadConfirm", list), ConfirmSettings, true));
   return;
  }
  // Without Steam's word nothing is downloaded, unless the player asks for it and agrees once more.
  Find.WindowStack.Add(new Dialog_MessageBox(CoopUi.T("ModSync.NoSteamInfo", string.Join("\n", unknown)),
   CoopUi.T("ModSync.Close"), null, CoopUi.T("ModSync.DownloadAnyway"),
   () => Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(CoopUi.T("ModSync.UnverifiedConfirm", list), ConfirmSettings, true))));
 }

 void ConfirmSettings() {
  settingsConfirmed = false;
  if (!SettingsAvailable) { Start(); return; }
  int count = diff.Settings.Count(CanApplySettings) + HugsValues.Count();
  Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(CoopUi.T("ModSync.SettingsConfirmFirst", count), () => {
   settingsConfirmed = true;
   Start();
  }, true));
 }

 void Start() {
  problem = "";
  downloads.Clear();
  if (Steam) {
   foreach (var e in Fetched) downloads.Add(e.Workshop);
  }
  try {
   foreach (var id in downloads.Distinct()) {
    var item = new PublishedFileId_t(id);
    if ((SteamUGC.GetItemState(item) & (uint)EItemState.k_EItemStateSubscribed) == 0) SteamUGC.SubscribeItem(item);
    SteamUGC.DownloadItem(item, true);
   }
  } catch (Exception e) { problem = CoopUi.T("ModSync.SteamFailed"); Log.Warning("[RimCoop] Workshop download failed: " + e); return; }
  downloadStarted = Time.realtimeSinceStartup;
  phase = downloads.Count > 0 ? Phase.Downloading : Phase.Done;
  if (phase == Phase.Done) Finish();
 }

 static bool Ready(ulong id) {
  uint state = SteamUGC.GetItemState(new PublishedFileId_t(id));
  return (state & (uint)EItemState.k_EItemStateInstalled) != 0 && (state & (uint)(EItemState.k_EItemStateNeedsUpdate | EItemState.k_EItemStateDownloading | EItemState.k_EItemStateDownloadPending)) == 0;
 }

 void DrawDownloads(Rect r) {
  int ready = downloads.Count(Ready);
  ulong got = 0, total = 0;
  foreach (var id in downloads) { if (SteamUGC.GetItemDownloadInfo(new PublishedFileId_t(id), out ulong d, out ulong t)) { got += d; total += t; } }
  float progress = total > 0 ? Mathf.Clamp01((float)got / total) : (downloads.Count == 0 ? 1f : (float)ready / downloads.Count);
  LoadingMascot.Draw(new Rect(r.xMax - 92f, r.y, 92f, 50f), LoadingMascot.Scene.Workshop);
  Widgets.Label(new Rect(r.x, r.y, r.width - 104f, 24f), CoopUi.T("ModSync.Downloading", ready, downloads.Count));
  Widgets.FillableBar(new Rect(r.x, r.y + 28f, r.width - 104f, 22f), progress);
  if (ready == downloads.Count && Time.realtimeSinceStartup - downloadStarted > 1f) { phase = Phase.Done; Finish(); return; }
  if (Time.realtimeSinceStartup - downloadStarted > 600f) { phase = Phase.Review; problem = CoopUi.T("ModSync.SteamSlow"); }
  if (Widgets.ButtonText(new Rect(r.xMax - 160f, r.yMax - 30f, 160f, 30f), CoopUi.T("ModSync.Cancel"))) phase = Phase.Review;
 }

 /// <summary>The host's list and order, the host's settings, then a restart that joins the host again.</summary>
 void Finish() {
  try {
   try { HarmonyLib.AccessTools.Method(typeof(WorkshopItems), "RebuildItemsList")?.Invoke(null, null); } catch { }
   ModLister.RebuildModList();
   // A downloaded item must hold the mod the host named, not another one under its name.
   var wanted = diff.Missing.Concat(diff.Different.Select(d => d.Item1)).Where(e => downloads.Contains(e.Workshop)).ToList();
   var wrong = wanted.Where(e => !ModLister.AllInstalledMods.Any(m => m.OnSteamWorkshop && ItemOf(m) == e.Workshop && ModListDiff.Normalize(m.PackageId) == ModListDiff.Normalize(e.Id))).ToList();
   if (wrong.Count > 0) {
    phase = Phase.Review;
    problem = CoopUi.T("ModSync.WrongItem", string.Join(", ", wrong.Select(Label)));
    Log.Warning("[RimCoop] The downloaded Workshop items are not the mods the host named, nothing was changed: " + string.Join(", ", wrong.Select(e => e.Id + " " + WorkshopPage(e.Workshop))));
    return;
   }
   var ids = new List<string>();
   var missing = new List<string>();
   foreach (var e in host.Mods) {
    if (ModListDiff.Ignored(e.Id)) continue;
    var mod = Installed(e);
    if (mod == null) { missing.Add(Label(e)); continue; }
    ids.Add(mod.PackageId);
   }
   // Mods that do nothing beside RimCoop are each player's own choice: this player's stay switched on.
   ids.AddRange(ModsConfig.ActiveModsInLoadOrder.Select(m => m.PackageId).Where(ModListDiff.Ignored).ToList());
   if (settingsConfirmed) WriteSettings();
   // The language must match, so it is switched together with the mod list, without a separate tick.
   if (HostLanguage is { } language) {
    Prefs.LangFolderName = language.folderName;
    Prefs.Save();
    Log.Message("[RimCoop] Game language set like the host's: " + language.folderName);
   }
   if (!SettingsOnly) {
    ModsConfig.SetActiveToList(ids);
    ModsConfig.Save();
   }
   Session.RememberLastJoin();
   if (missing.Count > 0) Log.Warning("[RimCoop] Still missing after the sync: " + string.Join(", ", missing));
   Log.Message("[RimCoop] Mod list set like the host's (" + ids.Count + " mods); restarting.");
   // Settings instances can survive a data-only reload; a full restart also resumes the pending join.
   if (settingsConfirmed) GenCommandLine.Restart();
   else ModsConfig.RestartFromChangedMods();
  } catch (Exception e) {
   phase = Phase.Review;
   problem = CoopUi.T("ModSync.Failed");
   Log.Error("[RimCoop] Could not set the mod list like the host's: " + e);
  }
 }

 /// <summary>Apply the host's saved files and clear guest-only files from the active config; this player's
 /// previous files stay next to them as backups.</summary>
 void WriteSettings() {
  Session.CollectSettings(out var localFiles, out _);
  foreach (var key in diff.Settings) {
   var settings = HostSettings(key);
   if (!ModSettingsSync.CanApply(settings)) continue;
   if (settings == null) {
    // Use only paths RimWorld actually reads for loaded mods on this machine.
    foreach (var local in localFiles.Where(entry => Same(entry.Key, key))) {
     var backup = ModSettingsSync.Apply(local.Value, null, ModSettingsRestore.Capture);
     if (backup != null) Log.Message("[RimCoop] Reset guest-only settings " + key + "; backup: " + backup);
    }
    continue;
   }

   int slash = settings.Key.IndexOf('/');
   if (slash < 0) continue;
   var mod = Installed(new ModEntry { Id = settings.Key.Substring(0, slash), Workshop = host.Mods.FirstOrDefault(m => Same(m.Id, settings.Key.Substring(0, slash)))?.Workshop ?? 0 });
   if (mod == null) continue;
   string file = Path.Combine(GenFilePaths.ConfigFolderPath, GenText.SanitizeFilename("Mod_" + mod.FolderName + "_" + settings.Key.Substring(slash + 1) + ".xml"));
   var previous = ModSettingsSync.Apply(file, settings, ModSettingsRestore.Capture);
   if (previous != null) Log.Message("[RimCoop] Took the host's settings " + key + "; backup of yours: " + previous);
  }
  if (ModHooks.ApplySetting != null) {
   foreach (var v in HugsValues) {
    ModSettingsRestore.Capture(ModSettingsRestore.HugsLibPath);
    ModHooks.ApplySetting(v.Key, v.Value);
   }
  }
 }
}
}
