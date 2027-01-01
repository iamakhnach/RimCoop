using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using RimWorld;
using Steamworks;
using Verse;
using Verse.Steam;

namespace ModWindowRedux {
/// <summary>
/// Subscribes to everything a mod needs that is not installed: what installed requirements themselves require, and,
/// for those not downloaded yet, what the Workshop lists as required by them.
/// </summary>
internal static class ModDependencies {
 static readonly List<CallResult<SteamUGCQueryCompleted_t>> queries = new List<CallResult<SteamUGCQueryCompleted_t>>();
 static readonly HashSet<ulong> asked = new HashSet<ulong>();

 /// <summary>The Workshop ids of what is missing, and the names of what has no Workshop address.</summary>
 internal static (List<ulong> Ids, List<string> Unknown) Missing(ModMetaData mod, Dictionary<string, ModMetaData> installed) {
  var ids = new List<ulong>(); var unknown = new List<string>();
  var seen = new HashSet<ModMetaData>();
  void Walk(ModMetaData one) {
   if (!seen.Add(one)) return;
   foreach (var need in one.Dependencies) {
    ModMetaData? found = null;
    foreach (var id in new[] { need.packageId }.Concat(need.alternativePackageIds ?? new List<string>()))
     if (installed.TryGetValue(id, out found)) break;
    if (found != null) { Walk(found); continue; }
    var url = Regex.Match(need.steamWorkshopUrl ?? "", @"(?:id=|CommunityFilePage/)(\d+)");
    if (url.Success && ulong.TryParse(url.Groups[1].Value, out var item)) { if (!ids.Contains(item)) ids.Add(item); }
    else unknown.Add(need.displayName ?? need.packageId);
   }
  }
  Walk(mod);
  return (ids, unknown);
 }

 internal static void Fetch(IEnumerable<ulong> ids) {
  if (!SteamManager.Initialized) return;
  asked.Clear(); queries.Clear();
  foreach (var id in ids) Take(id);
  Messages.Message(Ui.T("ModList.Fetching"), MessageTypeDefOf.NeutralEvent, false);
 }

 static void Take(ulong id) {
  if (!asked.Add(id)) return;
  try {
   var file = new PublishedFileId_t(id);
   if ((SteamUGC.GetItemState(file) & (uint)EItemState.k_EItemStateSubscribed) == 0) SteamUGC.SubscribeItem(file);
   var query = SteamUGC.CreateQueryUGCDetailsRequest(new[] { file }, 1);
   SteamUGC.SetReturnChildren(query, true);
   var call = SteamUGC.SendQueryUGCRequest(query);
   var answer = CallResult<SteamUGCQueryCompleted_t>.Create(Answered);
   answer.Set(call);
   queries.Add(answer);
  } catch (Exception e) { Log.Warning("[Mod Window Redux] Could not fetch a required mod: " + e.Message); }
 }

 static void Answered(SteamUGCQueryCompleted_t result, bool broken) {
  try {
   if (broken || result.m_eResult != EResult.k_EResultOK) return;
   for (uint i = 0; i < result.m_unNumResultsReturned; i++) {
    if (!SteamUGC.GetQueryUGCResult(result.m_handle, i, out var d) || d.m_unNumChildren == 0) continue;
    var children = new PublishedFileId_t[d.m_unNumChildren];
    if (SteamUGC.GetQueryUGCChildren(result.m_handle, i, children, (uint)children.Length))
     foreach (var child in children) Take(child.m_PublishedFileId);
   }
  } finally { SteamUGC.ReleaseQueryUGCRequest(result.m_handle); }
 }
}
}
