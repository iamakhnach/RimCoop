using System;
using UnityEngine;
using Verse;

namespace ModWindowRedux {
/// <summary>How well a mod is marked by something that knows (nobody here: the window shows no marks by itself).</summary>
internal enum ModCompatStatus { Native = 0, Limited = 1, CodeOnly = 2, Unsupported = 3 }

/// <summary>What other mods may plug into the window. Each does nothing while nobody has set it.</summary>
internal static class ModHooks {
 internal static Func<ModMetaData, (ModCompatStatus Status, Color Color)?>? Compat;
 internal static Action? OpenCatalog;
 /// <summary>Draws a tag of a mod at the right end of its card, which keeps a column for it.</summary>
 internal static Action<Rect, ModMetaData>? RowBadge;
}
}
