using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace RimCoop.Core {
public sealed class RepairFilth { public int Id, X, Z, Thickness, GrowTick, DisappearAfterTicks; public string Def = ""; }
public sealed class RepairMark { public string Def = "", Color = ""; public int Thing = -1, X, Z; }
public sealed class RepairSetting {
 public string Key = "", Hash = "";
 public List<KeyValuePair<string, string>> State = new List<KeyValuePair<string, string>>();
}
public sealed class RepairCells { public int Map, Id; public List<int> Cells = new List<int>(); }
public sealed class RepairFilthLayer { public int Map; public List<RepairFilth> Items = new List<RepairFilth>(); }
public sealed class RepairMarks { public int Map; public List<RepairMark> Items = new List<RepairMark>(); }

/// <summary>The host's values for the parts that differ, applied by one guest before batch <see cref="Batch"/>.</summary>
public sealed class RepairOrder {
 public long Checkpoint;
 public int Batch, Tick, NextThingId = -1;
 public bool Research;
 public string ResearchProject = "";
 public float ResearchProgress;
 public readonly List<RepairSetting> Settings = new List<RepairSetting>();
 public readonly List<RepairFilthLayer> Filth = new List<RepairFilthLayer>();
 public readonly List<RepairMarks> Marks = new List<RepairMarks>();
 public readonly List<RepairCells> Zones = new List<RepairCells>(), Areas = new List<RepairCells>();
}

public static class RepairWire {
 const int MaxRaw = 4 * 1024 * 1024, MaxList = 200000, MaxString = 1024 * 1024;

 /// <summary>Empty when the order does not fit one message: the caller resyncs instead.</summary>
 public static byte[] Encode(RepairOrder o) {
  var raw = Wire.Payload(w => {
   w.Write(o.Checkpoint); w.Write(o.Batch); w.Write(o.Tick); w.Write(o.NextThingId);
   w.Write(o.Research); w.Write(o.ResearchProject); w.Write(o.ResearchProgress);
   w.Write(o.Settings.Count);
   foreach (var s in o.Settings) { w.Write(s.Key); w.Write(s.Hash); w.Write(s.State.Count); foreach (var p in s.State) { w.Write(p.Key); w.Write(p.Value); } }
   w.Write(o.Filth.Count);
   foreach (var l in o.Filth) { w.Write(l.Map); w.Write(l.Items.Count); foreach (var f in l.Items) { w.Write(f.Id); w.Write(f.Def); w.Write(f.X); w.Write(f.Z); w.Write(f.Thickness); w.Write(f.GrowTick); w.Write(f.DisappearAfterTicks); } }
   w.Write(o.Marks.Count);
   foreach (var l in o.Marks) { w.Write(l.Map); w.Write(l.Items.Count); foreach (var m in l.Items) { w.Write(m.Def); w.Write(m.Color); w.Write(m.Thing); w.Write(m.X); w.Write(m.Z); } }
   Cells(w, o.Zones); Cells(w, o.Areas);
  });
  if (raw.Length > MaxRaw) return Array.Empty<byte>();
  using (var output = new MemoryStream()) {
   using (var deflate = new DeflateStream(output, CompressionLevel.Fastest, true)) deflate.Write(raw, 0, raw.Length);
   return output.Length > Wire.MaxFrame - 64 ? Array.Empty<byte>() : output.ToArray();
  }
 }

 public static RepairOrder Decode(byte[] packed) {
  using (var input = new MemoryStream(packed)) using (var deflate = new DeflateStream(input, CompressionMode.Decompress)) using (var raw = new MemoryStream()) {
   var buffer = new byte[8192]; int n;
   while ((n = deflate.Read(buffer, 0, buffer.Length)) > 0) { if (raw.Length + n > MaxRaw) throw new InvalidDataException("Repair too large"); raw.Write(buffer, 0, n); }
   raw.Position = 0;
   using (var r = new BinaryReader(raw, Encoding.UTF8)) {
    var o = new RepairOrder { Checkpoint = r.ReadInt64(), Batch = r.ReadInt32(), Tick = r.ReadInt32(), NextThingId = r.ReadInt32() };
    o.Research = r.ReadBoolean(); o.ResearchProject = Text(r); o.ResearchProgress = r.ReadSingle();
    for (int i = Count(r); i > 0; i--) {
     var s = new RepairSetting { Key = Text(r), Hash = Text(r) };
     for (int k = Count(r); k > 0; k--) { string key = Text(r); s.State.Add(new KeyValuePair<string, string>(key, Text(r))); }
     o.Settings.Add(s);
    }
    for (int i = Count(r); i > 0; i--) {
     var l = new RepairFilthLayer { Map = r.ReadInt32() };
     for (int k = Count(r); k > 0; k--) l.Items.Add(new RepairFilth { Id = r.ReadInt32(), Def = Text(r), X = r.ReadInt32(), Z = r.ReadInt32(), Thickness = r.ReadInt32(), GrowTick = r.ReadInt32(), DisappearAfterTicks = r.ReadInt32() });
     o.Filth.Add(l);
    }
    for (int i = Count(r); i > 0; i--) {
     var l = new RepairMarks { Map = r.ReadInt32() };
     for (int k = Count(r); k > 0; k--) l.Items.Add(new RepairMark { Def = Text(r), Color = Text(r), Thing = r.ReadInt32(), X = r.ReadInt32(), Z = r.ReadInt32() });
     o.Marks.Add(l);
    }
    Cells(r, o.Zones); Cells(r, o.Areas);
    if (raw.Position != raw.Length) throw new InvalidDataException("Trailing repair data");
    return o;
   }
  }
 }

 static void Cells(BinaryWriter w, List<RepairCells> list) {
  w.Write(list.Count);
  foreach (var c in list) { w.Write(c.Map); w.Write(c.Id); w.Write(c.Cells.Count); foreach (var cell in c.Cells) w.Write(cell); }
 }
 static void Cells(BinaryReader r, List<RepairCells> list) {
  for (int i = Count(r); i > 0; i--) {
   var c = new RepairCells { Map = r.ReadInt32(), Id = r.ReadInt32() };
   for (int k = Count(r); k > 0; k--) c.Cells.Add(r.ReadInt32());
   list.Add(c);
  }
 }
 static int Count(BinaryReader r) { int n = r.ReadInt32(); if (n < 0 || n > MaxList) throw new InvalidDataException("Invalid repair list"); return n; }
 static string Text(BinaryReader r) { string s = r.ReadString(); if (s.Length > MaxString) throw new InvalidDataException("Invalid repair text"); return s; }
}
}
