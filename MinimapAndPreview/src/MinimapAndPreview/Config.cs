using Verse;

namespace MinimapPreview {
/// <summary>The minimap's settings; everything is only this player's screen.</summary>
public sealed class Config : ModSettings {
 internal static Config Current = new Config();

 public bool showMiniMap = true, miniMapCollapsed, miniMapBare, miniMapAnimals = true;
 public int miniMapSize = 1, miniMapZoom, miniMapStyle, mmFrameStyle, mmMarkerStyle, miniMapTheme;
 public float miniMapRight = 12f, miniMapTop = 40f;
 // The picture width set by dragging the corner; 0 means the S, M or L chosen by the button.
 public float miniMapSide;
 public float mmMarkerScale = 1f, mmPanelAlpha = 1f;
 public bool mmTitle = true, mmBtnSettings = true, mmBtnSize = true, mmBtnBare = true, mmBtnCollapse = true, mmStats = true, mmTools = true,
  mmToolZoom = true, mmToolEnemy = true, mmToolPing = true, mmToolAnimals = true, mmNorth = true, mmReadout = true, mmCameraFrame = true,
  mmHoverFrame = true, mmInset = true, mmShade = true, mmColonists = true, mmEnemies = true, mmOthers = true, mmFires = true, mmPings = true;

 public override void ExposeData() {
  // Every field is saved under its own name, with the value of a new object as its default.
  var fresh = new Config();
  foreach (var field in typeof(Config).GetFields()) {
   if (field.FieldType == typeof(bool)) { bool v = (bool)field.GetValue(this); Scribe_Values.Look(ref v, field.Name, (bool)field.GetValue(fresh)); field.SetValue(this, v); }
   else if (field.FieldType == typeof(int)) { int v = (int)field.GetValue(this); Scribe_Values.Look(ref v, field.Name, (int)field.GetValue(fresh)); field.SetValue(this, v); }
   else if (field.FieldType == typeof(float)) { float v = (float)field.GetValue(this); Scribe_Values.Look(ref v, field.Name, (float)field.GetValue(fresh)); field.SetValue(this, v); }
  }
 }
}
}
