#if RIMCOOP_QA
using System;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace RimCoop {
/// <summary>Logs when a tend wait starts (duration, stat value) and when a tend is done, to find out why peers finish at different ticks.</summary>
static class QaTendProbe {
 static bool installed;
 static string Who() => Session.Hosting ? "HOST" : "CLIENT";

 static void WaitPost(int ticks) {
  try {
   if (!Session.InSimulation || !new System.Diagnostics.StackTrace().ToString().Contains("JobDriver_TendPatient")) return;
   var d = Find.CurrentMap; // actor is only known when the toil starts; log the duration the driver computed
   Log.Message("[RimCoop QA TEND " + Who() + "] tick=" + Find.TickManager.TicksGame + " wait-made ticks=" + ticks);
  } catch { }
 }

 static void DoTendPre(Pawn doctor, Pawn patient) {
  if (Session.InSimulation) Log.Message("[RimCoop QA TEND " + Who() + "] tick=" + Find.TickManager.TicksGame + " done doctor=" + doctor?.thingIDNumber + " patient=" + patient?.thingIDNumber);
 }

 internal static void Update() {
  if (installed) return;
  installed = true;
  var h = new Harmony("stickeers.rimcoop.qa.tend");
  h.Patch(AccessTools.Method(typeof(Toils_General), nameof(Toils_General.Wait)), postfix: new HarmonyMethod(typeof(QaTendProbe), nameof(WaitPost)));
  h.Patch(AccessTools.Method(typeof(TendUtility), nameof(TendUtility.DoTend)), prefix: new HarmonyMethod(typeof(QaTendProbe), nameof(DoTendPre)));
 }
}
}
#endif
