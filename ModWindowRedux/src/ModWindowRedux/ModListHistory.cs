using System;
using System.Collections.Generic;
using System.Linq;

namespace ModWindowRedux {
/// <summary>What differs between two load orders.</summary>
public sealed class ModListChanges {
 public readonly List<string> Enabled = new List<string>(), Disabled = new List<string>(), Moved = new List<string>();
 public int Count => Enabled.Count + Disabled.Count + Moved.Count;

 public static ModListChanges Between(IReadOnlyList<string> before, IReadOnlyList<string> after) {
  var result = new ModListChanges();
  var was = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
  for (int i = 0; i < before.Count; i++) was[before[i]] = i;
  var now = new HashSet<string>(after, StringComparer.OrdinalIgnoreCase);
  result.Disabled.AddRange(before.Where(id => !now.Contains(id)));
  result.Enabled.AddRange(after.Where(id => !was.ContainsKey(id)));
  // A mod moved when it is outside the longest run of mods that kept their order: moving one mod names that one,
  // not every mod it passed.
  var kept = after.Where(was.ContainsKey).ToList();
  var ends = new List<int>(); var back = new int[kept.Count];
  for (int i = 0; i < kept.Count; i++) {
   int low = 0, high = ends.Count;
   while (low < high) { int mid = (low + high) / 2; if (was[kept[ends[mid]]] < was[kept[i]]) low = mid + 1; else high = mid; }
   back[i] = low > 0 ? ends[low - 1] : -1;
   if (low == ends.Count) ends.Add(i); else ends[low] = i;
  }
  var still = new HashSet<int>();
  for (int i = ends.Count > 0 ? ends[ends.Count - 1] : -1; i >= 0; i = back[i]) still.Add(i);
  for (int i = 0; i < kept.Count; i++) if (!still.Contains(i)) result.Moved.Add(kept[i]);
  return result;
 }
}

/// <summary>Undo and redo of the enabled mods and their order while the mod window is open.</summary>
public sealed class ModListHistory {
 const int Kept = 100;
 readonly List<string[]> undo = new List<string[]>(), redo = new List<string[]>();
 string[]? current;

 /// <summary>The list the window was opened with.</summary>
 public string[] Opened { get; private set; } = new string[0];
 public bool CanUndo => undo.Count > 0;
 public bool CanRedo => redo.Count > 0;

 public void Reset() { undo.Clear(); redo.Clear(); current = null; Opened = new string[0]; }

 /// <summary>Called with the list as it is now; a difference from the last call is one step.</summary>
 public void Record(IReadOnlyList<string> list) {
  if (current == null) { current = list.ToArray(); Opened = current; return; }
  if (current.SequenceEqual(list)) return;
  Push(undo, current);
  redo.Clear();
  current = list.ToArray();
 }

 /// <summary>The list to put back, or null when there is nothing to undo.</summary>
 public string[]? Undo() => Step(undo, redo);
 public string[]? Redo() => Step(redo, undo);

 /// <summary>What the game made of a restored list (a mod may be gone by now): not a new step.</summary>
 public void Restored(IReadOnlyList<string> list) => current = list.ToArray();

 string[]? Step(List<string[]> from, List<string[]> to) {
  if (from.Count == 0 || current == null) return null;
  Push(to, current);
  current = from[from.Count - 1];
  from.RemoveAt(from.Count - 1);
  return current;
 }

 static void Push(List<string[]> stack, string[] list) {
  stack.Add(list);
  if (stack.Count > Kept) stack.RemoveAt(0);
 }
}
}
