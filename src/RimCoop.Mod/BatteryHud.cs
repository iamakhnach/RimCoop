using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
[HarmonyPatch(typeof(GlobalControlsUtility), nameof(GlobalControlsUtility.DoTimespeedControls))]
internal static class BatteryHud {
 internal const float RowHeight = 46f;
 const float Width = 128f, Height = 40f;
 const int LowPercent = 15, RearmPercent = 20;
 static readonly Color Green = new Color32(149, 192, 113, 255);
 static readonly Color Amber = new Color32(230, 187, 94, 255);
 static readonly Color Orange = new Color32(232, 147, 84, 255);
 static readonly Color Red = new Color32(232, 108, 99, 255);
 static readonly Color Unavailable = new Color32(154, 158, 163, 255);
 static readonly Color Fill = new Color(0.08f, 0.09f, 0.10f, 0.78f);
 static readonly Color Edge = new Color(1f, 1f, 1f, 0.16f);
 static readonly Color Track = new Color32(28, 32, 36, 255);
 static Texture2D? bolt;
 static bool warned;

 static bool Wanted => RimCoopSettings.Current.showBatteryCharge && Current.ProgramState == ProgramState.Playing;

 /// <summary>The indicator is on screen: wanted, and this computer has a battery.</summary>
 internal static bool Shown => Wanted && BatteryCharge.Present;

 // Drawn along with the time controls (on the colony and the world map alike), in the top left corner.
 static void Postfix() {
  if (!Wanted) return;
  if (Event.current.type == EventType.Repaint) BatteryCharge.Refresh();
  if (!BatteryCharge.Present) return;

  var reading = BatteryCharge.Reading;
  var panel = new Rect(7f, 5f, Width, Height);
  if (Event.current.type == EventType.Repaint) {
   Draw(panel, reading);
   WarnWhenLow(reading);
  }
  if (Mouse.IsOver(panel)) {
   Widgets.DrawHighlight(panel);
   TooltipHandler.TipRegion(panel, Tip(reading));
  }
 }

 static bool Low(PowerReading r) => r.Percent >= 0 && r.Percent <= LowPercent && r.Source != PowerSource.Charging && r.Source != PowerSource.Plugged;

 // Once per discharge: armed again after charging or when the level has risen.
 static void WarnWhenLow(PowerReading r) {
  if (r.Source == PowerSource.Charging || r.Percent >= RearmPercent) warned = false;
  if (warned || !Low(r)) return;
  warned = true;
  Messages.Message(CoopUi.T("Battery.Low", r.Percent), MessageTypeDefOf.CautionInput, historical: false);
 }

 static void Draw(Rect panel, PowerReading r) {
  var color = ChargeColor(r);
  var previousColor = GUI.color;
  var previousFont = Text.Font;
  var previousAnchor = Text.Anchor;
  var previousWrap = Text.WordWrap;
  GUI.color = Color.white;
  Widgets.DrawBoxSolid(panel, Fill);
  var edge = Edge;
  if (Low(r)) edge = new Color(Red.r, Red.g, Red.b, 0.45f + 0.55f * Mathf.PingPong(Time.realtimeSinceStartup, 1f));
  Widgets.DrawBoxSolidWithOutline(panel, Color.clear, edge);

  // the battery: outline, cap, fill, and a bolt while charging
  var body = new Rect(panel.x + 9f, panel.y + 10f, 34f, 20f);
  Widgets.DrawBoxSolidWithOutline(body, Track, color, 2);
  Widgets.DrawBoxSolid(new Rect(body.xMax, body.y + 6f, 3f, 8f), color);
  if (r.Percent > 0)
   Widgets.DrawBoxSolid(new Rect(body.x + 3f, body.y + 3f, Mathf.Max(1f, Mathf.Round((body.width - 6f) * r.Percent / 100f)), body.height - 6f), color);
  if (r.Source == PowerSource.Charging) {
   var at = new Rect(body.center.x - 6f, body.y + 1f, 12f, 18f);
   GUI.color = new Color(0f, 0f, 0f, 0.85f);
   GUI.DrawTexture(at.ExpandedBy(1.5f), Bolt());
   GUI.color = Color.white;
   GUI.DrawTexture(at, Bolt());
  }

  // the level, and under it where the power comes from
  string note = Note(r);
  float x = body.xMax + 10f, width = panel.xMax - x - 5f;
  Text.WordWrap = false;
  Text.Anchor = TextAnchor.MiddleLeft;
  Text.Font = GameFont.Small;
  GUI.color = r.Percent >= 0 && r.Percent <= 30 ? color : Color.white;
  Widgets.Label(note.Length > 0 ? new Rect(x, panel.y + 2f, width, 22f) : new Rect(x, panel.y, width, panel.height),
   r.Percent >= 0 ? r.Percent + "%" : "—");
  if (note.Length > 0) {
   Text.Font = GameFont.Tiny;
   GUI.color = CoopUi.Subtle;
   Widgets.Label(new Rect(x, panel.y + 20f, width, 18f), note.Truncate(width));
  }
  Text.WordWrap = previousWrap;
  Text.Anchor = previousAnchor;
  Text.Font = previousFont;
  GUI.color = previousColor;
 }

