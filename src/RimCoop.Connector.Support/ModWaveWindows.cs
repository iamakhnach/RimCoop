using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// Vanilla Storytellers Expanded - Winston Waves:
///  - the reward cards were rolled while the window was drawn, so every player was offered others: they are now rolled
///    from one number drawn when the window opens (inside the shared tick);
///  - the chosen reward was given on the chooser's computer only: the first choice is given to everyone;
///  - "start the wave now" on the counter sent the raid on one computer only.
/// </summary>
internal static class ModWaveWindows {
 const string PackageId = "VanillaStorytellersExpanded.WinstonWave";

 static Type? rewardWindow, component;
 static MethodInfo? sendReward, startRaid;
 static bool running;
 static readonly ConditionalWeakTable<object, object> seeds = new ConditionalWeakTable<object, object>();
 static readonly HashSet<int> answered = new HashSet<int>();

 internal static void Register() {
  if (!ModSupport.Active(PackageId)) return;
  try { Install(); Log.Message("[RimCoop] Co-op support for the windows of Winston Waves enabled."); }
  catch (Exception e) { Log.Warning("[RimCoop] Winston Waves: its windows are not synchronized and will desynchronize the game: " + e); }
 }

 static Type TypeNamed(string name) => AccessTools.TypeByName("VSEWW." + name) ?? throw new TypeLoadException(name + " not found");
 static MethodInfo Method(Type type, string name) => AccessTools.Method(type, name) ?? throw new MissingMethodException(type.FullName, name);
 static FieldInfo Field(Type type, string name) => AccessTools.Field(type, name) ?? throw new MissingFieldException(type.FullName, name);
 static HarmonyMethod Own(string name) => new HarmonyMethod(typeof(ModWaveWindows), name);

 static void Install() {
  var harmony = new Harmony("stickeers.rimcoop.winston");
  rewardWindow = TypeNamed("Window_ChooseReward"); component = TypeNamed("MapComponent_Winston");
  sendReward = Method(TypeNamed("RewardCreator"), "SendReward");
  startRaid = Method(component, "StartRaid");
  MpApi.MpBridge.SyncMethod(Method(typeof(ModWaveWindows), nameof(GiveReward)));
  MpApi.MpBridge.SyncMethod(Method(typeof(ModWaveWindows), nameof(StartWave)));
  var constructor = AccessTools.GetDeclaredConstructors(rewardWindow).Single(c => c.GetParameters().Length == 3);
  harmony.Patch(constructor, postfix: Own(nameof(DrawSeed)));
  harmony.Patch(Method(rewardWindow, "DoWindowContents"), prefix: Own(nameof(RollPrefix)), finalizer: Own(nameof(RollFinalizer)));
  harmony.Patch(Method(rewardWindow, "PostClose"), prefix: Own(nameof(ClosePrefix)));
  harmony.Patch(Method(TypeNamed("Window_WaveCounter"), "DoWavePredictionUI"), transpiler: Own(nameof(StartButton)));
 }

 static int Seed(object window) => seeds.TryGetValue(window, out var seed) ? (int)seed : 0;

 static void DrawSeed(object __instance) {
  if (!Session.LockstepControllingClock) return;
  int seed = Rand.Int;
  seeds.Add(__instance, seed);
  // A new window owns its seed: one left from an earlier window (same RNG position after a load) must not swallow its reward.
  if (answered.Count > 256) answered.Clear(); else answered.Remove(seed);
 }

 static void RollPrefix(object __instance, out bool __state) {
  __state = Session.LockstepControllingClock;
  if (__state) Rand.PushState(Seed(__instance));
 }

 static void RollFinalizer(bool __state) {
  if (__state) Rand.PopState();
 }

 static bool ClosePrefix(object __instance) {
  if (!Session.LockstepControllingClock) return true;
  // The mod's own PostClose gives the reward: in co-op only the command does (GiveReward).
  var reward = (Def?)Field(rewardWindow!, "choosenReward").GetValue(__instance);
  // Not ColonyInput.Capture: with random rewards the window picks and closes itself while it is drawn.
  if (!running && reward != null && MpApi.MpBridge.Capturing) GiveReward((Map)Field(rewardWindow!, "map").GetValue(__instance), reward, Seed(__instance));
  return false;
 }

 static void GiveReward(Map map, Def reward, int window) {
  if (map == null || reward == null || !answered.Add(window)) return;
  running = true;
  try {
   foreach (var open in Find.WindowStack.Windows.Where(w => w.GetType() == rewardWindow && Seed(w) == window).ToList()) open.Close(false);
   sendReward!.Invoke(null, new object[] { reward, map, map.components.First(c => c.GetType() == component) });
  } finally { running = false; }
 }

 static IEnumerable<CodeInstruction> StartButton(IEnumerable<CodeInstruction> instructions) {
  int found = 0;
  foreach (var i in instructions) {
   if (i.Calls(startRaid!)) { i.opcode = OpCodes.Call; i.operand = Method(typeof(ModWaveWindows), nameof(StartClick)); found++; }
   yield return i;
  }
  if (found != 1) Log.Warning("[RimCoop] Winston Waves: the counter changed; starting a wave early is not synchronized.");
 }

 static object? Wave(object winston) => Field(component!, "nextRaidInfo").GetValue(winston);
 static int At(object wave) => Convert.ToInt32(Field(wave.GetType(), "atTick").GetValue(wave));

 static void StartClick(object winston, int tick) {
  if (!ColonyInput.Capture) { startRaid!.Invoke(winston, new object[] { tick }); return; }
  if (Wave(winston) is object wave) StartWave(((MapComponent)winston).map, At(wave));
 }

 static void StartWave(Map map, int plannedAt) {
  var winston = map?.components.FirstOrDefault(c => c.GetType() == component);
  if (winston == null || Wave(winston) is not object wave || At(wave) != plannedAt || (bool)Field(wave.GetType(), "sent").GetValue(wave)) return;
  startRaid!.Invoke(winston, new object[] { Find.TickManager.TicksGame });
 }
}
}
