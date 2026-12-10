using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// RimCoop's picture behind the main menu. It is lent to the game's own background for one draw and taken back,
/// so the background chosen in the game's options returns as soon as the setting is off.
/// </summary>
[HarmonyPatch(typeof(UI_BackgroundMain),nameof(UI_BackgroundMain.BackgroundOnGUI))]
static class MenuWallpaperPatch {
 static Texture2D? normal,wide;static bool loaded;
 // Halfway between the shapes of the two pictures (16:9 and 2:1).
 const float WideFrom=1.89f;

 static Texture2D? Picture(){
  if(!loaded){loaded=true;normal=ContentFinder<Texture2D>.Get("RimCoop/MenuWallpaper/Normal",false);wide=ContentFinder<Texture2D>.Get("RimCoop/MenuWallpaper/Wide",false);}
  return (float)UI.screenWidth/UI.screenHeight>=WideFrom?wide??normal:normal;
 }

 static void Prefix(UI_BackgroundMain __instance,out Texture2D? __state){
  __state=__instance.overrideBGImage;
  if(!RimCoopSettings.Current.menuWallpaper)return;
  var picture=Picture();
  if(picture!=null)__instance.overrideBGImage=picture;
 }

 static void Finalizer(UI_BackgroundMain __instance,Texture2D? __state)=>__instance.overrideBGImage=__state;
}
}
