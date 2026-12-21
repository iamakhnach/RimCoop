#if RIMCOOP_QA
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// QA (-rimcoopqatakeover on the guest): takes a screenshot of the offer to continue as host (-rimcoopqashot=file),
/// accepts it, loads the selected copy and reports once the new host has run the colony for a while.
/// </summary>
sealed class QaTakeover : MonoBehaviour {
 string save = "";
 float since, shotAt, acceptAt, loadAt;
 int startTick = -1;

 internal static void Offered(string save) {
  var go = new GameObject("RimCoop QA takeover");
  Object.DontDestroyOnLoad(go);
  var probe = go.AddComponent<QaTakeover>();
  probe.save = save;
  probe.since = Time.realtimeSinceStartup;
  probe.shotAt = probe.since + 3f;
  Log.Message("[RimCoop QA TAKEOVER] offered, copy \"" + save + "\"");
 }

 void Update() {
  float now = Time.realtimeSinceStartup;
  if (shotAt > 0 && now >= shotAt) {
   shotAt = 0;
   acceptAt = now + 2f;
   if (GenCommandLine.TryGetCommandLineArg("rimcoopqashot", out var file)) ScreenCapture.CaptureScreenshot(file);
  }
  if (acceptAt > 0 && now >= acceptAt) {
   acceptAt = 0;
   Session.QaAcceptTakeover(save);
   loadAt = now + 3f;
   Log.Message("[RimCoop QA TAKEOVER] accepted, hosting=" + Session.Hosting);
  }
  if (loadAt > 0 && now >= loadAt) { loadAt = 0; Session.LoadLobbySave(); }
  bool playing = Current.ProgramState == ProgramState.Playing && !LongEventHandler.AnyEventNowOrWaiting;
  if (playing && Session.Hosting) {
   if (startTick < 0) { startTick = Find.TickManager.TicksGame; Find.TickManager.CurTimeSpeed = TimeSpeed.Normal; }
   else if (Find.TickManager.TicksGame >= startTick + 120) { Done("PASS ran from tick " + startTick + " to " + Find.TickManager.TicksGame + " as host"); return; }
   else if (Find.TickManager.CurTimeSpeed == TimeSpeed.Paused) Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
  }
  if (now - since > 120f) Done("FAIL hosting=" + Session.Hosting + " playing=" + playing + " status=" + Session.Status);
 }

 void Done(string result) {
  Log.Message("[RimCoop QA TAKEOVER] " + result);
  Destroy(gameObject);
 }
}
}
#endif
