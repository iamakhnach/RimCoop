using System;
using System.Collections.Generic;
using System.IO;
namespace RimCoop.Core {
/// <summary>A player in the session as everyone sees it.</summary>
public sealed class RosterEntry {
 public string Name = "";
 public bool Host, You;
 public RosterState State;
 public LinkStats Link;
 public int PingMs { get => Link.PingMs; set => Link.PingMs = value; }
}

/// <summary>Observed traffic and latency on an ordered, reliable connection.</summary>
public struct LinkStats {
 public int PingMs, JitterMs, StepAckMs, TickBacklog;
 public int SendBytesPerSecond, ReceiveBytesPerSecond;
 public int ProbesAnswered, ProbesTimedOut, OutgoingFrames, IncomingFrames;

 internal void Write(BinaryWriter writer) {
  writer.Write(PingMs); writer.Write(JitterMs); writer.Write(StepAckMs); writer.Write(TickBacklog);
  writer.Write(SendBytesPerSecond); writer.Write(ReceiveBytesPerSecond);
  writer.Write(ProbesAnswered); writer.Write(ProbesTimedOut);
  writer.Write(OutgoingFrames); writer.Write(IncomingFrames);
 }

 internal static LinkStats Read(BinaryReader reader) => new LinkStats {
  PingMs = reader.ReadInt32(), JitterMs = reader.ReadInt32(), StepAckMs = reader.ReadInt32(), TickBacklog = reader.ReadInt32(),
  SendBytesPerSecond = reader.ReadInt32(), ReceiveBytesPerSecond = reader.ReadInt32(),
  ProbesAnswered = reader.ReadInt32(), ProbesTimedOut = reader.ReadInt32(),
  OutgoingFrames = reader.ReadInt32(), IncomingFrames = reader.ReadInt32(),
 };
}
public enum RosterState : byte { Connecting = 0, Loading = 1, Playing = 2, InLobby = 3 }

/// <summary>Player names: a guest sends its name (Profile), the host sends the list of players (Roster).</summary>
public static class RosterWire {
 public const int MaxName = 40, MaxPlayers = 16;
 public static string CleanName(string? name) {
  var chars = new List<char>();
  foreach (var c in (name ?? "").Trim()) if (!char.IsControl(c) && chars.Count < MaxName) chars.Add(c);
  return new string(chars.ToArray());
 }
 /// <summary>The name, with a number when another player already has it: the host picks players (to remove
 /// one, for example) by name. An empty name stays empty.</summary>
 public static string UniqueName(string name, IEnumerable<string> taken) {
  var used = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);
  if (name.Length == 0 || !used.Contains(name)) return name;
  for (int n = 2; ; n++) {
   string suffix = " (" + n + ")";
   string candidate = name.Substring(0, Math.Min(name.Length, MaxName - suffix.Length)) + suffix;
   if (!used.Contains(candidate)) return candidate;
  }
 }
 public static byte[] Profile(string name) => Wire.Payload(w => Wire.Text(w, CleanName(name)));
 public static string Profile(byte[] bytes) => Wire.Decode(bytes, r => { var n = Wire.Text(r); if (n.Length > MaxName * 2) throw new InvalidDataException("Name too long"); return CleanName(n); });
 /// <param name="you">Index of the receiving player in the list (-1 for none).</param>
 /// <param name="guestCheats">What the host allows guests: 0 no cheats, 1 the host only, 2 every player.</param>
 public static byte[] Encode(IList<RosterEntry> players, int you, byte guestCheats = 0) => Wire.Payload(w => {
  if (players.Count > MaxPlayers) throw new InvalidDataException("Too many players");
  w.Write((byte)players.Count);
  for (int i = 0; i < players.Count; i++) { Wire.Text(w, CleanName(players[i].Name)); w.Write(players[i].Host); w.Write((byte)players[i].State); w.Write(i == you); players[i].Link.Write(w); }
  w.Write(guestCheats);
 });
 public static List<RosterEntry> Decode(byte[] bytes) => Decode(bytes, out _);
 public static List<RosterEntry> Decode(byte[] bytes, out byte guestCheats) {
  byte cheats = 0;
  var list = Wire.Decode(bytes, r => {
  int n = r.ReadByte(); if (n > MaxPlayers) throw new InvalidDataException("Too many players");
  var list = new List<RosterEntry>();
  for (int i = 0; i < n; i++) {
   var e = new RosterEntry { Name = CleanName(Wire.Text(r)), Host = r.ReadBoolean() };
   byte state = r.ReadByte(); if (!Enum.IsDefined(typeof(RosterState), state)) throw new InvalidDataException("Invalid player state");
   e.State = (RosterState)state; e.You = r.ReadBoolean(); e.Link = LinkStats.Read(r);
   list.Add(e);
  }
  cheats = r.ReadByte(); if (cheats > 2) throw new InvalidDataException("Invalid cheat access");
  return list;
 });
  guestCheats = cheats;
  return list;
 }
}

