using System;
using System.Reflection;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>Every part of the minimap that can be switched off, the map style, the markers and the panel; changes show at once.</summary>
public sealed class MiniMapSettingsWindow : Window {
 static readonly string[] Panel = { "mmTitle", "mmBtnSettings", "mmBtnSize", "mmBtnBare", "mmBtnCollapse", "mmStats", "mmTools", "mmToolZoom", "mmToolEnemy", "mmToolPing", "mmToolAnimals", "mmPlayers", "miniMapBare" };
 static readonly string[] Picture = { "mmNorth", "mmReadout", "mmCameraFrame", "mmHoverFrame", "mmInset", "mmShade", "mmCursors", "mmPings" };
 static readonly string[] Marks = { "mmColonists", "mmEnemies", "mmOthers", "miniMapAnimals", "mmFires" };
 static readonly string[] MapStyles = { "Classic", "Dark", "Gray", "Blueprint", "Sepia", "Vivid" };
 static readonly string[] FrameStyles = { "Accent", "Thin", "None" };
 static readonly string[] MarkerStyles = { "Dot", "Square", "Diamond", "Ring" };
 Vector2 scroll;
 float height = 600f;

 public override Vector2 InitialSize => new Vector2(440f, Math.Min(UI.screenHeight - 80f, 700f));

 public MiniMapSettingsWindow() {
  doCloseX = true; doCloseButton = false; forcePause = false; absorbInputAroundWindow = false; closeOnClickedOutside = false; closeOnAccept = false;
  draggable = true; preventCameraMotion = false; layer = WindowLayer.Dialog;
 }

 static string T(string key) => CoopUi.T("MM." + key);

 static bool Get(string field) => (bool)typeof(RimCoopSettings).GetField(field)!.GetValue(RimCoopSettings.Current);
 static void Set(string field, bool value) => typeof(RimCoopSettings).GetField(field)!.SetValue(RimCoopSettings.Current, value);

 void Head(ref float y, float width, string key) {
  y += 6f;
  Text.Font = GameFont.Small;
  GUI.color = CoopUi.Accent;
  Widgets.Label(new Rect(0f, y, width, 24f), T(key));
  GUI.color = new Color(1f, 1f, 1f, 0.15f);
  Widgets.DrawLineHorizontal(0f, y + 25f, width);
  GUI.color = Color.white;
  y += 30f;
 }

 void Checks(ref float y, float width, string[] fields) {
  foreach (var field in fields) {
   bool indent = field.StartsWith("mmTool") && field != "mmTools";
   var row = new Rect(indent ? 22f : 0f, y, width - (indent ? 22f : 0f), 26f);
   bool on = Get(field), before = on;
   Widgets.DrawHighlightIfMouseover(row);
   Widgets.CheckboxLabeled(row, T(field), ref on);
   if (on != before) { Set(field, on); MiniMap.Refresh(); }
   y += 26f;
  }
 }

 void Choice(ref float y, float width, string label, string[] names, string prefix, int value, Action<int> set) {
  Widgets.Label(new Rect(0f, y + 3f, width * 0.4f, 24f), T(label));
  if (Widgets.ButtonText(new Rect(width * 0.4f, y, width * 0.6f, 28f), T(prefix + names[Mathf.Clamp(value, 0, names.Length - 1)]))) {
   var options = new System.Collections.Generic.List<FloatMenuOption>();
   for (int i = 0; i < names.Length; i++) { int chosen = i; options.Add(new FloatMenuOption(T(prefix + names[i]), () => set(chosen))); }
   Find.WindowStack.Add(new FloatMenu(options));
  }
  y += 34f;
 }

 float Slider(ref float y, float width, string label, float value, float min, float max) {
  Widgets.Label(new Rect(0f, y + 3f, width * 0.4f, 24f), T(label) + ": " + Mathf.RoundToInt(value * 100f) + "%");
  value = Widgets.HorizontalSlider(new Rect(width * 0.4f, y + 6f, width * 0.6f, 20f), value, min, max);
  y += 32f;
  return value;
 }

