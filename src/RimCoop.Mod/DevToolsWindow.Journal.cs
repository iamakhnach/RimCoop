using System.Linq;
using UnityEngine;
using Verse;

namespace RimCoop {
internal sealed partial class DevToolsWindow {
 bool journalFailuresOnly;

 void Journal(Rect r) {
  var entries = DevJournal.Entries;
  TooltipHandler.TipRegion(new Rect(r.x, r.y, 94f, 30f), T("Dev.JournalAllTip"));
  TooltipHandler.TipRegion(new Rect(r.x + 100f, r.y, 104f, 30f), T("Dev.JournalFailuresTip"));
  TooltipHandler.TipRegion(new Rect(r.xMax - 174f, r.y, 174f, 30f), T("Dev.JournalCopyTip"));
  if (Button(new Rect(r.x, r.y, 94f, 30f), T("Dev.All"), !journalFailuresOnly)) SetJournalFilter(false);
  if (Button(new Rect(r.x + 100f, r.y, 104f, 30f), T("Dev.JournalFailures"), journalFailuresOnly))
   SetJournalFilter(true);
  var desync = DevJournal.DesyncSummary;
  var shown = journalFailuresOnly ? entries.Where(entry => entry.Failed).ToList() : entries;
  if (Button(new Rect(r.xMax - 174f, r.y, 174f, 30f), T(copied ? "Dev.JournalCopied" : "Dev.JournalCopy"),
   enabled: shown.Count > 0 || desync.Length > 0)) {
   var lines = shown.Select(entry => JournalHeader(entry) + " · " + JournalStatus(entry) + "\n" + entry.Result + "\n" + entry.Detail);
   GUIUtility.systemCopyBuffer = string.Join("\n\n", new[] { T("Dev.Tab.Journal"), desync }.Where(line => line.Length > 0).Concat(lines));
   copied = true;
  }

  r = Below(r, 38f);
  if (desync.Length > 0) {
   var status = new Rect(r.x, r.y, r.width, 28f);
   Label(status, desync, CoopUi.Warn);
   TooltipHandler.TipRegion(status, desync);
   r = Below(r, 34f);
  }

  if (shown.Count == 0) {
   Label(new Rect(r.x, r.y, r.width, 32f), T("Dev.JournalEmpty"), Widgets.SeparatorLabelColor);
   return;
  }

  const float rowHeight = 63f;
  float viewHeight = shown.Count * rowHeight;
  var view = new Rect(0f, 0f, r.width - (viewHeight > r.height ? 16f : 0f), viewHeight);
  Widgets.BeginScrollView(r, ref scroll, view);
  int first = Mathf.Max(0, (int)(scroll.y / rowHeight));
  int last = Mathf.Min(shown.Count, first + Mathf.CeilToInt(r.height / rowHeight) + 1);
  for (int i = first; i < last; i++) {
   var entry = shown[i];
   var row = new Rect(0f, i * rowHeight, view.width, rowHeight - 2f);
   Widgets.DrawBoxSolid(row, RowFill);
   Widgets.DrawBoxSolid(new Rect(row.x, row.y, 3f, row.height), entry.Failed ? CoopUi.Bad : CoopUi.Good);
   var status = JournalStatus(entry);
   Label(new Rect(8f, row.y + 3f, row.width - 144f, 22f), JournalHeader(entry), Color.white);
   Label(new Rect(row.xMax - 130f, row.y + 3f, 122f, 22f), status, entry.Failed ? CoopUi.Bad : CoopUi.Good);
   Label(new Rect(8f, row.y + 27f, row.width - 16f, 16f), entry.Result, Color.white, GameFont.Tiny);
   Label(new Rect(8f, row.y + 44f, row.width - 16f, 16f), entry.Detail, Widgets.SeparatorLabelColor, GameFont.Tiny);
   TooltipHandler.TipRegion(row, JournalHeader(entry) + "\n" + entry.Result + "\n" + entry.Detail);
  }
  Widgets.EndScrollView();
 }

 void SetJournalFilter(bool failuresOnly) {
  if (journalFailuresOnly == failuresOnly) return;
  journalFailuresOnly = failuresOnly;
  scroll = Vector2.zero;
  copied = false;
 }

 static string JournalHeader(DevJournal.Entry entry) =>
  (entry.Tick >= 0 ? CoopUi.T("Dev.Tick") + " " + entry.Tick : "—") + " · " + entry.Actor + " · " + entry.Command;

 static string JournalStatus(DevJournal.Entry entry) => T(entry.Failed ? "Dev.JournalFailed" : "Dev.JournalApplied");
}
}
