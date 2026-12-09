using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
[HarmonyPatch(typeof(GlobalControlsUtility), nameof(GlobalControlsUtility.DoTimespeedControls))]
internal static class BatteryHud {
 const float RowHeight = 28f;
 const float Width = 76f;
 static readonly Color Green = new Color32(149, 192, 113, 255);
 static readonly Color Amber = new Color32(230, 187, 94, 255);
 static readonly Color Orange = new Color32(232, 147, 84, 255);
 static readonly Color Red = new Color32(232, 108, 99, 255);
 static readonly Color Unavailable = new Color32(154, 158, 163, 255);
 static readonly Color Track = new Color32(28, 32, 36, 255);

 // Use the vanilla HUD's vertical cursor so the calendar, weather, and letters move above this row.
 static void Postfix(float __0, float __1, ref float __2) {
  if (!RimCoopSettings.Current.showBatteryCharge || Current.ProgramState != ProgramState.Playing) return;

  __2 -= RowHeight;
  var panel = new Rect(__0 + __1 - Width - 7f, __2 + 2f, Width, RowHeight - 4f).Rounded();
  if (Event.current.type == EventType.Repaint) {
   BatteryCharge.Refresh();
   Draw(panel, BatteryCharge.Percent, BatteryCharge.Label);
  }
  if (Mouse.IsOver(panel))
   TooltipHandler.TipRegion(panel, CoopUi.T(BatteryCharge.Percent >= 0 ? "Battery.Charge" : "Battery.Unavailable"));
 }

 static void Draw(Rect panel, int percent, string label) {
  var color = ChargeColor(percent);
  var previousColor = GUI.color;
  var previousFont = Text.Font;
  var previousAnchor = Text.Anchor;
  GUI.color = Color.white;
  Widgets.DrawMenuSection(panel);

  var battery = new Rect(panel.x + 7f, panel.y + 6f, 22f, 12f);
  Widgets.DrawBoxSolidWithOutline(battery, Track, color);
  Widgets.DrawBoxSolid(new Rect(battery.xMax, battery.y + 4f, 2f, 4f), color);
  if (percent > 0) {
   float fill = Mathf.Max(1f, Mathf.Round(18f * percent / 100f));
   Widgets.DrawBoxSolid(new Rect(battery.x + 2f, battery.y + 2f, fill, 8f), color);
  }

  Text.Font = GameFont.Small;
  Text.Anchor = TextAnchor.MiddleRight;
  Widgets.Label(new Rect(panel.x + 33f, panel.y, 37f, panel.height), label);
  Text.Anchor = previousAnchor;
  Text.Font = previousFont;
  GUI.color = previousColor;
 }

 static Color ChargeColor(int percent) {
  if (percent < 0) return Unavailable;
  if (percent <= 15) return Red;
  if (percent <= 30) return Orange;
  if (percent <= 60) return Amber;
  return Green;
 }
}

internal static class BatteryCharge {
 const float RefreshInterval = 30f;
 static readonly Regex MacCharge = new Regex(@"(?m)^\s*-InternalBattery[^\r\n]*?\s(\d{1,3})%;");
 static Task<int>? pending;
 static float nextRefresh;

 internal static int Percent { get; private set; } = -1;
 internal static string Label { get; private set; } = "—";

 internal static void Refresh() {
  if (pending != null) {
   if (!pending.IsCompleted) return;
   SetPercent(pending.GetAwaiter().GetResult());
   pending = null;
  }

  float now = Time.realtimeSinceStartup;
  if (now < nextRefresh) return;
  nextRefresh = now + RefreshInterval;

  var platform = Application.platform;
  if (platform == RuntimePlatform.OSXPlayer || platform == RuntimePlatform.WindowsPlayer) {
   // Standalone Unity may report an unavailable level. Query the desktop OS off the GUI thread.
   pending = Task.Run(() => platform == RuntimePlatform.OSXPlayer ? ReadMacCharge() : ReadWindowsCharge());
   return;
  }

  // Unity on Linux (Steam Deck) does not reliably know the level; the kernel does.
  if (platform == RuntimePlatform.LinuxPlayer) {
   pending = Task.Run(() => RimCoop.Core.LinuxBattery.ReadPercent());
   return;
  }

  float level = SystemInfo.batteryLevel;
  SetPercent(level >= 0f && level <= 1f ? Mathf.RoundToInt(level * 100f) : -1);
 }

 static void SetPercent(int percent) {
  Percent = percent >= 0 && percent <= 100 ? percent : -1;
  Label = Percent >= 0 ? Percent.ToString() + "%" : "—";
 }

 static int ReadMacCharge() {
  try {
   using var process = Process.Start(new ProcessStartInfo("/usr/bin/pmset", "-g batt") {
    UseShellExecute = false,
    RedirectStandardOutput = true,
    CreateNoWindow = true,
   });
   if (process == null) return -1;
   var output = process.StandardOutput.ReadToEndAsync();
   if (!process.WaitForExit(2000)) {
    process.Kill();
    return -1;
   }
   if (process.ExitCode != 0 || !output.Wait(500)) return -1;

   var match = MacCharge.Match(output.Result);
   return int.TryParse(match.Groups[1].Value, out int percent) ? percent : -1;
  } catch (Exception ex) when (ex is Win32Exception || ex is InvalidOperationException || ex is AggregateException) {
   return -1;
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

 static int ReadWindowsCharge() {
  try {
   return GetSystemPowerStatus(out var status) ? status.BatteryLifePercent : -1;
  } catch (Exception ex) when (ex is DllNotFoundException || ex is EntryPointNotFoundException) {
   return -1;
  }
 }
}
}
