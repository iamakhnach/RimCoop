using System;
using System.Collections.Generic;
using System.IO;

namespace RimCoop.Core {
// Pawn_PathFollower.ExposeData does not save curPath, so a loaded pawn loses its path and
// stalls for one tick. The host ships the remaining path nodes with the checkpoint handshake.
public struct PathCell { public int X; public int Z; }

public struct PatherEntry {
 public int Pawn;
 public int NextX;
 public int NextZ;
 public float CostLeft;
 public float CostTotal;
 public int LastMovedTick;
 public List<PathCell> Nodes;
}

public static class PatherWire {
 public const int MaxEntries = 4096;
 public const int MaxNodes = 512;

 public static byte[] Encode(string map, IEnumerable<PatherEntry> entries) {
  if (string.IsNullOrEmpty(map)) throw new InvalidDataException("Pather map required");
  var list = new List<PatherEntry>(entries ?? Array.Empty<PatherEntry>());
  if (list.Count > MaxEntries) throw new InvalidDataException("Too many pather entries");
  return Wire.Payload(w => {
   Wire.Text(w, map);
   w.Write(list.Count);
   foreach (var e in list) {
    if (e.Pawn < 1 || e.Nodes == null || e.Nodes.Count == 0 || e.Nodes.Count > MaxNodes) throw new InvalidDataException("Invalid pather entry");
    w.Write(e.Pawn);
    w.Write(e.NextX);
    w.Write(e.NextZ);
    w.Write(e.CostLeft);
    w.Write(e.CostTotal);
    w.Write(e.LastMovedTick);
    w.Write((ushort)e.Nodes.Count);
    foreach (var n in e.Nodes) { w.Write(n.X); w.Write(n.Z); }
   }
  });
 }

 public static void Decode(byte[] data, out string map, out List<PatherEntry> entries) {
  var result = Wire.Decode(data, r => {
   string id = Wire.Text(r);
   int count = r.ReadInt32();
   if (string.IsNullOrEmpty(id) || count < 0 || count > MaxEntries) throw new InvalidDataException("Invalid pather snapshot");
   var list = new List<PatherEntry>(count);
   for (int i = 0; i < count; i++) {
    var e = new PatherEntry { Pawn = r.ReadInt32(), NextX = r.ReadInt32(), NextZ = r.ReadInt32(), CostLeft = r.ReadSingle(), CostTotal = r.ReadSingle(), LastMovedTick = r.ReadInt32() };
    int nodes = r.ReadUInt16();
    if (e.Pawn < 1 || nodes < 1 || nodes > MaxNodes || float.IsNaN(e.CostLeft) || float.IsNaN(e.CostTotal) || e.CostTotal < 0f) throw new InvalidDataException("Invalid pather entry");
    e.Nodes = new List<PathCell>(nodes);
    for (int n = 0; n < nodes; n++) e.Nodes.Add(new PathCell { X = r.ReadInt32(), Z = r.ReadInt32() });
    list.Add(e);
   }
   return Tuple.Create(id, list);
  });
  map = result.Item1;
  entries = result.Item2;
 }
}
}
