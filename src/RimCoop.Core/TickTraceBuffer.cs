using System;
using System.Collections.Generic;
using System.Globalization;

namespace RimCoop.Core {
 /// <summary>A bounded, chronologically ordered journal. The caller owns its simulation thread.</summary>
 public sealed class TickTraceBuffer {
  public const int Window = 450;
  public const int EventsPerTick = 12;
  const int MaxEventLength = 480;

  readonly Slot?[] slots = new Slot[Window];
  int newest = -1;

  sealed class Slot {
   internal readonly int Tick;
   internal readonly List<string> Events = new List<string>(EventsPerTick);
   internal bool Overflow;
   internal Slot(int tick) { Tick = tick; }
  }

  public void Clear() {
   Array.Clear(slots, 0, slots.Length);
   newest = -1;
  }

  public void Advance(int tick) {
   if (tick <= newest) return;
   int first = Math.Max(newest + 1, tick - Window + 1);
   for (int i = first; i < tick; i++) slots[i % Window] = null;
   slots[tick % Window] = null;
   newest = tick;
  }

  public bool Reserve(int tick) {
   if (tick < 0 || tick <= newest - Window) return false;
   Advance(tick);
   int index = tick % Window;
   var slot = slots[index];
   if (slot == null) slots[index] = slot = new Slot(tick);
   if (slot.Events.Count < EventsPerTick) return true;
   slot.Overflow = true;
   return false;
  }

  public void Add(int tick, string value) {
   if (!Reserve(tick)) return;
   if (value.Length > MaxEventLength) value = value.Substring(0, MaxEventLength) + "…";
   slots[tick % Window]!.Events.Add(value.Replace('\n', ' ').Replace('\r', ' '));
  }

  public IEnumerable<string> Lines(int tick, int window = Window) {
   for (int i = Math.Max(0, tick - Math.Min(window, Window) + 1); i <= tick; i++) {
    var slot = slots[i % Window];
    if (slot == null || slot.Tick != i) continue;
    string key = "operation." + i.ToString("D10", CultureInfo.InvariantCulture) + ".";
    for (int j = 0; j < slot.Events.Count; j++) yield return key + j.ToString("D2", CultureInfo.InvariantCulture) + "=" + slot.Events[j];
    if (slot.Overflow) yield return key + "overflow=1";
   }
  }
 }
}