 /// <summary>The minimap's two designs side by side, the chosen one underlined; changes at once. Returns its height.</summary>
 internal static float ThemeSwitch(Rect r) {
  var s = RimCoopSettings.Current;
  Widgets.Label(new Rect(r.x, r.y + 4f, r.width * 0.4f, 24f), T("Theme"));
  var labels = Array.ConvertAll(MiniMap.Themes, name => T("Theme." + name));
  int clicked = CoopUi.Tabs(new Rect(r.x + r.width * 0.4f, r.y, r.width * 0.6f, 30f), labels, Mathf.Clamp(s.miniMapTheme, 0, labels.Length - 1));
  if (clicked >= 0) { s.miniMapTheme = clicked; MiniMap.SaveSettings(); }
  return 34f;
 }

 static void Reset() {
  var s = RimCoopSettings.Current;
  foreach (var list in new[] { Panel, Picture, Marks })
   foreach (var field in list) Set(field, field != "miniMapBare");
  s.miniMapStyle = s.mmFrameStyle = s.mmMarkerStyle = 0;
  s.mmMarkerScale = s.mmPanelAlpha = 1f;
  MiniMap.Refresh();
 }

 /// <summary>Only the picture and the markers: no title, tiles, buttons or list of players.</summary>
 static void Clean() {
  Reset();
  foreach (var field in new[] { "mmTitle", "mmStats", "mmTools", "mmPlayers", "mmReadout", "mmBtnSettings", "mmBtnSize", "mmBtnBare" }) Set(field, false);
 }

 public override void DoWindowContents(Rect rect) {
  var s = RimCoopSettings.Current;
  var outer = new Rect(0f, 0f, rect.width, rect.height - 44f);
  float width = outer.width - 20f;
  Widgets.BeginScrollView(outer, ref scroll, new Rect(0f, 0f, width, Math.Max(height, outer.height)));
  float y = 0f;
  Text.Font = GameFont.Small;

  bool show = s.showMiniMap;
  Widgets.CheckboxLabeled(new Rect(0f, y, width, 26f), CoopUi.T("Settings.ShowMiniMap"), ref show);
  s.showMiniMap = show;
  y += 30f;
  y += ThemeSwitch(new Rect(0f, y, width, 30f)) + 4f;
  Head(ref y, width, "Panel"); Checks(ref y, width, Panel);
  Head(ref y, width, "Picture"); Checks(ref y, width, Picture);
  Head(ref y, width, "Marks"); Checks(ref y, width, Marks);
  Head(ref y, width, "Style");
  Choice(ref y, width, "MapStyle", MapStyles, "MapStyle.", s.miniMapStyle, v => s.miniMapStyle = v);
  Choice(ref y, width, "FrameStyle", FrameStyles, "FrameStyle.", s.mmFrameStyle, v => s.mmFrameStyle = v);
  Choice(ref y, width, "MarkerStyle", MarkerStyles, "MarkerStyle.", s.mmMarkerStyle, v => s.mmMarkerStyle = v);
  s.mmMarkerScale = Mathf.Round(Slider(ref y, width, "MarkerScale", s.mmMarkerScale, 0.6f, 1.8f) * 20f) / 20f;
  s.mmPanelAlpha = Mathf.Round(Slider(ref y, width, "PanelAlpha", s.mmPanelAlpha, 0.2f, 1f) * 20f) / 20f;
  y += 8f;
  Text.Font = GameFont.Tiny;
  GUI.color = CoopUi.Subtle;
  y += CoopUi.Hint(new Rect(0f, y, width, 60f), T("Note")) + 4f;
  GUI.color = Color.white;
  Text.Font = GameFont.Small;
  height = y;
  Widgets.EndScrollView();

  float w = (rect.width - 20f) / 3f, top = rect.height - 36f;
  if (Widgets.ButtonText(new Rect(0f, top, w, 34f), T("Reset"))) Reset();
  if (Widgets.ButtonText(new Rect(w + 10f, top, w, 34f), T("Clean"))) Clean();
  if (Widgets.ButtonText(new Rect(2f * (w + 10f), top, w, 34f), "CloseButton".Translate())) Close();
 }

 public override void PostClose() {
  base.PostClose();
  MiniMap.SaveSettings();
 }
}
}
