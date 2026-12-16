using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using UnityEngine;
using Verse;
using static RimCoop.CoopUi;

namespace RimCoop {
/// <summary>
/// What the "join by address" tab needs besides the text fields: what kind of address the player typed
/// (local network, a virtual LAN, this computer, not an address), an invitation pasted from the clipboard,
/// the hosts this player joined before, and a quick check whether the host answers at all.
/// </summary>
internal static class JoinHelpers {
 internal const int DefaultPort = 30503;

 // ---- addresses ----

 internal enum Kind { Empty, Bad, Self, Lan, Radmin, Hamachi, Tailscale, Other, Name, Steam }

 internal static Kind Classify(string address) {
  address = (address ?? "").Trim();
  if (address.Length == 0) return Kind.Empty;
  if (SteamTransport.TryParseAddress(address, out _)) return Kind.Steam;
  if (address.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return Kind.Self;
  if (IPAddress.TryParse(address, out var ip)) {
   if (ip.AddressFamily != AddressFamily.InterNetwork) return Kind.Other;
   // "192.168.1" or "5" are read as shortened addresses: here they are typing mistakes.
   if (address.Split('.').Length != 4) return Kind.Bad;
   var b = ip.GetAddressBytes();
   if (b[0] == 127 || b[0] == 0) return Kind.Self;
   if (b[0] == 192 && b[1] == 168 || b[0] == 10 || b[0] == 172 && b[1] >= 16 && b[1] <= 31) return Kind.Lan;
   if (b[0] == 26) return Kind.Radmin;
   if (b[0] == 25) return Kind.Hamachi;
   if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return Kind.Tailscale;
   if (b[0] == 169 && b[1] == 254) return Kind.Bad;
   return Kind.Other;
  }
  // Four numbers that do not make an IP address (a typo such as 192.168.1.300).
  if (Regex.IsMatch(address, @"^[\d.]+$")) return Kind.Bad;
  return Regex.IsMatch(address, @"^[A-Za-z0-9]([A-Za-z0-9\-]*[A-Za-z0-9])?(\.[A-Za-z0-9]([A-Za-z0-9\-]*[A-Za-z0-9])?)*$") ? Kind.Name : Kind.Bad;
 }

 internal static string KindText(Kind kind) => kind switch {
  Kind.Empty => "",
  Kind.Bad => T("Addr.Bad"),
  Kind.Self => T("Addr.Self"),
  Kind.Lan => T("Addr.Lan"),
  Kind.Radmin => T("Addr.Radmin"),
  Kind.Hamachi => T("Addr.Hamachi"),
  Kind.Tailscale => T("Addr.Tailscale"),
  Kind.Name => T("Addr.Name"),
  Kind.Steam => T("Addr.Steam"),
  _ => T("Addr.Other"),
 };

 internal static Color KindColor(Kind kind) => kind switch {
  Kind.Bad => Bad,
  Kind.Self => Warn,
  Kind.Other => Warn,
  _ => Good,
 };

 /// <summary>"192.168.1.5:30503" typed into the address field: the address and the port in it.</summary>
 internal static (string address, string? port) SplitPort(string text) {
  text = (text ?? "").Trim();
  if (SteamTransport.TryParseAddress(text, out _)) return (text, null);
  var m = Regex.Match(text, @"^(?<a>[^:\s]+):(?<p>\d{1,5})$");
  return m.Success ? (m.Groups["a"].Value, m.Groups["p"].Value) : (text, null);
 }

 internal static bool ValidPort(string port) => int.TryParse(port, out int p) && p >= 1024 && p <= 65535;

 // ---- an invitation pasted from the clipboard ----

 internal sealed class Invite { public string Address = ""; public string Port = ""; public string Code = ""; }

 /// <summary>Finds an address, a port and a 6-digit room code in any text (RimCoop's invitation or a friend's own message).</summary>
 internal static Invite? ParseInvite(string text) {
  if (string.IsNullOrWhiteSpace(text)) return null;
  var invite = new Invite();
  var steam = Regex.Match(text, Regex.Escape(SteamTransport.AddressPrefix) + @"\s*\d+", RegexOptions.IgnoreCase);
  if (steam.Success) { invite.Address = Regex.Replace(steam.Value, @"\s", ""); text = text.Remove(steam.Index, steam.Length); }
  else {
   var ip = Regex.Match(text, @"(?<![\d.])(?<a>\d{1,3}(?:\.\d{1,3}){3})(?::(?<p>\d{2,5}))?(?![\d.])");
   if (!ip.Success) return null;
   invite.Address = ip.Groups["a"].Value;
   if (ip.Groups["p"].Success) invite.Port = ip.Groups["p"].Value;
   text = text.Remove(ip.Index, ip.Length);
  }
  var code = Regex.Match(text, @"(?<!\d)\d{6}(?!\d)");
  if (code.Success) { invite.Code = code.Value; text = text.Remove(code.Index, code.Length); }
  if (invite.Port.Length == 0) {
   var port = Regex.Match(text, @"(?<!\d)\d{4,5}(?!\d)");
   if (port.Success) invite.Port = port.Value;
  }
  return invite;
 }

 // ---- hosts joined before ----

 internal sealed class Recent { public string Address = ""; public string Port = ""; public DateTime When; public string Name = ""; }
 const int MaxRecent = 5;

 internal static List<Recent> RecentHosts() {
  var list = new List<Recent>();
  foreach (var line in (RimCoopSettings.Current.recentHosts ?? "").Split('\n')) {
   var p = line.Split('|');
   if (p.Length < 3 || p[0].Length == 0) continue;
   long.TryParse(p[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out long ticks);
   list.Add(new Recent { Address = p[0], Port = p[1], When = ticks > 0 ? new DateTime(ticks, DateTimeKind.Utc).ToLocalTime() : DateTime.MinValue, Name = p.Length > 3 ? string.Join("|", p.Skip(3)) : "" });
  }
  return list;
 }

 static void Save(List<Recent> list) {
  RimCoopSettings.Current.recentHosts = string.Join("\n", list.Take(MaxRecent).Select(r => r.Address + "|" + r.Port + "|" + r.When.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture) + "|" + r.Name));
  try { RimCoopSettings.Current.Write(); } catch (Exception e) { Log.Warning("[RimCoop] Could not save recent hosts: " + e.Message); }
 }

 internal static void Remember(string address, string port) {
  var known = RecentHosts();
  string name = known.FirstOrDefault(r => r.Address == address && r.Port == port)?.Name ?? "";
  var list = known.Where(r => !(r.Address == address && r.Port == port)).ToList();
  list.Insert(0, new Recent { Address = address, Port = port, When = DateTime.Now, Name = name });
  Save(list);
 }

 internal static void Forget(Recent recent) => Save(RecentHosts().Where(r => !(r.Address == recent.Address && r.Port == recent.Port)).ToList());

 /// <summary>The host's player name, known once connected: saved with the remembered host.</summary>
 internal static void NameHost(string address, int port, string name) {
  if (name.Length == 0) return;
  var list = RecentHosts();
  var found = list.FirstOrDefault(r => SameHost(r, address, port.ToString(CultureInfo.InvariantCulture)));
  if (found == null || found.Name == name) return;
  found.Name = name;
  Save(list);
 }

 /// <summary>The name of a host joined before; empty when this address is not remembered or has no name yet.</summary>
 internal static string HostName(List<Recent> recent, string address, string port) => recent.FirstOrDefault(r => SameHost(r, address, port))?.Name ?? "";

 // A Steam address has no port.
 static bool SameHost(Recent r, string address, string port) => r.Address == address && (r.Port == port || SteamTransport.TryParseAddress(address, out _));

 // ---- does the host answer? ----

 internal enum Probe { None, Checking, Answers, Silent }
 static volatile int probeState;
 static string probeTarget = "";
 static int probeId;

 internal static Probe ProbeState => (Probe)probeState;
 internal static string ProbeTarget => probeTarget;

 /// <summary>Opens a TCP connection to the host and closes it at once (the host drops a connection that sends no greeting).</summary>
 internal static void StartProbe(string address, int port) {
  int id = ++probeId;
  probeTarget = address + ":" + port;
  probeState = (int)Probe.Checking;
  Task.Run(() => {
   bool ok = false;
   try {
    using var client = new TcpClient();
    var connect = client.ConnectAsync(address, port);
    ok = connect.Wait(4000) && client.Connected;
   } catch { ok = false; }
   if (id == probeId) probeState = (int)(ok ? Probe.Answers : Probe.Silent);
  });
 }

 internal static void ResetProbe() { probeId++; probeState = (int)Probe.None; probeTarget = ""; }
}
}
