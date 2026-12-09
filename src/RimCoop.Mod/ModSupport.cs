using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using Verse;
using Verse.Sound;

namespace RimCoop {
/// <summary>A patch class applied in RimCoop's constructor rather than after loading: it must be in place
/// before another mod's own constructor runs (Multiplayer Compatibility's loader).</summary>
[AttributeUsage(AttributeTargets.Class)]
internal sealed class PatchEarlyAttribute : Attribute { }

/// <summary>A patch class that is applied only when the mod with this package id is active.</summary>
[AttributeUsage(AttributeTargets.Class)]
internal sealed class ForModAttribute : Attribute {
 public readonly string PackageId;
 public ForModAttribute(string packageId) { PackageId = packageId; }
}

/// <summary>
/// Shared machinery for third-party mod support. An action of a mod becomes one
/// <see cref="DialogSync.Op.Mod"/> command named by a kind ("allowtool.context", …); every peer runs
/// the mod's own code for it at the same tick. While a command of another player replays, messages and
/// sounds it makes stay silent (only the player who gave the order sees them). Keyboard modifiers the
/// mods read (Shift, Ctrl) travel with the command; inside the simulation they are never read from this
/// computer's keyboard.
/// </summary>
internal static class ModSupport {
 internal static bool Active(string packageId) =>
  LoadedModManager.RunningModsListForReading.Any(m => string.Equals(m.PackageIdPlayerFacing, packageId, StringComparison.OrdinalIgnoreCase));

 /// <summary>Applied in RimCoop's constructor; every other patch class waits until the game has loaded (CoopMod.ApplyDeferredPatches).</summary>
 internal static bool Early(Type patchClass) => patchClass.GetCustomAttributes(typeof(PatchEarlyAttribute), false).Any();

 internal static bool PatchApplies(Type patchClass) {
  var attribute = patchClass.GetCustomAttributes(typeof(ForModAttribute), false).OfType<ForModAttribute>().FirstOrDefault();
  return attribute == null || Active(attribute.PackageId);
 }

 // ---- commands ----

 static readonly Dictionary<string, Func<Intent, string?>> handlers = new Dictionary<string, Func<Intent, string?>>(StringComparer.Ordinal);
 static bool registered;

 /// <summary>Called once from RimCoop's constructor: the Multiplayer API host, which other mods look for in
 /// their own constructors and static constructors.</summary>
 internal static void Init() {
  MpApi.MpBridge.Install();
 }

 /// <summary>After the game has loaded and the patches are in place: command handlers and designator hooks of
 /// the active mods, the randomness rewrite, mods whose methods are synchronized whole.</summary>
 internal static void InitDeferred() {
  if (registered) return;
  registered = true;
  try {
   if (Active(AllowToolSupport.PackageId)) { AllowToolSupport.Register(); Log.Message("[RimCoop] Co-op support for Allow Tool enabled."); }
   if (Active(AdaptiveStorageSupport.PackageId)) { AdaptiveStorageSupport.Register(); Log.Message("[RimCoop] Co-op support for Adaptive Storage Framework enabled."); }
   GearMarkSupport.Register();
   MapReroll.Register();
   DevTools.Register();
   if (Active(NiceInventoryTabSupport.PackageId)) NiceInventoryTabSupport.Register();
   if (Active(QuickUnloadSupport.PackageId) && QuickUnloadSupport.Available) { QuickUnloadSupport.Register(); Log.Message("[RimCoop] Co-op support for Inventory Management enabled."); }
  } catch (Exception e) { Log.Error("[RimCoop] Mod support could not be initialized: " + e); }
  // Randomness and wall-clock time in mods' code, deterministic inside the shared simulation (ModDeterminism.cs).
  ModDeterminism.Install();
  // The same sines and powers on Windows and on a Mac (CrossPlatformMath.cs).
  CrossPlatformMath.Install();
  PlatformCheck.Run();
 }


 /// <summary>Every frame (Root.Update).</summary>
 internal static void Update() {
  try { SetupMirror.Update(); } catch (Exception e) { Log.ErrorOnce("[RimCoop] Setup copy update failed: " + e, 0x52434D11); }
  try { MpApi.MpBridge.Update(); ModWindowWatch.Update(); } catch (Exception e) { Log.ErrorOnce("[RimCoop] Mod support update failed: " + e, 0x52434D10); }
 }

 internal static void Register(string kind, Func<Intent, string?> apply) => handlers[kind] = apply;

 /// <summary>Sends a mod action. <paramref name="modifiers"/>: bit 0 Shift, bit 1 Ctrl (see <see cref="Modifiers"/>).</summary>
 internal static void Submit(string kind, Map? map, string option, string stuff = "", int target = 0, int modifiers = 0, int z = 0) {
  string mapId = (map ?? Find.CurrentMap ?? Find.AnyPlayerHomeMap)?.uniqueID.ToString() ?? "";
  Session.SubmitLockstep(ActionKind.Dialog, 0, modifiers, z, value: (int)DialogSync.Op.Mod, def: kind, stuff: stuff, target: target, mapId: mapId, option: option);
 }