 static string Clock(int minutes) => minutes / 60 + ":" + (minutes % 60).ToString("00");

 /// <summary>The short line under the percentage.</summary>
 static string Note(PowerReading r) {
  switch (r.Source) {
   case PowerSource.Battery: return r.Minutes > 0 ? CoopUi.T("Battery.NoteLeft", Clock(r.Minutes)) : CoopUi.T("Battery.NoteBattery");
   case PowerSource.Charging: return r.Minutes > 0 ? CoopUi.T("Battery.NoteToFull", Clock(r.Minutes)) : CoopUi.T("Battery.NoteCharging");
   case PowerSource.Plugged: return CoopUi.T("Battery.NotePlugged");
   case PowerSource.Full: return CoopUi.T("Battery.NoteFull");
   default: return "";
  }
 }

 static string Tip(PowerReading r) {
  if (r.Percent < 0) return CoopUi.T("Battery.Unavailable");
  string text = CoopUi.T("Battery.Charge") + ": " + r.Percent + "%";
  if (r.Source != PowerSource.Unknown) text += "\n" + CoopUi.T("Battery.Tip" + r.Source);
  if (r.Minutes > 0) text += "\n" + CoopUi.T(r.Source == PowerSource.Charging ? "Battery.TipToFull" : "Battery.TipLeft", Clock(r.Minutes));
  return text + "\n\n" + CoopUi.T("Battery.TipSettings");
 }

 static Color ChargeColor(PowerReading r) {
  if (r.Percent < 0) return Unavailable;
  if (r.Source == PowerSource.Charging) return Green;
  if (r.Percent <= LowPercent) return Red;
  if (r.Percent <= 30) return Orange;
  if (r.Percent <= 60) return Amber;
  return Green;
 }

 static Texture2D Bolt() {
  if (bolt != null) return bolt;
  // a lightning bolt drawn from its outline, four samples per pixel for smooth edges
  var shape = new[] { new Vector2(14f, 36f), new Vector2(2f, 16f), new Vector2(10f, 16f), new Vector2(8f, 0f), new Vector2(22f, 22f), new Vector2(13f, 22f), new Vector2(19f, 36f) };
  const int w = 24, h = 36;
  var pixels = new Color32[w * h];
  for (int y = 0; y < h; y++)
   for (int x = 0; x < w; x++) {
    int inside = 0;
    for (int i = 0; i < 4; i++) {
     var p = new Vector2(x + 0.25f + 0.5f * (i % 2), y + 0.25f + 0.5f * (i / 2));
     bool odd = false;
     for (int a = 0, b = shape.Length - 1; a < shape.Length; b = a++)
      if (shape[a].y > p.y != shape[b].y > p.y && p.x < (shape[b].x - shape[a].x) * (p.y - shape[a].y) / (shape[b].y - shape[a].y) + shape[a].x) odd = !odd;
     if (odd) inside++;
    }
    pixels[y * w + x] = new Color32(255, 255, 255, (byte)(inside * 255 / 4));
   }
  bolt = new Texture2D(w, h, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
  bolt.SetPixels32(pixels);
  bolt.Apply(false);
  return bolt;
 }
}

/// <summary>The game's resource list starts below the battery indicator.</summary>
[HarmonyPatch(typeof(ResourceReadout), nameof(ResourceReadout.ResourceReadoutOnGUI))]
internal static class BatteryResourceReadoutPatch {
 static void Prefix(out bool __state) {
  __state = BatteryHud.Shown;
  if (__state) Widgets.BeginGroup(new Rect(0f, BatteryHud.RowHeight, UI.screenWidth, UI.screenHeight - BatteryHud.RowHeight));
 }

