using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace RimCoop {
[HarmonyPatch(typeof(GlobalControlsUtility), nameof(GlobalControlsUtility.DoTimespeedControls))]
[StaticConstructorOnStartup]
internal static class BatteryHud {
 internal const float RowHeight = 28f;
 const float Width = 92f, Height = 24f;
 const float IconWidth = 30f, IconHeight = 18f;
 const int LowPercent = 20, RearmPercent = 25;
 const int CriticalPercent = 10, EmptyPercent = 5;
 // one colour per number of lit bars, from the last one to a full battery; muted, like the game's own icons
 static readonly Color[] Bars = {
  new Color32(176, 68, 56, 255), new Color32(190, 124, 56, 255), new Color32(190, 167, 70, 255),
  new Color32(142, 162, 74, 255), new Color32(105, 148, 76, 255),
 };
 static readonly Color Red = new Color32(232, 108, 99, 255);
 static readonly Color Mark = new Color32(210, 82, 68, 255);   // the exclamation mark and the empty bolt
 static Texture2D? bolt, shell;
 static bool warned;

 static bool Wanted => RimCoopSettings.Current.showBatteryCharge && Current.ProgramState == ProgramState.Playing;

 /// <summary>The indicator is on screen: wanted, and this computer has a battery.</summary>
 internal static bool Shown => Wanted && BatteryCharge.Present;

 // The world map has no resource list, so there the indicator is drawn along with the time controls.
 static void Postfix() {
  if (!WorldRendererUtility.DrawingMap) Draw();
 }

 /// <summary>The indicator in the top left corner of the screen.</summary>
 internal static void Draw() {
  if (!Wanted) return;
  if (Event.current.type == EventType.Repaint) BatteryCharge.Refresh();
  if (!BatteryCharge.Present) return;

  var reading = BatteryCharge.Reading;
  var panel = new Rect(7f, 6f, Width, Height);
  if (Event.current.type == EventType.Repaint) {
   DrawRow(panel, reading);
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

 // A row of the game's own resource list: a small icon and a number, no frame around them.
 static void DrawRow(Rect panel, PowerReading r) {
  var previousColor = GUI.color;
  var previousFont = Text.Font;
  var previousAnchor = Text.Anchor;
  GUI.color = Color.white;
  var icon = new Rect(panel.x, panel.y + 3f, IconWidth, IconHeight);
  DrawBattery(icon, r);
  Text.Font = GameFont.Small;
  Text.Anchor = TextAnchor.MiddleLeft;
  GUI.color = r.Percent < 0 ? CoopUi.Subtle : Low(r) ? Red : Color.white;
  Widgets.Label(new Rect(icon.xMax + 7f, panel.y, panel.xMax - icon.xMax - 7f, panel.height), r.Percent >= 0 ? r.Percent + "%" : "—");
  Text.Anchor = previousAnchor;
  Text.Font = previousFont;
  GUI.color = previousColor;
 }

 static string Clock(int minutes) => minutes / 60 + ":" + (minutes % 60).ToString("00");

 static string Tip(PowerReading r) {
  if (r.Percent < 0) return CoopUi.T("Battery.Unavailable");
  string text = CoopUi.T("Battery.Charge") + ": " + r.Percent + "%";
  if (r.Source != PowerSource.Unknown) text += "\n" + CoopUi.T("Battery.Tip" + r.Source);
  if (r.Minutes > 0) text += "\n" + CoopUi.T(r.Source == PowerSource.Charging ? "Battery.TipToFull" : "Battery.TipLeft", Clock(r.Minutes));
  return text + "\n\n" + CoopUi.T("Battery.TipSettings");
 }

 /// <summary>A small metal battery on its side. Running on its own it shows up to five bars (one red one
 /// from 20%), an exclamation mark from 10% and only a red bolt from 5%; while charging, a white bolt over
 /// the bars.</summary>
 static void DrawBattery(Rect icon, PowerReading r) {
  GUI.DrawTexture(icon, Shell());
  if (r.Percent < 0) return;
  bool charging = r.Source == PowerSource.Charging;
  bool onItsOwn = !charging && r.Source != PowerSource.Plugged && r.Source != PowerSource.Full;
  if (onItsOwn && r.Percent <= EmptyPercent) {
   DrawBolt(icon, Mark);
   return;
  }
  if (onItsOwn && r.Percent <= CriticalPercent) {
   Bar(icon, 0, Bars[0]);
   Widgets.DrawBoxSolid(new Rect(icon.x + 13f, icon.y + 4f, 2f, 6f), Mark);
   Widgets.DrawBoxSolid(new Rect(icon.x + 13f, icon.y + 12f, 2f, 2f), Mark);
   return;
  }
  int lit = r.Percent == 0 ? 0 : Mathf.Min(Bars.Length, (r.Percent + 19) / 20);
  for (int i = 0; i < lit; i++) Bar(icon, i, Bars[lit - 1]);
  if (charging) DrawBolt(icon, Color.white);
 }

 static void Bar(Rect icon, int index, Color color) => Widgets.DrawBoxSolid(new Rect(icon.x + 4f + 4f * index, icon.y + 4f, 3f, 10f), color);

 static void DrawBolt(Rect icon, Color color) {
  var at = new Rect(icon.x + 9.5f, icon.y + 3f, 8f, 12f);
  GUI.color = new Color(0.05f, 0.05f, 0.05f, 1f);
  GUI.DrawTexture(at.ExpandedBy(1.5f), Bolt());
  GUI.color = color;
  GUI.DrawTexture(at, Bolt());
  GUI.color = Color.white;
 }

 /// <summary>The empty battery: a dark outline, a grey metal case with the cap and a dark inside. Drawn
 /// from rounded rectangles, four pixels per point.</summary>
 static Texture2D Shell() {
  if (shell != null) return shell;
  const int scale = 4, w = (int)IconWidth * scale, h = (int)IconHeight * scale;
  // distance to a rounded rectangle, negative inside; y grows upwards
  float Box(Vector2 p, float x0, float y0, float x1, float y1, float round) {
   float dx = Mathf.Abs(p.x - (x0 + x1) / 2f) - ((x1 - x0) / 2f - round), dy = Mathf.Abs(p.y - (y0 + y1) / 2f) - ((y1 - y0) / 2f - round);
   float ox = Mathf.Max(dx, 0f), oy = Mathf.Max(dy, 0f);
   return Mathf.Sqrt(ox * ox + oy * oy) + Mathf.Min(Mathf.Max(dx, dy), 0f) - round;
  }
  var outline = new Color(0.07f, 0.07f, 0.07f, 1f);
  var metal = new Color(0.64f, 0.64f, 0.62f, 1f);
  var dark = new Color(0.17f, 0.17f, 0.17f, 1f);
  var pixels = new Color32[w * h];
  for (int y = 0; y < h; y++)
   for (int x = 0; x < w; x++) {
    var p = new Vector2((x + 0.5f) / scale, (y + 0.5f) / scale);
    float all = Mathf.Min(Box(p, 1f, 1f, 26f, 17f, 3f), Box(p, 25f, 5f, 29.5f, 13f, 1.5f));
    float body = Mathf.Min(Box(p, 2f, 2f, 25f, 16f, 2f), Box(p, 24f, 6f, 28.5f, 12f, 1f));
    float inside = Box(p, 3.5f, 3.5f, 23.5f, 14.5f, 1f);
    var c = Color.Lerp(outline, metal, Mathf.Clamp01(0.5f - body * scale));
    c = Color.Lerp(c, dark, Mathf.Clamp01(0.5f - inside * scale));
    c.a = Mathf.Clamp01(0.5f - all * scale);
    pixels[y * w + x] = c;
   }
  shell = new Texture2D(w, h, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
  shell.SetPixels32(pixels);
  shell.Apply(false);
  return shell;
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

/// <summary>On the colony map the indicator is drawn with the game's resource list, which starts below it.
/// The time controls belong to the block in the bottom right corner: on Windows the indicator drawn from
/// there slid sideways while the camera moved, and the resource list stayed in place.</summary>
[HarmonyPatch(typeof(ResourceReadout), nameof(ResourceReadout.ResourceReadoutOnGUI))]
internal static class BatteryResourceReadoutPatch {
 static void Prefix(out bool __state) {
  BatteryHud.Draw();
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
