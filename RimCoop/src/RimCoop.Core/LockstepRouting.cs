using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace RimCoop.Core {
/// <summary>Where an accepted command runs while a lockstep session controls the clock.</summary>
public enum LockRoute : byte {
 /// <summary>Placed into the next step batch and executed identically on every peer.</summary>
 Queue = 0,
 /// <summary>Read-only request answered by the host at once; it never changes the shared game.</summary>
 HostOnly = 1,
 /// <summary>Not synchronized yet. Executing it on the host alone would desynchronize the peers.</summary>
 Reject = 2
}

/// <summary>
/// Decides how each command kind is executed under lockstep. Objects are addressed by keys derived
/// from the game's load IDs, so they resolve on every peer. Commands that depend on host-only UI
/// state (native dialogs, host-side float menus, trade and caravan drafts) are still rejected.
/// </summary>
public static class LockstepRouting {
 public const string NotSynchronized = "Not synchronized in co-op yet; use this on a single-player save";

 public static LockRoute Route(Intent c, out string reason) {
  reason = "";
  switch (c.Action) {
   case ActionKind.World:
    if (c.Value == (int)WorldAction.SelectMap || c.Value == (int)WorldAction.Refresh || c.Value == (int)WorldAction.Quest) return LockRoute.HostOnly;
    reason = "Caravans, trade and quest decisions are " + Lower(NotSynchronized); return LockRoute.Reject;
   case ActionKind.Info:
    if (c.Value == (int)InfoAction.Object || c.Value == (int)InfoAction.Letter) return LockRoute.HostOnly;
    reason = "Dismissing letters is " + Lower(NotSynchronized); return LockRoute.Reject;
   case ActionKind.Building:
    if (c.Value == (int)BuildingAction.Inspect) return LockRoute.HostOnly;
    // Native confirmation dialogs (bed conversion) exist only on the host.
    if (c.Value == (int)BuildingAction.Dialog || c.Value == (int)BuildingAction.Setting && c.Stuff == "bedtype") {
     reason = "Bed owner type changes need a native confirmation and are " + Lower(NotSynchronized); return LockRoute.Reject;
    }
    return LockRoute.Queue;
   case ActionKind.PolicyEdit:
    return c.Value == (int)PolicyEditAction.Inspect ? LockRoute.HostOnly : LockRoute.Queue;
   case ActionKind.PawnCare:
    switch ((PawnCareAction)c.Value) {
     case PawnCareAction.Inspect: case PawnCareAction.Options: return LockRoute.HostOnly;
     case PawnCareAction.Invoke: case PawnCareAction.Dialog:
      reason = "Use the right-click menu for this interaction; host-side menus are " + Lower(NotSynchronized); return LockRoute.Reject;
     default: return LockRoute.Queue;
    }
   case ActionKind.PawnPolicy:
   case ActionKind.Bill:
    return LockRoute.Queue;
   case ActionKind.Research:
    return c.Value == 2 ? LockRoute.HostOnly : LockRoute.Queue;
   default:
    return LockRoute.Queue;
  }
 }

 static string Lower(string text) => text.Length == 0 ? text : char.ToLowerInvariant(text[0]) + text.Substring(1);
}

/// <summary>One entry of a grouped designation or placement: a cell, or a thing by its ID.</summary>
public struct BatchTarget {
 public int X, Z, Thing;
 public bool IsThing => Thing != 0;
}

/// <summary>
/// Compact text list carried in <see cref="Intent.Option"/> for <see cref="ActionKind.DesignateMany"/>
/// and <see cref="ActionKind.BuildMany"/>: "x,z" for a cell, "#id" for a thing, separated by ';'.
/// A drag over many cells becomes one command instead of one network frame per cell.
/// </summary>
public static class TargetList {
 /// <summary>Upper bound that keeps the encoded list under the 8 KiB text limit.</summary>
 public const int MaxEntries = 600;

 public static string Encode(IList<BatchTarget> targets) {
  if (targets == null || targets.Count == 0 || targets.Count > MaxEntries) throw new InvalidDataException("Invalid target list size");
  var sb = new StringBuilder();
  for (int i = 0; i < targets.Count; i++) {
   if (i > 0) sb.Append(';');
   var t = targets[i];
   if (t.IsThing) { if (t.Thing < 0) throw new InvalidDataException("Invalid thing ID"); sb.Append('#').Append(t.Thing.ToString(CultureInfo.InvariantCulture)); }
   else { if (t.X < 0 || t.Z < 0) throw new InvalidDataException("Invalid cell"); sb.Append(t.X.ToString(CultureInfo.InvariantCulture)).Append(',').Append(t.Z.ToString(CultureInfo.InvariantCulture)); }
  }
  return sb.ToString();
 }

 public static List<BatchTarget> Decode(string text) {
  if (string.IsNullOrEmpty(text)) throw new InvalidDataException("Empty target list");
  var parts = text.Split(';');
  if (parts.Length > MaxEntries) throw new InvalidDataException("Too many targets");
  var result = new List<BatchTarget>(parts.Length);
  foreach (var part in parts) {
   if (part.Length > 1 && part[0] == '#') {
    if (!int.TryParse(part.Substring(1), NumberStyles.None, CultureInfo.InvariantCulture, out int id) || id <= 0) throw new InvalidDataException("Invalid thing target");
    result.Add(new BatchTarget { Thing = id });
    continue;
   }
   int comma = part.IndexOf(',');
   if (comma <= 0 || comma == part.Length - 1
    || !int.TryParse(part.Substring(0, comma), NumberStyles.None, CultureInfo.InvariantCulture, out int x)
    || !int.TryParse(part.Substring(comma + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int z)
    || x > 10000 || z > 10000) throw new InvalidDataException("Invalid cell target");
   result.Add(new BatchTarget { X = x, Z = z });
  }
  return result;
 }
}
}