/// <summary>Where a player's mouse and camera are on the map (shown to the other players).</summary>
public sealed class CursorInfo {
 public string Name = ""; public int Map = -1; public float X, Z, CamX, CamZ; public byte Color;
 /// <summary>Looking at the world map: the tile under the mouse (-1: none) and its planet layer.</summary>
 public bool World; public int Tile = -1, Layer;
 /// <summary>What the player has selected: things on the map (ids) and world objects (ids).</summary>
 public List<int> Things = new List<int>(), WorldObjects = new List<int>();
 /// <summary>The host is moving the gravship's landing spot (Odyssey): guests draw the ship at this cursor.</summary>
 public bool PlacingGravship;
 /// <summary>The building tool in hand (def name; empty: none), its material, rotation and the cells being dragged.</summary>
 public string PlacingDef = "", PlacingStuff = "";
 public byte PlacingRot;
 public List<(int x, int z)> DragCells = new List<(int, int)>();
 /// <summary>Any other map tool in hand (zones, areas, orders). DragRect: DragCells holds two opposite corners.</summary>
 public bool UsingTool, DragRect;
 /// <summary>Set by the host: the song it plays (def name; empty: silence) and the seconds into it. Guests play the same.</summary>
 public bool ReportsMusic; public string Song = ""; public float SongTime;
}
public static class CursorWire {
 public const int MaxCursors = 16;
 public const int MaxSelected = 64;
 public const int MaxDragCells = 128, MaxDefName = 128;
 public static byte[] Own(CursorInfo c) => Wire.Payload(w => { w.Write(c.Map); w.Write(c.X); w.Write(c.Z); w.Write(c.CamX); w.Write(c.CamZ); Extra(w, c); });
 public static CursorInfo Own(byte[] bytes) => Wire.Decode(bytes, r => {
  var c = new CursorInfo { Map = r.ReadInt32(), X = r.ReadSingle(), Z = r.ReadSingle(), CamX = r.ReadSingle(), CamZ = r.ReadSingle() };
  if (!Finite(c.X) || !Finite(c.Z) || !Finite(c.CamX) || !Finite(c.CamZ)) throw new InvalidDataException("Invalid cursor");
  Extra(r, c);
  return c;
 });
 static void Extra(BinaryWriter w, CursorInfo c) {
  w.Write(c.World); w.Write(c.Tile); w.Write(c.Layer);
  Ids(w, c.Things); Ids(w, c.WorldObjects);
  w.Write(c.PlacingGravship);
  w.Write(c.ReportsMusic);
  if (c.ReportsMusic) { Wire.Text(w, c.Song.Length <= MaxDefName ? c.Song : ""); w.Write(c.SongTime); }
  w.Write(c.UsingTool); w.Write(c.DragRect);
  int cells = Math.Min(c.DragCells.Count, MaxDragCells); w.Write((byte)cells);
  for (int i = 0; i < cells; i++) { w.Write((short)c.DragCells[i].x); w.Write((short)c.DragCells[i].z); }
  bool placing = c.PlacingDef.Length > 0 && c.PlacingDef.Length <= MaxDefName && c.PlacingStuff.Length <= MaxDefName;
  w.Write(placing);
  if (!placing) return;
  Wire.Text(w, c.PlacingDef); Wire.Text(w, c.PlacingStuff); w.Write(c.PlacingRot);
 }
 static void Ids(BinaryWriter w, List<int> ids) { int n = Math.Min(ids.Count, MaxSelected); w.Write((byte)n); for (int i = 0; i < n; i++) w.Write(ids[i]); }
 static void Extra(BinaryReader r, CursorInfo c) {
  c.World = r.ReadBoolean(); c.Tile = r.ReadInt32(); c.Layer = r.ReadInt32();
  c.Things = Ids(r); c.WorldObjects = Ids(r);
  c.PlacingGravship = r.ReadBoolean();
  c.ReportsMusic = r.ReadBoolean();
  if (c.ReportsMusic) {
   c.Song = DefName(r); c.SongTime = r.ReadSingle();
   if (!Finite(c.SongTime) || c.SongTime < 0f) throw new InvalidDataException("Invalid song time");
  }
  c.UsingTool = r.ReadBoolean(); c.DragRect = r.ReadBoolean();
  int cells = r.ReadByte(); if (cells > MaxDragCells || c.DragRect && cells != 2) throw new InvalidDataException("Invalid drag");
  for (int i = 0; i < cells; i++) c.DragCells.Add((r.ReadInt16(), r.ReadInt16()));
  if (!r.ReadBoolean()) return;
  c.PlacingDef = DefName(r); c.PlacingStuff = DefName(r); c.PlacingRot = r.ReadByte();
  if (c.PlacingRot > 3) throw new InvalidDataException("Invalid placement");
 }
 static string DefName(BinaryReader r) {
  var name = Wire.Text(r); if (name.Length > MaxDefName) throw new InvalidDataException("Invalid def name");
  return name;
 }
 static List<int> Ids(BinaryReader r) {
  int n = r.ReadByte(); if (n > MaxSelected) throw new InvalidDataException("Too many selected objects");
  var list = new List<int>(n);
  for (int i = 0; i < n; i++) list.Add(r.ReadInt32());
  return list;
 }
 public static byte[] Encode(IList<CursorInfo> list) => Wire.Payload(w => {
  if (list.Count > MaxCursors) throw new InvalidDataException("Too many cursors");
  w.Write((byte)list.Count);
  foreach (var c in list) { Wire.Text(w, RosterWire.CleanName(c.Name)); w.Write(c.Map); w.Write(c.X); w.Write(c.Z); w.Write(c.CamX); w.Write(c.CamZ); w.Write(c.Color); Extra(w, c); }
 });
 public static List<CursorInfo> Decode(byte[] bytes) => Wire.Decode(bytes, r => {
  int n = r.ReadByte(); if (n > MaxCursors) throw new InvalidDataException("Too many cursors");
  var list = new List<CursorInfo>();
  for (int i = 0; i < n; i++) {
   var c = new CursorInfo { Name = RosterWire.CleanName(Wire.Text(r)), Map = r.ReadInt32(), X = r.ReadSingle(), Z = r.ReadSingle(), CamX = r.ReadSingle(), CamZ = r.ReadSingle(), Color = r.ReadByte() };
   if (!Finite(c.X) || !Finite(c.Z) || !Finite(c.CamX) || !Finite(c.CamZ)) throw new InvalidDataException("Invalid cursor");
   Extra(r, c);
   list.Add(c);
  }
  return list;
 });
 static bool Finite(float f) => !float.IsNaN(f) && !float.IsInfinity(f) && Math.Abs(f) < 100000f;
}
}
