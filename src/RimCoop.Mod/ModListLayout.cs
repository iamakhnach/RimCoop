using System;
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
/// A wider mod window: the game gives each of the two mod lists 250 points, which cuts most names short.
/// When the screen has room, both lists and the window grow by the same amount and the description keeps its
/// width. On a small screen everything stays as the game has it.
/// </summary>
internal static class ModListLayout {
 const float MaxExtra=90f;
 static float Extra=>Mathf.Clamp(Mathf.Floor((UI.screenWidth-Page.StandardSize.x-40f)/2f),0f,MaxExtra);

 // Stand-ins for the numbers written into the page's drawing code.
 static float Column()=>250f+Extra;
 static float SecondColumn()=>Column()+4f;
 static float Lists()=>2f*Column()+8f;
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
  static void Postfix(Page __instance,ref Vector2 __result){if(__instance is Page_ModsConfig)__result.x+=2f*Extra;}
 }
}
}
