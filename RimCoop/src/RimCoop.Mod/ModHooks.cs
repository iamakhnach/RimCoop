using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using RimCoop.Core;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// What the support of third-party mods plugs into. RimCoop itself (the game and the DLCs) reaches that
/// support only through these, and each does nothing when nobody has set it. RimCoop Connector sets them
/// (RimCoopConnector/src/RimCoop.Connector.Support/ConnectorModule.cs).
/// </summary>
internal static class ModHooks {
 /// <summary>RimCoop Connector has started.</summary>
 internal static bool Connected => Register != null;

 /// <summary>After the game has loaded and the patches are in place.</summary>
 internal static Action? Register, Rewrite;
 /// <summary>Every frame.</summary>
 internal static Action? Update;
 /// <summary>At startup, on the main thread with everything loaded.</summary>
 internal static Action? StartupCheck;
 /// <summary>Before a batch of the shared simulation runs.</summary>
 internal static Action? SimulationBatch;
 /// <summary>A mod waits for the host to decide something that must happen before the next tick.</summary>
 internal static Func<bool>? HoldsClock;
 /// <summary>What a mod's targeting cursor places, written into this player's cursor so the others see its ghost.</summary>
 internal static Action<RimCoop.Core.CursorInfo>? OwnAim;
 /// <summary>Names a mod's trader that is not an object of the game ("mod:…"), and finds it again on every computer.</summary>
 internal static Func<RimWorld.ITrader, string?>? TraderAddress;
 internal static Func<string, RimWorld.ITrader?>? ResolveTrader;
 /// <summary>Around a replayed deal, for mods that keep what is in the trade cart outside the deal: forget it before
 /// a deal is set up, and count it again once the deal's numbers are set.</summary>
 internal static Action? TradeCartForget, TradeCartCount;

 /// <summary>A mod synchronizes this method itself.</summary>
 internal static Func<MethodBase, bool>? SyncedByMod;

 // ---- settings kept outside Mod_*.xml, compared between players ----
 internal static Func<IEnumerable<KeyValuePair<string, string>>>? SharedSettings;
 /// <summary>The name to show for a setting the host can hand over, or null when the key is not one.</summary>
 internal static Func<string, string?>? SettingName;
 internal static Action<string, string>? ApplySetting;

 /// <summary>Gizmos of mods that edit a setting while they draw: the gizmo type and the field holding the object it edits (a comp or a gene).</summary>
 internal static Func<IEnumerable<KeyValuePair<Type, FieldInfo>>>? EditedGizmos;

 // ---- compatibility marks and the catalogue ----
 internal static Func<ModMetaData, (ModCompatStatus Status, Color Color)?>? Compat;
 internal static Action? OpenCatalog;
 /// <summary>Draws the compatibility tag of a mod at the right end of its card, which keeps a column for it.</summary>
 internal static Action<UnityEngine.Rect, ModMetaData>? RowBadge;

 /// <summary>Host: false when a guest's synchronized mod call is one the mod leaves to the host or to debugging.
 /// The mod's own checks run where the button is pressed, which a changed client can skip.</summary>
 internal static Func<RimCoop.Core.Intent, bool>? GuestMayCall;

 /// <summary>Every player: a checkpoint of the colony is about to be loaded.</summary>
 internal static Action? ColonyReloading;

 // ---- editor mods ----
 internal static Func<bool>? EditorPresent;
 /// <summary>Host: turns a finished draft into operations on its pawn. Gives the problem (empty when there is none), the operations and the parts that cannot be carried over.</summary>
 internal static Func<RimCoop.Core.PawnPatch, (string Problem, System.Collections.Generic.List<string[]> Ops, string Skipped)>? PlanDraft;
 /// <summary>This player's draft of the pawn was applied or refused.</summary>
 internal static Action<int, bool>? DraftAnswered;
 /// <summary>The starting colonists were replaced by copies: (before, after).</summary>
 internal static Action<List<Pawn>, List<Pawn>>? StartingPawnsReplaced;
}
}