 /// <summary>Single player: runs a mod command here at once (no session, nothing is silenced).</summary>
 internal static string? RunHere(Intent c) => handlers.TryGetValue(c.Def, out var apply) ? apply(c) : "This mod action is not available on this computer";

 internal static string? Apply(Intent c) {
  if (!handlers.TryGetValue(c.Def, out var apply)) return "This mod action is not available on this computer";
  return Replay(c, c.X, () => apply(c));
 }

 // ---- replay state ----

 /// <summary>Above zero while a mod command replays: the mod's own input patches let its code run.</summary>
 internal static int Replaying;
 /// <summary>True while another player's command replays: its messages and sounds are not shown here.</summary>
 internal static bool Quiet;
 static int modifierOverride = -1;

 /// <summary>The modifier keys held now (bit 0 Shift, bit 1 Ctrl/Cmd), for sending with a command.</summary>
 internal static int Modifiers() {
  int m = 0;
  if (UnityEngine.Input.GetKey(UnityEngine.KeyCode.LeftShift) || UnityEngine.Input.GetKey(UnityEngine.KeyCode.RightShift)) m |= 1;
  if (UnityEngine.Input.GetKey(UnityEngine.KeyCode.LeftControl) || UnityEngine.Input.GetKey(UnityEngine.KeyCode.RightControl)
   || UnityEngine.Input.GetKey(UnityEngine.KeyCode.LeftCommand) || UnityEngine.Input.GetKey(UnityEngine.KeyCode.RightCommand)) m |= 2;
  return m;
 }

 /// <summary>
 /// The modifier a mod asks for: the one sent with the command being replayed; inside the simulation
 /// without one, "not held" (never this computer's keyboard); otherwise null (read the keyboard).
 /// </summary>
 internal static bool? HeldOverride(int bit) {
  if (modifierOverride >= 0) return (modifierOverride & bit) != 0;
  if (Session.InSimulation) return false;
  return null;
 }

 internal static T Replay<T>(Intent c, int modifiers, Func<T> body) {
  bool quiet = Quiet; int mods = modifierOverride;
  Replaying++; Quiet = !Session.IsLocalScope(c.Scope); modifierOverride = modifiers & 3;
  try { return body(); }
  finally { Replaying--; Quiet = quiet; modifierOverride = mods; }
 }

 /// <summary>Runs a vanilla replay (designator commands) with the issuing player's modifier keys.</summary>
 internal static T WithModifiers<T>(int modifiers, Func<T> body) {
  int mods = modifierOverride; modifierOverride = modifiers & 3;
  try { return body(); } finally { modifierOverride = mods; }
 }
}

/// <summary>
/// Designator types a mod handles itself: <see cref="DesignatorHook.Local"/> keeps the designation on
/// this computer (it only changes this player's UI, e.g. a selection tool), <see cref="DesignatorHook.Handled"/>
/// means the hook sent its own command.
/// </summary>
internal enum DesignatorHook { None, Local, Handled }

internal static class DesignatorHooks {
 internal static readonly List<Func<Designator, string, object[], DesignatorHook>> All = new List<Func<Designator, string, object[], DesignatorHook>>();

 internal static DesignatorHook Run(Designator designator, string method, object[] args) {
  for (int i = 0; i < All.Count; i++) {
   var result = All[i](designator, method, args);
   if (result != DesignatorHook.None) return result;
  }
  return DesignatorHook.None;
 }
}

// ---- silence for other players' commands ----

[HarmonyPatch(typeof(Messages), nameof(Messages.Message), new[] { typeof(Message), typeof(bool) })]
static class ModQuietMessagesPatch {
 [HarmonyPriority(Priority.First)]
 static bool Prefix() => !ModSupport.Quiet;
}

[HarmonyPatch(typeof(SoundStarter), nameof(SoundStarter.PlayOneShotOnCamera))]
static class ModQuietSoundPatch {
 static bool Prefix() => !ModSupport.Quiet;
}

/// <summary>At startup, on the main thread with everything loaded: RimCoop's patches of other mods' code, then a
/// report whether each copy of the Multiplayer API found RimCoop.</summary>
[StaticConstructorOnStartup]
static class ModSupportStartupCheck {
 static ModSupportStartupCheck() {
  try { CoopMod.ApplyDeferredPatches(); } catch (Exception e) { Log.Error("[RimCoop] Mod support patches could not be applied: " + e); }
  try { MpApi.MpBridge.CheckEnabled(); } catch (Exception e) { Log.Warning("[RimCoop] Multiplayer API check failed: " + e.Message); }
 }
}
}
