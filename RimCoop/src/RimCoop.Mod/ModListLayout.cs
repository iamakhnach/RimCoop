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
 const float MaxSurplus=760f,ListShare=0.36f,MaxHeight=1000f,TopHeight=76f,SearchRow=40f,HistoryRow=40f;
 // The room between the two lists' panels (the game leaves 4 points between the lists), the padding of the
 // chosen mod's panel and of the lists inside theirs.
 const float Gap=10f,Padding=10f,ListPadding=6f;
 // What the panels add to the window's width besides the wider lists, so the description keeps its room.
 const float PanelsWidth=Gap-4f+2f*Padding;
 // A wide screen gives the window its spare width: about a third to each list, the rest to the chosen mod's panel.
 static float Surplus=>Mathf.Clamp(UI.screenWidth-Page.StandardSize.x-PanelsWidth-40f,0f,MaxSurplus);
 static float Extra=>Mathf.Floor(Surplus*ListShare);

 // Stand-ins for the numbers written into the page's drawing code.
 static float Column()=>ModClassic.On?250f:250f+Extra;
 static float SecondColumn()=>ModClassic.On?254f:Column()+Gap;
 static float Lists()=>ModClassic.On?508f:2f*Column()+Gap;
 static float Details()=>ModClassic.On?525f:Lists()+17f;
 static float SearchWidth()=>ModClassic.On?354f:Lists()-154f;
 // The game's own sort button and search field are replaced by the header's: the button is put out of sight.
 static float SortButton()=>ModClassic.On?358f:-10000f;
 static float Row()=>ModClassic.On?250f:Column()-2f*ListPadding;
 // Three buttons and the 4 points between them fill the lists' width; the game's row adds 16 to each.
 static float BottomButton()=>ModClassic.On?150f:(Lists()-8f)/3f-16f;
 static readonly FieldInfo? SearchField=AccessTools.Field(typeof(Page_ModsConfig),"quickSearchWidget");
 static void NoSearch(QuickSearchWidget widget,Rect rect,Action onFilterChange,Action onClear){if(ModClassic.On)widget.OnGUI(rect,onFilterChange,onClear);}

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
  static IEnumerable<MethodBase> TargetMethods()=>new[]{"DoWindowContents","DoDraggedMods"}.Select(n=>(MethodBase)AccessTools.Method(typeof(Page_ModsConfig),n));
  static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)=>Replace(code,new Dictionary<float,string>{
   {250f,nameof(Column)},{254f,nameof(SecondColumn)},{354f,nameof(SearchWidth)},{358f,nameof(SortButton)},{508f,nameof(Lists)},{525f,nameof(Details)}});
 }

 /// <summary>The rows of a list, kept off the edges of its panel.</summary>
 [HarmonyPatch(typeof(Page_ModsConfig),"DoModList")]
 static class Rows {
  static void Prefix(ref Rect __0){if(ModClassic.On)return;__0.x+=ListPadding;__0.width-=2f*ListPadding;}
  static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)=>Replace(code,new Dictionary<float,string>{{250f,nameof(Row)}});
 }

 [HarmonyPatch(typeof(Page_ModsConfig),"DoBottomButtons")]
 static class BottomButtons {
  static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)=>Replace(code,new Dictionary<float,string>{{150f,nameof(BottomButton)}});
 }

 // The mod page takes its size from Page.
 [HarmonyPatch(typeof(Page),nameof(Page.InitialSize),MethodType.Getter)]
 static class Size {
  static void Postfix(Page __instance,ref Vector2 __result){
   if(!(__instance is Page_ModsConfig)||ModClassic.On)return;
   __result.x=Mathf.Min(__result.x+Surplus+PanelsWidth,Mathf.Max(__result.x,UI.screenWidth-10f));
   __result.y=Mathf.Clamp(UI.screenHeight-100f,__result.y,Mathf.Max(__result.y,MaxHeight));
  }
 }

 /// <summary>The page's search field is drawn by the header instead.</summary>
 [HarmonyPatch(typeof(Page_ModsConfig),nameof(Page_ModsConfig.DoWindowContents))]
 static class HiddenSearch {
  static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code){
   foreach(var instruction in code){
    if(instruction.operand is MethodInfo called&&called.DeclaringType==typeof(QuickSearchWidget)&&called.Name=="OnGUI"){instruction.opcode=OpCodes.Call;instruction.operand=AccessTools.Method(typeof(ModListLayout),nameof(NoSearch));}
    yield return instruction;
   }
  }
 }

 /// <summary>The way back from the game's own window: a button beside the game's "Save", drawn after the game's
 /// widgets so that none of them covers it.</summary>
 [HarmonyPatch(typeof(Page_ModsConfig),nameof(Page_ModsConfig.DoWindowContents))]
 static class Back {
  static void Postfix(Page_ModsConfig __instance,Rect __0){
   if(!ModClassic.On)return;
   // As wide as its words need, within the room left of "save and close"; a longer translation takes the small font.
   var label=CoopUi.T("ModList.Modern");var font=Verse.Text.Font;
   Verse.Text.Font=GameFont.Small;
   float width=Mathf.Clamp(Verse.Text.CalcSize(label).x+16f,220f,250f);
   if(Verse.Text.CalcSize(label).x+12f>width)Verse.Text.Font=GameFont.Tiny;
   var button=new Rect(__0.xMax-200f-8f-width,__0.yMax-30f,width,30f);
   TooltipHandler.TipRegion(button,CoopUi.T("ModList.ModernTip"));
   if(Widgets.ButtonText(button,label))ModClassic.SetStyle(0);
   Verse.Text.Font=font;
  }
 }

 /// <summary>The title and the panels behind the lists and the chosen mod.</summary>
 [HarmonyPatch(typeof(Page_ModsConfig),nameof(Page_ModsConfig.DoWindowContents))]
 static class Frame {
  // The title, search and filters are drawn here; the page itself starts in the strip where its search was.
  static void Prefix(Page_ModsConfig __instance,ref Rect __0){
   // The game's window is left as it is; the way back to RimCoop's stands on it (Back).
   if(ModClassic.On)return;
   ModTheme.Skinned=true;
   // The frame is the background already: painting it here would cover the close button, drawn before the page.
   var font=Text.Font;var color=GUI.color;
   var top=__0.y;
   Text.Font=GameFont.Medium;GUI.color=ModTheme.Text;
   Widgets.Label(new Rect(__0.x+4f,top+1f,90f,34f),"Mods".Translate());
   GUI.color=color;Text.Font=GameFont.Small;
   // Room for the frame's close button in the corner.
   float right=__0.xMax-42f;
   if(ModHooks.OpenCatalog!=null&&ModTheme.Framed(ModManager.HeaderButton(ref right,top,CoopUi.T("Catalog.Open")),CoopUi.T("Catalog.Open")))ModHooks.OpenCatalog();
   ModManager.Toolbar(__instance,ref right,top,()=>Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(CoopUi.T("ModList.DisableAllConfirm"),()=>DisableAll(__instance))));
   string refresh=CoopUi.T("ModList.Refresh");
   var again=ModManager.HeaderButton(ref right,top,refresh);
   if(ModTheme.Flat(again,refresh))ModManager.Refresh(__instance);
   TooltipHandler.TipRegion(again,CoopUi.T("ModList.RefreshTip"));
   string resolve="ResolveModOrder".Translate();
   if(ModTheme.Flat(ModManager.HeaderButton(ref right,top,resolve),resolve)){ModsConfig.TrySortMods();ListsChanged?.SetValue(__instance,true);}
   var search=new Rect(__0.x+100f,top,right-__0.x-100f,34f);
   ModTheme.Fill(search,ModTheme.Panel);
   if(SearchField?.GetValue(__instance) is QuickSearchWidget widget){
    widget.OnGUI(search.ContractedBy(5f));
    // The field's own frame is painted over.
    var field=search.ContractedBy(5f);field.xMin+=24f;
    var edge=GUI.color;GUI.color=ModTheme.Panel;Widgets.DrawBox(field,2);GUI.color=edge;
    if(widget.filter.Text.Length==0){
     GUI.color=ModTheme.Muted;Text.Anchor=TextAnchor.MiddleLeft;
     Widgets.Label(new Rect(search.x+40f,search.y,search.width-44f,search.height),CoopUi.T("ModList.SearchHint"));
     Text.Anchor=TextAnchor.UpperLeft;GUI.color=color;
    }
   }
   TooltipHandler.TipRegion(search,CoopUi.T("ModList.SearchTip"));
   ModManager.Chips(__instance,new Rect(__0.x,top+42f,__0.width,28f));
   Text.Font=font;GUI.color=color;
   __0.yMin+=TopHeight-SearchRow;
   // Where the page puts them: the lists' names at 40, the lists from 70 to 40 above the bottom.
   float height=__0.height-34f-36f;
   Panel(new Rect(__0.x,__0.y+34f,Column(),height),true);
   Panel(new Rect(__0.x+SecondColumn(),__0.y+34f,Column(),height),true);
   Panel(new Rect(__0.x+Details(),__0.y+34f,__0.width-Details(),height),false);
   // Undo and redo close the chosen mod's panel.
   ModUndo.Bar(__instance,new Rect(__0.x+Details()+Padding,__0.yMax-36f-HistoryRow+4f,__0.width-Details()-2f*Padding,28f));
  }
  static void Panel(Rect r,bool header){
   ModTheme.Fill(r,ModTheme.Panel,8f);
   if(!header)return;
   ModTheme.Fill(new Rect(r.x,r.y,r.width,34f),ModTheme.Head,8f);
   Widgets.DrawBoxSolid(new Rect(r.x,r.y+24f,r.width,10f),ModTheme.Head);
  }
 }

 static readonly FieldInfo? ListsChanged=AccessTools.Field(typeof(Page_ModsConfig),"modListsDirty");

 /// <summary>
 /// Turns off every mod in the page's list except the game with its expansions, Harmony and RimCoop, without
 /// which this window would lose the button. As with any change here, it is kept only by "save and close".
 /// </summary>
 static void DisableAll(Page_ModsConfig page){
  foreach(var mod in ModLister.AllInstalledMods.Where(m=>m.Active&&!m.Official&&!Needed(m.PackageIdNonUnique)).ToList())mod.Active=false;
  ListsChanged?.SetValue(page,true);
 }

 static bool Needed(string id)=>string.Equals(id,"brrainz.harmony",StringComparison.OrdinalIgnoreCase)||string.Equals(id,"stickeers.rimcoop",StringComparison.OrdinalIgnoreCase);

 /// <summary>The names of the two lists, inside their panels, with the number of mods and a line under them.</summary>
 [HarmonyPatch(typeof(Page_ModsConfig),nameof(Page_ModsConfig.DoWindowContents))]
 static class Headers {
  static readonly FieldInfo? Disabled=AccessTools.Field(typeof(Page_ModsConfig),"filteredInactiveModListOrderCached");
  static readonly FieldInfo? Enabled=AccessTools.Field(typeof(Page_ModsConfig),"filteredActiveModListOrderCached");

  // The method's only labels of translated text are those two names.
  static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code){
   var label=AccessTools.Method(typeof(Widgets),nameof(Widgets.Label),new[]{typeof(Rect),typeof(TaggedString)});
   var header=AccessTools.Method(typeof(Headers),nameof(Header));
   foreach(var instruction in code){
    if(instruction.Calls(label))instruction.operand=header;
    yield return instruction;
   }
  }

  static void Header(Rect rect,TaggedString name){
   if(ModClassic.On){Widgets.Label(rect,name);return;}
   var anchor=Text.Anchor;var color=GUI.color;
   var line=new Rect(rect.x+10f,rect.y-3f,rect.width-20f,28f);
   Text.Anchor=TextAnchor.MiddleLeft;GUI.color=ModTheme.Amber;
   Widgets.Label(line,name);
   if((rect.x<1f?Disabled:Enabled)?.GetValue(null) is ICollection mods){
    Text.Anchor=TextAnchor.MiddleRight;GUI.color=ModTheme.Muted;
    Widgets.Label(line,mods.Count.ToString());
   }
   Text.Anchor=anchor;GUI.color=color;
  }
 }

 /// <summary>Keeps the chosen mod's information off the edges of its panel.</summary>
 [HarmonyPatch(typeof(Page_ModsConfig),"DoModInfo")]
 static class Inside {
  [HarmonyPriority(Priority.First)]
  static void Prefix(ref Rect __0){
   // Room for the button back.
   if(ModClassic.On){__0.yMin+=16f;return;}
   __0.x+=Padding;__0.width-=2f*Padding;
   // The page counts the top twice (it opens a group at the rectangle and starts at its y again).
   __0.yMin+=42f;
   // Room under it for undo and redo, and for the save button.
   __0.height-=38f+HistoryRow+6f;
  }
 }
}
}
