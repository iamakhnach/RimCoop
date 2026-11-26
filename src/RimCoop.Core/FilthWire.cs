using System;
using System.Collections.Generic;
using System.IO;

namespace RimCoop.Core {
// The checkpoint save does not preserve every Filth object, so a joining peer receives the
// host's live filth layer and rebuilds it before the first lockstep batch.
public struct FilthEntry {
 public string Def;
 public int X;
 public int Z;
 public int Thickness;
 public int GrowTick;
 public int DisappearAfterTicks;
}

public static class FilthWire {
 public const int MaxEntries = 20000;
 const int MaxDefLength = 128;

 public static byte[] Encode(string map, IEnumerable<FilthEntry> entries) {
  if (string.IsNullOrEmpty(map)) throw new InvalidDataException("Filth map required");
  var list = new List<FilthEntry>(entries ?? Array.Empty<FilthEntry>());
  if (list.Count > MaxEntries) throw new InvalidDataException("Too many filth entries");
  return Wire.Payload(w => {
   Wire.Text(w, map);
   w.Write(list.Count);
   foreach (var e in list) {
    if (e.Def == null || e.Def.Length == 0 || e.Def.Length > MaxDefLength || e.Thickness < 1 || e.Thickness > 5) throw new InvalidDataException("Invalid filth entry");
    Wire.Text(w, e.Def);
    w.Write(e.X);
    w.Write(e.Z);
    w.Write((byte)e.Thickness);
    w.Write(e.GrowTick);
    w.Write(e.DisappearAfterTicks);
   }
  });
 }

 public static void Decode(byte[] data, out string map, out List<FilthEntry> entries) {
  var result = Wire.Decode(data, r => {
   string id = Wire.Text(r);
   int count = r.ReadInt32();
   if (string.IsNullOrEmpty(id) || count < 0 || count > MaxEntries) throw new InvalidDataException("Invalid filth snapshot");
   var list = new List<FilthEntry>(count);
   for (int i = 0; i < count; i++) {
    var e = new FilthEntry { Def = Wire.Text(r), X = r.ReadInt32(), Z = r.ReadInt32(), Thickness = r.ReadByte(), GrowTick = r.ReadInt32(), DisappearAfterTicks = r.ReadInt32() };
    if (e.Def.Length == 0 || e.Def.Length > MaxDefLength || e.Thickness < 1 || e.Thickness > 5) throw new InvalidDataException("Invalid filth entry");
    list.Add(e);
   }
   return Tuple.Create(id, list);
  });
  map = result.Item1;
  entries = result.Item2;
 }
}
}
