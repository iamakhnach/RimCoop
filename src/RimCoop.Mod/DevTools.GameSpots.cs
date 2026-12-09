using System;
using System.Collections.Generic;

namespace RimCoop {
/// <summary>
/// Where each of the game's own cheat actions is listed in the window. A spot is "page" or "page.section".
/// Names are the game's internal ones as CheatNames.Normal writes them. An action not named here (a mod's, or a
/// newer game's) is placed by its category.
/// </summary>
internal static partial class DevTools {
 static readonly string[][] SpotTable = {
  new[] { "things", "spawnfillarea(rect)", "spawnthingwithstyle", "spawnunminifiedthing", "spawnweapon", "spawnapparel", "tryspawnstackofmarketvalue",
   "spawnmealwithspecifics", "spawnthingset", "spawnfilth", "spawnstatuecraftedby", "spawnshuttle", "spawnrelic" },
  new[] { "pawns", "spawnpawnwithlifestage", "spawnnewborn", "spawnchild", "wateremergepawn", "spawnmechcluster", "spawnfactionleader", "spawnworldpawn",
   "spawnanimalgroup", "spawnbossgroup", "createcolonistduplicate", "duplicate", "generatecreepjoiner", "createbabyfromparents", "removeworldpawn" },
  new[] { "effects", "spawnflare", "pushheat", "lightningstrikedelayed", "volcanicdebris", "volcanicdebrisdelayed", "darklightatposition",
   "glowatposition", "clearallgas", "fillallgas", "attachfire" },
  new[] { "pawn.0", "addhediff", "healrandominjury(10)", "makeinjuriespermanent", "restorebodypart", "toggleimmunity", "grantimmunities", "activatehediffgiver",
   "addinfectionpathway", "damageuntildown", "damagetodeath", "applydamage", "givebirth", "forcesleep", "make+1yearolder", "make+1dayolder",
   "growpawntomaturity", "progresslifestage", "forcebirthday", "addgene", "removegene", "setxenotype", "setmutant", "revertmutant", "raisecorpseasshambler",
   "maxghoulupgrades", "endrevenanthypnosis", "emergemetalhorrors" },
  new[] { "pawn.1", "setskill", "maxskill", "maxallskills", "setpassion", "maxpassion", "maxallpassions", "givetrait", "removealltraits", "setbackstory",
   "giveability", "givepsylink", "trainanimal", "addlearningdesire", "trylearninggiver" },
  new[] { "pawn.2", "add/removepawnrelation", "addopiniontalksabout", "trydevelopboundrelation", "forceinteraction", "startgathering", "nuzzlepawn",
   "setideo", "setideorole", "certainty-20%" },
  new[] { "pawn.3", "addslave", "addprisoner", "addguest", "recruit", "enslave", "tameanimal", "togglerecruitable", "suppression+10%", "suppression-10%",
   "will+1", "will-1", "resistance-1", "resistance-10", "startslaverebellion(random)", "startslaverebellion(aggressive)", "startprisonbreak",
   "clearprisonerinteractionschedule", "makeguilty", "setfaction", "makefactionleader", "kidnapcolonist", "passtoworld" },
  new[] { "pawn.4", "tryjobgiver", "tryjoygiver", "endcurrentjob(interruptforced)", "checkforjoboverride", "togglemovement", "togglemaxmovespeed",
   "meleeattacktarget", "facecell(selected)", "setenemytargetfor(selected)", "swimat", "wearapparel(selected)", "equipprimary(selected)", "unlockallapparel",
   "changestyle", "setheadtype", "setbodytype", "lockrotation", "unlockrotation", "setgraphicsdirty", "trymakeanimalfishforfood" },
  new[] { "objects", "setstuff", "setquality", "setcolor", "changethingstyle", "rotate", "breakdown", "rot1day", "10damage", "300damage", "5000damage",
   "discard", "growplant1day", "makeplantleafless", "addtraittouniqueweapon", "removetraitfromuniqueweapon", "transfer", "setsourceprecept" },
  new[] { "map.0", "setterrain(rect)", "settempterrain(rect)", "cleartempterrain(rect)", "makerock(rect)", "cleararea(rect)", "makeemptyroom(rect)",
   "editroof(rect)", "fog(rect)", "unfog(rect)", "clearallfog", "refogmap", "pollute(rect)", "unpollute(rect)", "growpollution(x10cell)",
   "growpollution(x100cell)", "growpollution(x1000cell)", "addsnow", "addsand", "removesnow", "removesand", "clearallsnow", "clearallsand", "setfactionrect" },
  new[] { "map.1", "addgamecondition", "removegamecondition", "incrementtime", "adaptionprogress10days" },
  new[] { "map.2", "forceenemyassault", "forceenemyflee", "destroyfactionlessanimals", "destroyplayeranimals", "destroynon-colonists", "disablemechs" },
  new[] { "map.3", "usescatterer", "basegen", "sketchgen", "spawncomplex", "usegenstep", "regensection", "regenallmapmeshsections", "destroymap", "changemap",
   "regeneratecurrentmap", "regeneratecurrentmapstepped", "donextgenstep", "generatemapwithcaves", "runmapgenerator", "generatepocketmap",
   "regeneratemapwithlandmark", "addmutatortocurrentmaptile", "removemutatorfromcurrentmaptile", "rotateprefabspawn", "createprefab",
   "spawnplayerprefab", "spawnprefab", "spawnprefabblueprint", "revealhiddendefs" },
  new[] { "world.0", "setfactionrelations", "killfactionleader", "killkidnappedpawn", "killworldpawn", "addtradeshipofkind", "replacealltradeships", "visitorgift",
   "award4honor", "award10honor", "remove4honor", "reduceroyaltitle", "setroyaltitle", "forcereformincurrentmap", "retroactivelyaddlandmarkstoworld",
   "regeneratemapfeatures" },
  new[] { "world.1", "addprecept", "removeprecept", "removeritualobligation", "triggerdateritual", "add5daystoobligationtimer", "maxdevelopmentpoints",
   "adddevelopmentpoint", "cleardevelopmentpoints", "setanomalylevel", "discoverallentities", "simulatesanguophagemeeting", "resetbossgroupcooldown",
   "resetbossgroupkilledpawns" },
  new[] { "research", "addtechprinttoproject", "applytechprintonproject" },
  new[] { "minds", "mentalbreak", "stopmentalstate" },
  // Only looking at the game: nothing to share.
  new[] { "", "checkreachability", "comparelineofsight", "hsvatposition", "generatelandmarkscreenshots" },
 };
 static Dictionary<string, string>? spots;

 /// <summary>The spot of an action; empty: not listed.</summary>
 static string SpotOf(string label, string category) {
  if (spots == null) {
   spots = new Dictionary<string, string>(StringComparer.Ordinal);
   foreach (var row in SpotTable) for (int i = 1; i < row.Length; i++) spots[row[i]] = row[0];
  }
  switch (category) {
   case "Spawning": case "Pawns": case "General": case "Map": case "Incidents": case "Quests":
   case "Generation": case "Anomaly": case "Mechanoid": case "Insect": case "Ideoligion": break;
   default: return "";
  }
  if (spots.TryGetValue(CheatNames.Normal(label), out var spot)) return spot;
  switch (category) {
   case "Incidents": case "Quests": return "events";
   case "Spawning": return "things";
   case "Pawns": return "pawn.4";
   case "General": return "objects";
   case "Map": case "Generation": return "map.3";
   case "Mechanoid": case "Insect": return "map.2";
   default: return "world.1";
  }
 }
}
}
