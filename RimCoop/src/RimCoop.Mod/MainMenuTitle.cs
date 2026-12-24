using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// RimCoop's logo in place of the game's one, with the same setting as the mod's menu background.
/// The line under the logo of the main menu. The game aligns it to the right, 35 points short of the logo's edge,
/// so a long translation runs past the logo on the left. Here it is centred under the logo, in the smaller font
/// when the larger one does not fit its width. The logo keeps the game's place and size, and the buttons stay where they are.
/// </summary>
[HarmonyPatch(typeof(MainMenuDrawer),nameof(MainMenuDrawer.MainMenuOnGUI))]
static class MainMenuTitlePatch {
 static readonly FieldInfo? TitleSize=AccessTools.Field(typeof(MainMenuDrawer),"TitleSize");

 // The method draws one label of its own (that line) and reads the logo's texture once, to draw it.
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code){
  var label=AccessTools.Method(typeof(Widgets),nameof(Widgets.Label),new[]{typeof(Rect),typeof(string)});
  var centred=AccessTools.Method(typeof(MainMenuTitlePatch),nameof(Credit));
  var title=AccessTools.Field(typeof(MainMenuDrawer),"TexTitle");
  var ours=AccessTools.Method(typeof(MainMenuTitlePatch),nameof(Logo));
  foreach(var instruction in code){
   if(instruction.Calls(label))instruction.operand=centred;
   yield return instruction;
   // The game's texture is left on the stack for Logo to swap, so the jumps to this instruction stay good.
   if(title!=null&&instruction.LoadsField(title))yield return new CodeInstruction(OpCodes.Call,ours);
  }
 }

 // The canvas has the proportions of the game's logo (1032x146), which is stretched to a fixed rectangle.
 static Texture2D Logo(Texture2D game)=>
  RimCoopSettings.Current.menuBackground&&ContentFinder<Texture2D>.Get("RimCoop/GameTitle",false) is {} logo?logo:game;

 static void Credit(Rect rect,string text){
  // On a narrow screen the game draws a shade behind the line where it put it, so the line stays there.
  if(TitleSize==null||UI.screenWidth<990){Widgets.Label(rect,text);return;}
  var logo=(Vector2)TitleSize.GetValue(null)!;
  if(logo.x>UI.screenWidth)logo*=UI.screenWidth/logo.x;
  logo*=0.5f;
  float centre=UI.screenWidth-50f-logo.x/2f;
  var font=Text.Font;var anchor=Text.Anchor;
  if(Text.CalcSize(text).x>logo.x)Text.Font=GameFont.Small;
  float width=Mathf.Max(logo.x,Text.CalcSize(text).x+4f);
  Text.Anchor=TextAnchor.UpperCenter;
  Widgets.Label(new Rect(Mathf.Min(centre-width/2f,UI.screenWidth-width),rect.y,width,rect.height),text);
  Text.Font=font;Text.Anchor=anchor;
 }
}
}