 static void Finalizer(bool __state) {
  if (__state) Widgets.EndGroup();
 }
}

internal static class BatteryCharge {
 const float RefreshInterval = 10f;   // short enough to notice the charger being plugged in
 static Task<PowerReading>? pending;
 static float nextRefresh;

 /// <summary>A battery has been read at least once. A desktop computer never reports one.</summary>
 internal static bool Present { get; private set; }
 internal static PowerReading Reading { get; private set; } = PowerReading.None;

 internal static void Refresh() {
  if (pending != null) {
   if (!pending.IsCompleted) return;
   Set(pending.GetAwaiter().GetResult());
   pending = null;
  }

  float now = Time.realtimeSinceStartup;
  if (now < nextRefresh) return;
  nextRefresh = now + RefreshInterval;

  var platform = Application.platform;
  if (platform == RuntimePlatform.OSXPlayer || platform == RuntimePlatform.WindowsPlayer) {
   // Standalone Unity may report an unavailable level. Query the desktop OS off the GUI thread.
   pending = Task.Run(() => platform == RuntimePlatform.OSXPlayer ? ReadMac() : ReadWindows());
   return;
  }

  // Unity on Linux (Steam Deck) does not reliably know the level; the kernel does.
  if (platform == RuntimePlatform.LinuxPlayer) {
   pending = Task.Run(() => LinuxBattery.Read());
   return;
  }

  float level = SystemInfo.batteryLevel;
  Set(new PowerReading(level >= 0f && level <= 1f ? Mathf.RoundToInt(level * 100f) : -1));
 }

 static void Set(PowerReading reading) {
  Reading = reading;
  if (reading.Percent >= 0) Present = true;
 }

 static PowerReading ReadMac() {
  try {
   using var process = Process.Start(new ProcessStartInfo("/usr/bin/pmset", "-g batt") {
    UseShellExecute = false,
    RedirectStandardOutput = true,
    CreateNoWindow = true,
   });
   if (process == null) return PowerReading.None;
   var output = process.StandardOutput.ReadToEndAsync();
   if (!process.WaitForExit(2000)) {
    process.Kill();
    return PowerReading.None;
   }
   if (process.ExitCode != 0 || !output.Wait(500)) return PowerReading.None;
   return PowerReading.FromPmset(output.Result);
  } catch (Exception ex) when (ex is Win32Exception || ex is InvalidOperationException || ex is AggregateException) {
   return PowerReading.None;
  }
 }

 [StructLayout(LayoutKind.Sequential)]
 struct PowerStatus {
  public byte AcLineStatus;
  public byte BatteryFlag;
  public byte BatteryLifePercent;
  public byte SystemStatusFlag;
  public uint BatteryLifeTime;
  public uint BatteryFullLifeTime;
 }

 [DllImport("kernel32.dll")]
 [return: MarshalAs(UnmanagedType.Bool)]
 static extern bool GetSystemPowerStatus(out PowerStatus status);

 static PowerReading ReadWindows() {
  try {
   if (!GetSystemPowerStatus(out var status)) return PowerReading.None;
   return PowerReading.FromWindows(status.AcLineStatus, status.BatteryFlag, status.BatteryLifePercent, status.BatteryLifeTime);
  } catch (Exception ex) when (ex is DllNotFoundException || ex is EntryPointNotFoundException) {
   return PowerReading.None;
  }
 }
}
}
