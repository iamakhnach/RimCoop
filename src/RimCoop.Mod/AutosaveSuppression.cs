using System.Reflection;
using HarmonyLib;
using RimWorld;

namespace RimCoop {
/// <summary>
/// Autosave is a host responsibility. The guest simulates the same ticks, so its own
/// <see cref="Autosaver"/> would otherwise save a private copy of the shared game and stall the
/// client in a long event. The patch leaves single-player and the host untouched.
/// </summary>
[HarmonyPatch]
static class GuestAutosaveSuppression {
	static MethodBase TargetMethod() => AccessTools.Method(typeof(Autosaver), "AutosaverTick");
	static bool Prefix() => !Session.LockstepIsGuest;
}
}
