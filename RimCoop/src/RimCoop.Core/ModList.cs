using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace RimCoop.Core {
/// <summary>One active mod as a player has it.</summary>
public sealed class ModEntry {
 public string Id = "", Name = "", Version = "", Files = "";
 /// <summary>The Steam Workshop item (0: not from the Workshop).</summary>
 public ulong Workshop;
 public bool Official;
}

/// <summary>A saved settings file of a mod ("packageid/SettingsClass"), with its Base64-encoded contents when small enough to send.</summary>
public sealed class ModSettingsFile { public string Key = "", Hash = "", Content = ""; }

/// <summary>
/// Everything that must match between two players: the game version, the active mods in load order
/// with their files, and the mods' saved settings. The host sends it with a refusal, so the guest can
/// see what differs and make its list the same.
/// </summary>
public sealed class ModListInfo {
 public string Game = "", RimCoop = "";
 public List<ModEntry> Mods = new List<ModEntry>();
 public List<ModSettingsFile> Settings = new List<ModSettingsFile>();
 /// <summary>Settings kept outside a file of their own (name → value), e.g. Allow Tool's in HugsLib's shared file.</summary>
 public List<KeyValuePair<string, string>> Values = new List<KeyValuePair<string, string>>();
}

public static class ModListWire {
 public const int MaxMods = 2000, MaxSettingsFrame = 900 * 1024;

 /// <summary>The list with hashes only: each mod's settings travel in a frame of their own (<see cref="EncodeSettingsFile"/>), so a large file cannot crowd out the list.</summary>
 public static byte[] Encode(ModListInfo m) {
  using (var ms = new MemoryStream()) {
   using (var gz = new GZipStream(ms, CompressionLevel.Optimal, true))
   using (var w = new BinaryWriter(gz, Encoding.UTF8)) {
    w.Write("modlist-1"); w.Write(m.Game); w.Write(m.RimCoop);
    w.Write(Math.Min(m.Mods.Count, MaxMods));
    foreach (var e in m.Mods.Take(MaxMods)) { w.Write(e.Id); w.Write(e.Name); w.Write(e.Version); w.Write(e.Files); w.Write(e.Workshop); w.Write(e.Official); }
    w.Write(m.Settings.Count);
    foreach (var e in m.Settings) { w.Write(e.Key); w.Write(e.Hash); w.Write(""); }
    w.Write(m.Values.Count);
    foreach (var e in m.Values) { w.Write(e.Key); w.Write(e.Value); }
   }
   return ms.ToArray();
  }
 }

 /// <summary>One mod's saved settings as a compressed frame; null when even compressed it does not fit in one frame.</summary>
 public static byte[]? EncodeSettingsFile(ModSettingsFile f) {
  if (f.Content.Length == 0) return null;
  using (var ms = new MemoryStream()) {
   using (var gz = new GZipStream(ms, CompressionLevel.Optimal, true))
   using (var w = new BinaryWriter(gz, Encoding.UTF8)) { w.Write("modsettings-1"); w.Write(f.Key); w.Write(f.Hash); w.Write(f.Content); }
   return ms.Length > MaxSettingsFrame ? null : ms.ToArray();
  }
 }
 // What a few compressed kilobytes may unpack to: the other side is not trusted yet when this is read.
 public const int MaxSettingsUnpacked = 80 * 1024 * 1024, MaxListUnpacked = 8 * 1024 * 1024;

 sealed class LimitedStream : Stream {
  readonly Stream inner; long left;
  public LimitedStream(Stream inner, long limit) { this.inner = inner; left = limit; }
  public override int Read(byte[] buffer, int offset, int count) {
   int n = inner.Read(buffer, offset, count);
   if ((left -= n) < 0) throw new InvalidDataException("Compressed data is too large");
   return n;
  }
  protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
  public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
  public override long Length => throw new NotSupportedException();
  public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
  public override void Flush() { }
  public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
  public override void SetLength(long value) => throw new NotSupportedException();
  public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
 }

 public static ModSettingsFile DecodeSettingsFile(byte[] bytes) {
  using (var ms = new MemoryStream(bytes, false))
  using (var gz = new LimitedStream(new GZipStream(ms, CompressionMode.Decompress), MaxSettingsUnpacked))
  using (var r = new BinaryReader(gz, Encoding.UTF8)) {
   if (r.ReadString() != "modsettings-1") throw new InvalidDataException("Unknown settings format");
   var f = new ModSettingsFile { Key = r.ReadString(), Hash = r.ReadString(), Content = r.ReadString() };
   if (f.Content.Length > 64 * 1024 * 1024) throw new InvalidDataException("Settings too large");
   return f;
  }
 }

 public static ModListInfo Decode(byte[] bytes) {
  using (var ms = new MemoryStream(bytes, false))
  using (var gz = new LimitedStream(new GZipStream(ms, CompressionMode.Decompress), MaxListUnpacked))
  using (var r = new BinaryReader(gz, Encoding.UTF8)) {
   if (r.ReadString() != "modlist-1") throw new InvalidDataException("Unknown mod list format");
   var m = new ModListInfo { Game = r.ReadString(), RimCoop = r.ReadString() };
   int n = r.ReadInt32(); if (n < 0 || n > MaxMods) throw new InvalidDataException("Invalid mod list");
   for (int i = 0; i < n; i++) m.Mods.Add(new ModEntry { Id = r.ReadString(), Name = r.ReadString(), Version = r.ReadString(), Files = r.ReadString(), Workshop = r.ReadUInt64(), Official = r.ReadBoolean() });
   n = r.ReadInt32(); if (n < 0 || n > MaxMods * 4) throw new InvalidDataException("Invalid mod settings");
   for (int i = 0; i < n; i++) m.Settings.Add(new ModSettingsFile { Key = r.ReadString(), Hash = r.ReadString(), Content = r.ReadString() });
   n = r.ReadInt32(); if (n < 0 || n > 10000) throw new InvalidDataException("Invalid mod values");
   for (int i = 0; i < n; i++) m.Values.Add(new KeyValuePair<string, string>(r.ReadString(), r.ReadString()));
   return m;
  }
 }
}

/// <summary>What differs between the host's mod list and this player's, in the terms a player acts on.</summary>
public sealed class ModListReport {
 public bool GameDiffers;
 /// <summary>Host mods this player does not have active (the host's entries).</summary>
 public readonly List<ModEntry> Missing = new List<ModEntry>();
 /// <summary>This player's active mods the host does not use.</summary>
 public readonly List<ModEntry> Extra = new List<ModEntry>();
 /// <summary>Mods both have with different files: (host's entry, this player's entry).</summary>
 public readonly List<(ModEntry host, ModEntry mine)> Different = new List<(ModEntry, ModEntry)>();
 public bool OrderDiffers;
 /// <summary>Settings files that differ or exist on one side only (keys).</summary>
 public readonly List<string> Settings = new List<string>();
 /// <summary>Shared setting values that differ: (name, host's value).</summary>
 public readonly List<KeyValuePair<string, string>> Values = new List<KeyValuePair<string, string>>();
 public bool RimCoopDiffers;
 public bool Same => !GameDiffers && !RimCoopDiffers && Missing.Count == 0 && Extra.Count == 0 && Different.Count == 0 && !OrderDiffers && Settings.Count == 0 && Values.Count == 0;
}

public static class ModListDiff {
 /// <summary>The package id without case and without the "_steam"/"_copy" endings the game adds to duplicates.</summary>
 public static string Normalize(string id) {
  id = (id ?? "").Trim().ToLowerInvariant();
  foreach (var suffix in new[] { "_steam", "_copy" }) if (id.EndsWith(suffix, StringComparison.Ordinal)) id = id.Substring(0, id.Length - suffix.Length);
  return id;
 }

 /// <summary>Mods whose saved settings are the player's own view (camera, markers) and change nothing in the shared game:
 /// they are not compared, so two players with the same mod and different personal settings can still join each other.</summary>
 static readonly HashSet<string> PersonalSettingsMods = new HashSet<string>(StringComparer.Ordinal) { "brrainz.cameraplus", "dawnsglow.qualcolor", "jaxe.rimhud", "7h0m4s.rimworldreadablenumbers", "automatic.bionicicons", "andromeda.pawnquickinfo", "andromeda.legendaryboss", "andromeda.busywork", "andromeda.ammoreadout", "andromeda.milkyway" };
 public static bool HasPersonalSettings(string id) => PersonalSettingsMods.Contains(Normalize(id));

 public const string RimCoopId = "stickeers.rimcoop";
 /// <summary>RimCoop Connector: RimCoop's own mod for third-party mod support, never treated as one of them.</summary>
 public const string ConnectorId = "stickeers.rimcoop.connector";
 /// <summary>STICKEERS mods that repeat a part of RimCoop (the Mods page, the minimap and map preview) and do nothing
 /// beside it: they are not compared, so one player may have them switched on and another not.</summary>
 static readonly HashSet<string> IdleBesideRimCoop = new HashSet<string>(StringComparer.Ordinal) { "stickeers.modwindowredux", "stickeers.minimappreview" };
 public static bool Ignored(string id) => IdleBesideRimCoop.Contains(Normalize(id));
 /// <summary>The shared value holding the game language.</summary>
 public const string LanguageKey = "game language";

 public static ModListReport Compare(ModListInfo host, ModListInfo mine) {
  var report = new ModListReport { GameDiffers = host.Game != mine.Game };
  var myMods = new Dictionary<string, ModEntry>(StringComparer.Ordinal);
  var hostMods = host.Mods.Where(e => !Ignored(e.Id)).ToList();
  var mineMods = mine.Mods.Where(e => !Ignored(e.Id)).ToList();
  foreach (var e in mineMods) myMods[Normalize(e.Id)] = e;
  var hostIds = new HashSet<string>(hostMods.Select(e => Normalize(e.Id)), StringComparer.Ordinal);
  foreach (var h in hostMods) {
   string id = Normalize(h.Id);
   if (!myMods.TryGetValue(id, out var m)) { report.Missing.Add(h); continue; }
   // Official content (Core, DLC) is the same wherever it is installed from: only its presence counts.
   if (!h.Official && h.Files != m.Files) {
    if (id == RimCoopId) report.RimCoopDiffers = true;
    else report.Different.Add((h, m));
   }
  }
  foreach (var m in mineMods) if (!hostIds.Contains(Normalize(m.Id))) report.Extra.Add(m);
  var hostOrder = hostMods.Select(e => Normalize(e.Id)).Where(myMods.ContainsKey).ToList();
  var myOrder = mineMods.Select(e => Normalize(e.Id)).Where(hostIds.Contains).ToList();
  report.OrderDiffers = !hostOrder.SequenceEqual(myOrder);
  // Settings: by mod id (normalized) and settings class.
  string SettingKey(string key) { int slash = key.IndexOf('/'); return slash < 0 ? key : Normalize(key.Substring(0, slash)) + key.Substring(slash); }
  var mySettings = mine.Settings.GroupBy(s => SettingKey(s.Key)).ToDictionary(g => g.Key, g => g.First().Hash, StringComparer.Ordinal);
  var hostSettings = host.Settings.GroupBy(s => SettingKey(s.Key)).ToDictionary(g => g.Key, g => g.First().Hash, StringComparer.Ordinal);
  foreach (var s in hostSettings) if (!mySettings.TryGetValue(s.Key, out var h) || h != s.Value) report.Settings.Add(s.Key);
  // Settings of a mod the host does not use go away with that mod: not a difference to fix.
  foreach (var s in mySettings) if (!hostSettings.ContainsKey(s.Key) && hostIds.Contains(s.Key.Split('/')[0])) report.Settings.Add(s.Key);
  var myValues = mine.Values.GroupBy(v => v.Key).ToDictionary(g => g.Key, g => g.First().Value, StringComparer.Ordinal);
  foreach (var v in host.Values) if (!myValues.TryGetValue(v.Key, out var mv) || mv != v.Value) report.Values.Add(v);
  // A HugsLib mod's settings this player has and the host does not: shown with an empty host value (taking the host's removes them).
  var hostValueKeys = new HashSet<string>(host.Values.Select(v => v.Key), StringComparer.Ordinal);
  foreach (var v in mine.Values) if (v.Key.StartsWith("hugslib/", StringComparison.Ordinal) && !hostValueKeys.Contains(v.Key)) report.Values.Add(new KeyValuePair<string, string>(v.Key, ""));
  return report;
 }
}
}
