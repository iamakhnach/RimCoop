using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RimCoopLink {
/// <summary>The program that carries the connection. One at a time; it stops when its stdin closes,
/// so it does not outlive the game.</summary>
internal sealed class Helper {
 /// <summary>What the program has said so far. Replaced whole: written by the output thread, read by the window.</summary>
 internal sealed class State {
  internal string Code = "", Address = "", Room = "", Error = "", Detail = "";
  internal bool Reported, Online, Relay;
  internal int Guests, Ms;
 }

 Process? process;
 /// <summary>Started and not stopped by us: if it is gone now, it ended on its own.</summary>
 internal bool Started => process != null;
 TextWriter? log;
 internal volatile State Now = new State();
 internal bool Running { get { try { return process != null && !process.HasExited; } catch (InvalidOperationException) { return false; } } }

 internal static string PathIn(string modRoot) {
  var arm = RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
  var windows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
  var system = windows ? "win-x64" : RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? (arm ? "mac-arm64" : "mac-x64") : "linux-x64";
  return Path.Combine(modRoot, "Helper", system, windows ? "rimcoop-link.exe" : "rimcoop-link");
 }

 /// <summary>Keys never reach the log or the clipboard.</summary>
 internal static string Redact(string text) => Regex.Replace(text, "(tskey-|RCL2-)[A-Za-z0-9_-]+", "$1…");

 /// <param name="secretName">The environment variable: arguments are visible to other programs.</param>
 internal void Start(string path, string role, string stateDir, int port, int room, string secretName, string secret, string logPath) {
  Stop();
  Now = new State();
  // An archive may have dropped the permission to run.
  if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, File.GetUnixFileMode(path) | UnixFileMode.UserExecute);
  var info = new ProcessStartInfo(path) {
   UseShellExecute = false, CreateNoWindow = true,
   RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
   StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
  };
  info.ArgumentList.Add(role);
  info.ArgumentList.Add("--state"); info.ArgumentList.Add(stateDir);
  info.ArgumentList.Add("--port"); info.ArgumentList.Add(port.ToString());
  if (role == "host") { info.ArgumentList.Add("--room"); info.ArgumentList.Add(room.ToString()); }
  info.Environment.Remove("TS_AUTHKEY");
  info.Environment[secretName] = secret;
  var started = new Process { StartInfo = info };
  var file = TextWriter.Synchronized(new StreamWriter(logPath, false) { AutoFlush = true });
  // An earlier helper's late lines must not overwrite the new one's.
  started.OutputDataReceived += (_, e) => { if (process == started) Read(e.Data); };
  started.ErrorDataReceived += (_, e) => {
   if (process != started || e.Data == null) return;
   try { file.WriteLine(Redact(e.Data)); }
   catch (ObjectDisposedException) { }
   catch (IOException) { }
  };
  process = started;
  log = file;
  started.Start();
  started.BeginOutputReadLine();
  started.BeginErrorReadLine();
 }

 void Read(string? line) {
  if (string.IsNullOrWhiteSpace(line)) return;
  var old = Now;
  var next = new State { Code = old.Code, Address = old.Address, Room = old.Room, Error = old.Error, Detail = old.Detail, Reported = old.Reported, Online = old.Online, Relay = old.Relay, Guests = old.Guests, Ms = old.Ms };
  try {
   using var json = JsonDocument.Parse(line!);
   var root = json.RootElement;
   string Text(string name) => root.TryGetProperty(name, out var v) ? v.GetString() ?? "" : "";
   int Number(string name) => root.TryGetProperty(name, out var v) && v.TryGetInt32(out var n) ? n : 0;
   bool Flag(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
   switch (Text("event")) {
    case "ready": next.Code = Text("code"); next.Address = Text("address"); next.Room = Text("room"); break;
    case "status": next.Reported = true; next.Online = Flag("online"); next.Relay = Flag("relay"); next.Guests = Number("guests"); next.Ms = Number("ms"); break;
    case "error": next.Error = Text("error"); next.Detail = Redact(Text("message")); break;
   }
  }
  catch (JsonException) { next.Error = "internal"; next.Detail = Redact(line!); }
  Now = next;
 }

 internal void Stop() {
  var old = process;
  var file = log;
  process = null;
  log = null;
  if (old != null) {
   try {
    old.StandardInput.Close();
    if (!old.WaitForExit(2000)) old.Kill();
   }
   catch (InvalidOperationException) { }
   catch (IOException) { }
   old.Dispose();
  }
  file?.Dispose();
 }
}
}
