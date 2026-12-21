using System;
using System.Collections.Generic;
using System.IO;
namespace RimCoop.Core {
public sealed class LobbyLine {public string Author="",Text="";}
public sealed class LobbyUiField {public string Name="",Type="",Value="";}
public sealed class LobbyState {public string Phase="Lobby",Page="",PageType="",Summary="",Save="",Address="",Code="",Scenario="",Storyteller="",Difficulty="";public int Port,Players,MapSize,StartingTile=-1;public List<LobbyUiField> UiFields=new List<LobbyUiField>(),WorldFields=new List<LobbyUiField>();public List<LobbyLine> Chat=new List<LobbyLine>();
 /// <summary>The type of the window above the host's setup page; guests rebuild the ones they can.</summary>
 public string Overlay="";
 /// <summary>The planet tile the host has selected (-1: none), the host's world fingerprint and its factions ("def:loadID;…").</summary>
 public int SelectedTile=-1;public string WorldSignature="",FactionIds="";
 /// <summary>The host's game setup data (GameInitData: map size, season, permadeath, pawn count…).</summary>
 public List<LobbyUiField> InitFields=new List<LobbyUiField>();
 /// <summary>What keeps the host busy right now ("" none): "map", "world", "load|save name" or "other|text key"; guests show a loading screen meanwhile.</summary>
 public string Busy="";
 /// <summary>The fields of the dialog above the host's page (<see cref="Overlay"/>) when guests can draw that dialog themselves.</summary>
 public List<LobbyUiField> OverlayFields=new List<LobbyUiField>();
 /// <summary>The host's saves for the lobby's "load a save" list: "name\tdate" per line (newest first).</summary>
 public string Saves="";
 /// <summary>Text of a menu or window above the host's page that guests cannot rebuild: "menu" or "window", then one line per entry.</summary>
 public string Peek="";
 /// <summary>On the starting site page: the tile each player has selected, "name\tcolor index\ttile" per line.</summary>
 public string Marks="";}
public static class LobbyWire {
 public static byte[] Encode(LobbyState s)=>Wire.Payload(w=>{foreach(var t in new[]{s.Phase,s.Page,s.PageType,s.Summary,s.Save,s.Address,s.Code,s.Scenario,s.Storyteller,s.Difficulty})Wire.Text(w,t);w.Write(s.Port);w.Write(s.Players);w.Write(s.MapSize);w.Write(s.StartingTile);WriteFields(w,s.UiFields);WriteFields(w,s.WorldFields);Wire.Text(w,s.Overlay);w.Write(s.SelectedTile);Wire.Text(w,s.WorldSignature);Wire.Text(w,s.FactionIds);WriteFields(w,s.InitFields);if(s.Chat.Count>64)throw new InvalidDataException("Lobby chat too large");w.Write(s.Chat.Count);foreach(var line in s.Chat){Wire.Text(w,line.Author);Wire.Text(w,line.Text);}Wire.Text(w,s.Busy);WriteFields(w,s.OverlayFields);Wire.Text(w,s.Saves);Wire.Text(w,s.Marks);Wire.Text(w,s.Peek);});
 static void WriteFields(BinaryWriter w,List<LobbyUiField> fields){if(fields.Count>128)throw new InvalidDataException("Lobby UI has too many fields");w.Write(fields.Count);foreach(var field in fields){Wire.Text(w,field.Name);Wire.Text(w,field.Type);Wire.Text(w,field.Value);}}
 static List<LobbyUiField> ReadFields(BinaryReader r){int n=r.ReadInt32();if(n<0||n>128)throw new InvalidDataException("Invalid lobby UI field count");var fields=new List<LobbyUiField>();for(int i=0;i<n;i++){var field=new LobbyUiField{Name=Wire.Text(r),Type=Wire.Text(r),Value=Wire.Text(r)};if(field.Name.Length>128||field.Type.Length>256||field.Value.Length>2048)throw new InvalidDataException("Invalid lobby UI field");fields.Add(field);}return fields;}
 public static LobbyState Decode(byte[] bytes)=>Wire.Decode(bytes,r=>{var s=new LobbyState{Phase=Wire.Text(r),Page=Wire.Text(r),PageType=Wire.Text(r),Summary=Wire.Text(r),Save=Wire.Text(r),Address=Wire.Text(r),Code=Wire.Text(r),Scenario=Wire.Text(r),Storyteller=Wire.Text(r),Difficulty=Wire.Text(r),Port=r.ReadInt32(),Players=r.ReadInt32(),MapSize=r.ReadInt32(),StartingTile=r.ReadInt32()};if(s.Players<1||s.Players>9||s.Address.Length>128||s.Code.Length>6||s.Port<0||s.Port>65535||s.MapSize<0||s.MapSize>10000||s.StartingTile< -1)throw new InvalidDataException("Invalid lobby state");s.UiFields=ReadFields(r);s.WorldFields=ReadFields(r);s.Overlay=Wire.Text(r);s.SelectedTile=r.ReadInt32();s.WorldSignature=Wire.Text(r);s.FactionIds=Wire.Text(r);s.InitFields=ReadFields(r);if(s.Overlay.Length>256||s.SelectedTile< -1||s.WorldSignature.Length>128)throw new InvalidDataException("Invalid lobby state");int n=r.ReadInt32();if(n<0||n>64)throw new InvalidDataException("Invalid lobby chat");for(int i=0;i<n;i++){var line=new LobbyLine{Author=Wire.Text(r),Text=Wire.Text(r)};if(line.Author.Length>80||line.Text.Length>320)throw new InvalidDataException("Invalid lobby chat");s.Chat.Add(line);}s.Busy=Wire.Text(r);if(s.Busy.Length>300)throw new InvalidDataException("Invalid lobby state");s.OverlayFields=ReadFields(r);s.Saves=Wire.Text(r);s.Marks=Wire.Text(r);s.Peek=Wire.Text(r);if(s.Saves.Length>12000||s.Marks.Length>4000||s.Peek.Length>4000)throw new InvalidDataException("Invalid lobby state");return s;});
 public static byte[] Chat(string text)=>Wire.Payload(w=>Wire.Text(w,text));
 public static string Chat(byte[] bytes)=>Wire.Decode(bytes,r=>{var text=Wire.Text(r);if(text.Length>320)throw new InvalidDataException("Lobby message too long");return text;});
}

/// <summary>
/// The host's screen while the host sets up a new colony (scenario, storyteller, world, site, pawns, any
/// mod's window): a JPEG with the host's mouse position, shown to guests read only. A message without an
/// image only moves the host's cursor. The guest acknowledges each message; the host sends the next one
/// only then, so a slow connection gets fewer frames instead of a growing queue.
/// </summary>
public sealed class LobbyScreen { public int Message, Width, Height; public float CursorX = -1f, CursorY = -1f; public byte[] Jpeg = Array.Empty<byte>(); }
public static class LobbyScreenWire {
 public const int MaxImage = 900 * 1024, MaxSide = 8192;
 public static byte[] Encode(LobbyScreen s) => Wire.Payload(w => {
  if (s.Jpeg.Length > MaxImage) throw new InvalidDataException("Screen image too large");
  w.Write(s.Message); w.Write(s.Width); w.Write(s.Height); w.Write(s.CursorX); w.Write(s.CursorY); w.Write(s.Jpeg.Length); w.Write(s.Jpeg);
 });
 public static LobbyScreen Decode(byte[] bytes) => Wire.Decode(bytes, r => {
  var s = new LobbyScreen { Message = r.ReadInt32(), Width = r.ReadInt32(), Height = r.ReadInt32(), CursorX = r.ReadSingle(), CursorY = r.ReadSingle() };
  int n = r.ReadInt32();
  if (s.Message < 1 || s.Width < 0 || s.Height < 0 || s.Width > MaxSide || s.Height > MaxSide || n < 0 || n > MaxImage || !Cursor(s.CursorX) || !Cursor(s.CursorY)) throw new InvalidDataException("Invalid screen frame");
  s.Jpeg = r.ReadBytes(n); if (s.Jpeg.Length != n) throw new EndOfStreamException();
  return s;
 });
 static bool Cursor(float v) => v == -1f || (v >= 0f && v <= 1f);
 public static byte[] Ack(int message) => Wire.Payload(w => w.Write(message));
 public static int Ack(byte[] bytes) => Wire.Decode(bytes, r => { int m = r.ReadInt32(); if (m < 1) throw new InvalidDataException("Invalid screen acknowledgement"); return m; });
 /// <summary>A guest points at a place on the host's screen (0..1 from the top left).</summary>
 public static byte[] Point(float x, float y) => Wire.Payload(w => { w.Write(x); w.Write(y); });
 public static void Point(byte[] bytes, out float x, out float y) {
  var p = Wire.Decode(bytes, r => (r.ReadSingle(), r.ReadSingle()));
  if (!(p.Item1 >= 0f && p.Item1 <= 1f && p.Item2 >= 0f && p.Item2 <= 1f)) throw new InvalidDataException("Invalid point");
  x = p.Item1; y = p.Item2;
 }
}

/// <summary>
/// A piece of the host's game setup that guests rebuild locally (compressed save XML): the scenario,
/// the recipe the host generated the planet with, the starting pawns, the player's ideoligions. Sent
/// only when it changed; the hash names the version.
/// </summary>
public sealed class LobbyBlob { public string Key = "", Hash = ""; public byte[] Data = Array.Empty<byte>(); }
public static class LobbyBlobWire {
 public const int MaxData = 900 * 1024;
 public static byte[] Encode(LobbyBlob b) => Wire.Payload(w => {
  if (b.Data.Length > MaxData || b.Key.Length > 64 || b.Hash.Length > 128) throw new InvalidDataException("Lobby data too large");
  Wire.Text(w, b.Key); Wire.Text(w, b.Hash); w.Write(b.Data.Length); w.Write(b.Data);
 });
 public static LobbyBlob Decode(byte[] bytes) => Wire.Decode(bytes, r => {
  var b = new LobbyBlob { Key = Wire.Text(r), Hash = Wire.Text(r) };
  int n = r.ReadInt32();
  if (b.Key.Length == 0 || b.Key.Length > 64 || b.Hash.Length > 128 || n < 0 || n > MaxData) throw new InvalidDataException("Invalid lobby data");
  b.Data = r.ReadBytes(n); if (b.Data.Length != n) throw new EndOfStreamException();
  return b;
 });
}
}
