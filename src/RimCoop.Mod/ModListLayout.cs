using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// The mod window laid out anew with the game's own panels, buttons and fonts: a title, each mod list in a panel
/// with the number of mods in it, the chosen mod in a panel of its own. When the screen has room the window is
/// taller and both lists are wider than the game's 250 points, which cuts most names short. The page's own
/// drawing code is kept, so everything it does (dragging, keys, selection) works as before.
/// </summary>
internal static class ModListLayout {
 const float MaxExtra=90f,MaxHeight=1000f,TitleHeight=38f;
 // The room between the two lists for their panels' edges (the game leaves 4 points).
 const float Gap=14f,Padding=10f;
 // What the panels add to the window's width besides the wider lists, so the description keeps its room.
 const float PanelsWidth=Gap-4f+2f*Padding;
 static float Extra=>Mathf.Clamp(Mathf.Floor((UI.screenWidth-Page.StandardSize.x-PanelsWidth-40f)/2f),0f,MaxExtra);

 // Stand-ins for the numbers written into the page's drawing code.
 static float Column()=>250f+Extra;
 static float SecondColumn()=>Column()+Gap;
 static float Lists()=>2f*Column()+Gap+4f;
 static float Details()=>Lists()+17f;
 static float SearchWidth()=>Lists()-154f;
 static float SortButton()=>Lists()-150f;
 static float BottomButton()=>150f+2f*Extra/3f;

 static IEnumerable<CodeInstruction> Replace(IEnumerable<CodeInstruction> code,Dictionary<float,string> numbers){
  foreach(var instruction in code){
   if(instruction.opcode==OpCodes.Ldc_R4&&instruction.operand is float value&&numbers.TryGetValue(value,out var name)){
    instruction.opcode=OpCodes.Call;
    instruction.operand=AccessTools.Method(typeof(ModListLayout),name);
   }
   yield return instruction;
  }
 }

 [HarmonyPatch]
 static class Columns {
  static IEnumerable<MethodBase> TargetMethods()=>new[]{"DoWindowContents","DoModList","DoDraggedMods"}.Select(n=>(MethodBase)AccessTools.Method(typeof(Page_ModsConfig),n));
  static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)=>Replace(code,new Dictionary<float,string>{
   {250f,nameof(Column)},{254f,nameof(SecondColumn)},{354f,nameof(SearchWidth)},{358f,nameof(SortButton)},{508f,nameof(Lists)},{525f,nameof(Details)}});
 }

 [HarmonyPatch(typeof(Page_ModsConfig),"DoBottomButtons")]
 static class BottomButtons {
  static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)=>Replace(code,new Dictionary<float,string>{{150f,nameof(BottomButton)}});
 }

 // The mod page takes its size from Page.
 [HarmonyPatch(typeof(Page),nameof(Page.InitialSize),MethodType.Getter)]
 static class Size {
  static void Postfix(Page __instance,ref Vector2 __result){
   if(!(__instance is Page_ModsConfig))return;
   __result.x=Mathf.Min(__result.x+2f*Extra+PanelsWidth,Mathf.Max(__result.x,UI.screenWidth-10f));
   __result.y=Mathf.Clamp(UI.screenHeight-100f,__result.y,Mathf.Max(__result.y,MaxHeight));
  }
 }

 /// <summary>The title and the panels behind the lists and the chosen mod; the numbers of mods over them.</summary>
 [HarmonyPatch(typeof(Page_ModsConfig),nameof(Page_ModsConfig.DoWindowContents))]
 static class Frame {
  static readonly FieldInfo? Disabled=AccessTools.Field(typeof(Page_ModsConfig),"filteredInactiveModListOrderCached");
  static readonly FieldInfo? Enabled=AccessTools.Field(typeof(Page_ModsConfig),"filteredActiveModListOrderCached");

  // The page draws into a lower rectangle, which leaves the top for the title.
  static void Prefix(ref Rect __0,out Rect __state){
   var font=Text.Font;Text.Font=GameFont.Medium;
   Widgets.Label(new Rect(__0.x,__0.y-4f,300f,TitleHeight),"Mods".Translate());
   Text.Font=font;
   __0.yMin+=TitleHeight;
   __state=__0;
   // Where the page puts them: the lists' names at 40, the lists from 70 to 40 above the bottom.
   float height=__0.height-40f-36f+4f;
   Widgets.DrawMenuSection(new Rect(__0.x-4f,__0.y+36f,Column()+8f,height));
   Widgets.DrawMenuSection(new Rect(__0.x+SecondColumn()-4f,__0.y+36f,Column()+8f,height));
   Widgets.DrawMenuSection(new Rect(__0.x+Details(),__0.y,__0.width-Details(),__0.height-36f));
  }

  static void Postfix(Rect __state){
   Count(__state.x,__state.y,Disabled);
   Count(__state.x+SecondColumn(),__state.y,Enabled);
  }

  static void Count(float x,float y,FieldInfo? list){
   if(!(list?.GetValue(null) is ICollection mods))return;
   var anchor=Text.Anchor;var color=GUI.color;
   Text.Anchor=TextAnchor.UpperRight;GUI.color=Color.gray;
   Widgets.Label(new Rect(x,y+40f,Column()-6f,30f),mods.Count.ToString());
   Text.Anchor=anchor;GUI.color=color;
  }
 }

 /// <summary>Keeps the chosen mod's information off the edges of its panel.</summary>
 [HarmonyPatch(typeof(Page_ModsConfig),"DoModInfo")]
 static class Inside {
  [HarmonyPriority(Priority.First)]
  static void Prefix(ref Rect __0){
   __0.x+=Padding;__0.width-=2f*Padding;
   // The page counts the top twice (it opens a group at the rectangle and starts at its y again).
   __0.yMin+=Padding/2f;
  }
 }
}
}
