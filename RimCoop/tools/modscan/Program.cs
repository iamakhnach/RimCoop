// Static scan of mod assemblies for co-op desync candidates. Args: mods.tsv gameManagedDir
using System.Text.RegularExpressions;
using Mono.Cecil;
using Mono.Cecil.Cil;

var resolver = new DefaultAssemblyResolver();
resolver.AddSearchDirectory(args[1]);
var rows = File.ReadAllLines(args[0]).Select(l => l.Split('\t')).Where(r => r[4] != "").ToList();
foreach (var r in rows) foreach (var d in r[4].Split(';')) resolver.AddSearchDirectory(Path.GetDirectoryName(d));
var rp = new ReaderParameters { AssemblyResolver = resolver };
var modOf = new Dictionary<ModuleDefinition, string>();
var types = new List<TypeDefinition>();
foreach (var r in rows) foreach (var d in r[4].Split(';')) {
 var m = ModuleDefinition.ReadModule(d, rp);
 modOf[m] = r[0] + "|" + r[2];
 types.AddRange(m.GetTypes());
 if (m.AssemblyReferences.Any(a => a.Name == "0MultiplayerAPI")) Emit(m, "MPAPI", m.Name, "references 0MultiplayerAPI");
}
var modules = modOf.Keys.ToHashSet();

void Emit(ModuleDefinition m, string kind, string where, string what) => Console.WriteLine(string.Join("\t", modOf[m], kind, where, what));
MethodDefinition Local(MethodReference r) { try { var d = r.Resolve(); return d != null && modules.Contains(d.Module) ? d : null; } catch { return null; } }
var baseCache = new Dictionary<string, HashSet<string>>();
HashSet<string> Bases(TypeDefinition t) {
 if (baseCache.TryGetValue(t.FullName, out var s)) return s;
 s = new HashSet<string>();
 var c = t;
 while (c != null) { s.Add(c.FullName); foreach (var i in c.Interfaces) s.Add(i.InterfaceType.FullName); var b = c.BaseType; if (b == null) break; s.Add(b.FullName); try { c = b.Resolve(); } catch { c = null; } }
 return baseCache[t.FullName] = s;
}
string Short(MethodDefinition m) => m.DeclaringType.FullName + "::" + m.Name;
IEnumerable<Instruction> Code(MethodDefinition m) => m.HasBody ? m.Body.Instructions : Enumerable.Empty<Instruction>();

// virtual overrides inside the mods: base method name -> overriders
var overrides = new Dictionary<string, List<MethodDefinition>>();
foreach (var t in types) foreach (var m in t.Methods.Where(m => m.IsVirtual && !m.IsNewSlot && m.HasBody)) {
 var b = t.BaseType;
 while (b != null) { TypeDefinition bd; try { bd = b.Resolve(); } catch { break; } if (bd == null || !modules.Contains(bd.Module)) break;
  var key = bd.FullName + "::" + m.Name; if (!overrides.TryGetValue(key, out var l)) overrides[key] = l = new(); l.Add(m); b = bd.BaseType; }
}

var simName = new Regex(@"^(Tick|TickRare|TickLong|TickInterval|CompTick|CompTickRare|CompTickLong|CompTickInterval|MapComponentTick|GameComponentTick|WorldComponentTick|PostTick|PostTickInterval|Impact|TryExecuteWorker|MakeNewToils|TryGiveJob|CurrentStateInternal|ApplyAndMarkChanges|PostAdd|PostRemoved|Notify_\w+|SpawnSetup|PostSpawnSetup|PostDestroy|DeSpawn|PostPreApplyDamage|PostApplyDamage|JobOnThing|HasJobOnThing|PotentialWorkThingsGlobal|TryCastShot|WarmupComplete|DoEffect|ApplyOnPawn|Generate|GenerateIntoMap|Resolve)$");
var drawName = new Regex(@"^(Draw|DrawAt|DrawWorker|DynamicDrawPhaseAt|PostDraw|Print|PostPrintOnto|DrawExtraSelectionOverlays|PostDrawExtraSelectionOverlays|CompDrawExtraSelectionOverlays|MapComponentUpdate|MapComponentDraw|MapComponentOnGUI|GameComponentUpdate|GameComponentOnGUI|WorldComponentUpdate|DoWindowContents|FillTab|GizmoOnGUI|DrawGUIOverlay|SectionLayerRegenerate|Regenerate)$");
var gameRoot = new Regex(@"^(Verse|RimWorld|Vehicles|VEF|PipeSystem|Outposts|KCSG|MVCF)\.");

Dictionary<MethodDefinition, MethodDefinition> Reach(IEnumerable<MethodDefinition> roots, bool stopAtWindows) {
 var from = new Dictionary<MethodDefinition, MethodDefinition>(); var q = new Queue<MethodDefinition>();
 foreach (var r in roots) if (from.TryAdd(r, r)) q.Enqueue(r);
 while (q.Count > 0) {
  var m = q.Dequeue();
  foreach (var i in Code(m)) {
   if (i.Operand is not MethodReference mr) continue;
   var d = Local(mr); if (d == null) continue;
   if (stopAtWindows && d.IsConstructor && Bases(d.DeclaringType).Contains("Verse.Window")) continue;
   if (from.TryAdd(d, from[m])) q.Enqueue(d);
   if (i.OpCode == OpCodes.Callvirt && overrides.TryGetValue(d.DeclaringType.FullName + "::" + d.Name, out var ov)) foreach (var o in ov) if (from.TryAdd(o, from[m])) q.Enqueue(o);
  }
 }
 return from;
}

var all = types.SelectMany(t => t.Methods).Where(m => m.HasBody).ToList();
bool Gameish(TypeDefinition t) => Bases(t).Any(b => gameRoot.IsMatch(b));
var simRoots = all.Where(m => simName.IsMatch(m.Name) && Gameish(m.DeclaringType)).ToList();
var drawRoots = all.Where(m => drawName.IsMatch(m.Name) && Gameish(m.DeclaringType)).ToList();
var sim = Reach(simRoots, true);
var draw = Reach(drawRoots, true);

string Call(Instruction i) => i.Operand is MethodReference r ? r.DeclaringType.FullName + "::" + r.Name : null;
var view = new Regex(@"^(Verse\.Find::get_(CurrentMap|CameraDriver|Selector|WorldSelector)|Verse\.UI::(Mouse\w+)|UnityEngine\.Event::get_current|UnityEngine\.Input::\w+|Verse\.CameraDriver::\w+|Verse\.GenView::\w+)$");
var nondet = new Regex(@"^(System\.Guid::NewGuid|System\.Diagnostics\.Stopwatch::\w+|System\.Threading\.Thread::\.ctor|System\.Threading\.Tasks\.(Task|Parallel|TaskFactory)::\w+|System\.Threading\.ThreadPool::\w+|UnityEngine\.Time::get_(fixedTime|timeAsDouble|realtimeSinceStartupAsDouble|unscaledTimeAsDouble|fixedDeltaTime|smoothDeltaTime|timeSinceLevelLoad))$");
var rand = new Regex(@"^Verse\.(Rand::|GenCollection::(RandomElement\w*|TryRandomElement\w*|InRandomOrder|Shuffle)|FloatRange::get_RandomInRange|IntRange::get_RandomInRange|SimpleCurve::get_)");

foreach (var m in all) {
 bool s = sim.ContainsKey(m), d = draw.ContainsKey(m);
 var calls = Code(m).Select(Call).Where(c => c != null).ToList();
 if (s) {
  foreach (var c in calls.Where(c => view.IsMatch(c)).Distinct()) Emit(m.Module, "SIM_VIEW", Short(m), c.Split('.').Last() + "  <= " + Short(sim[m]));
  foreach (var c in calls.Where(c => nondet.IsMatch(c)).Distinct()) Emit(m.Module, "SIM_NONDET", Short(m), c + "  <= " + Short(sim[m]));
  if (!m.IsConstructor && !m.Name.StartsWith("<.cctor")) foreach (var i in Code(m)) {
   if (i.OpCode == OpCodes.Stsfld && i.Operand is FieldReference f && !f.DeclaringType.Name.StartsWith("<>")) Emit(m.Module, "SIM_STATIC", Short(m), "write " + f.DeclaringType.FullName + "." + f.Name);
   if (i.OpCode == OpCodes.Ldsfld && i.Operand is FieldReference g && Regex.IsMatch(g.FieldType.FullName, @"Dictionary|HashSet|List`|Queue|Stack") && !g.DeclaringType.Name.StartsWith("<>")) {
    var n = i.Next; for (int k = 0; k < 5 && n != null; k++, n = n.Next) if (Call(n) is string cc && Regex.IsMatch(cc, @"::(Add|Remove|Clear|set_Item|Enqueue|Push|SetOrAdd|TryAdd|AddRange)$")) { Emit(m.Module, "SIM_STATICCOLL", Short(m), cc.Split("::")[1] + " " + g.DeclaringType.FullName + "." + g.Name); break; }
   }
  }
 }
 if (d && calls.Any(c => rand.IsMatch(c)) && !calls.Any(c => c.EndsWith("Rand::PushState") || c.EndsWith("RandBlock::.ctor")))
  Emit(m.Module, "DRAW_RAND", Short(m), string.Join(",", calls.Where(c => rand.IsMatch(c)).Select(c => c.Split('.').Last()).Distinct()) + "  <= " + Short(draw[m]));
 // random numbers gated by what the player sees, in any code
 if (calls.Any(c => rand.IsMatch(c) && !c.Contains("PushState")) && calls.Any(c => c.Contains("GenView::") || c.Contains("Find::get_CurrentMap") || c.Contains("CameraDriver::")))
  Emit(m.Module, "VIEW_GATED_RAND", Short(m), s ? "sim" : d ? "draw" : "?");
}

// gizmos that are not commands, or commands with own input handling
foreach (var t in types.Where(t => !t.IsAbstract)) {
 var b = Bases(t);
 if (!b.Contains("Verse.Gizmo") || b.Contains("Verse.Designator")) continue;
 var gui = t.Methods.Where(m => m.Name is "GizmoOnGUI" or "ProcessInput" or "GizmoOnGUIInt" or "DrawHeader" or "get_Target" or "set_Target" or "DragEnded").ToList();
 var inner = Reach(t.Methods.Concat(t.NestedTypes.SelectMany(n => n.Methods)).Where(m => m.HasBody), true).Keys.Where(m => m.DeclaringType == t || m.DeclaringType.DeclaringType == t).ToList();
 var writes = inner.Where(m => !m.IsConstructor).SelectMany(Code).Select(i => i.OpCode == OpCodes.Stfld && i.Operand is FieldReference f && f.DeclaringType.FullName != t.FullName && !f.DeclaringType.Name.StartsWith("<") ? f.DeclaringType.Name + "." + f.Name : Call(i) is string c && Regex.IsMatch(c, @"^(?!UnityEngine|System|Verse\.(Widgets|Text|GUI)).*::set_") ? c.Split('.').Last() : null).Where(x => x != null).Distinct().Take(8);
 if (!b.Contains("Verse.Command")) Emit(t.Module, "GIZMO_CUSTOM", t.FullName, "writes: " + string.Join(", ", writes));
 else if (gui.Count > 0 && gui.Any(m => m.Name is "GizmoOnGUI" or "ProcessInput" or "GizmoOnGUIInt")) Emit(t.Module, "COMMAND_OWN", t.FullName, string.Join(",", gui.Select(m => m.Name)) + " writes: " + string.Join(", ", writes));
}

// button actions: same classification RimCoop applies (GizmoInput.Classify)
var uiTypes = new HashSet<string> { "Verse.WindowStack", "RimWorld.Targeter", "Verse.DesignatorManager", "Verse.CameraJumper", "Verse.CameraDriver", "RimWorld.MainTabsRoot", "Verse.FloatMenu", "RimWorld.StorageSettingsClipboard", "RimWorld.Planet.WorldTargeter", "RimWorld.Planet.TilePicker", "RimWorld.WorldTargeter", "RimWorld.TilePicker" };
foreach (var m in all) foreach (var i in Code(m)) {
 if (i.OpCode != OpCodes.Stfld || i.Operand is not FieldReference f || !(f.Name is "action" or "toggleAction") || !f.DeclaringType.Name.StartsWith("Command")) continue;
 var p = i.Previous; while (p != null && p.OpCode != OpCodes.Ldftn) p = p.Previous;
 if (p?.Operand is not MethodReference ar || Local(ar) is not MethodDefinition act) continue;
 bool ui = false, sel = false; var writes = new List<string>(); var seen = new HashSet<MethodDefinition>();
 void Scan(MethodDefinition x, int depth) {
  if (!seen.Add(x)) return;
  foreach (var j in Code(x)) {
   if (j.OpCode == OpCodes.Stfld && j.Operand is FieldReference w && !w.DeclaringType.Name.StartsWith("<")) writes.Add(w.DeclaringType.Name + "." + w.Name);
   if (j.Operand is not MethodReference r) continue;
   var tn = r.DeclaringType.FullName;
   if (uiTypes.Contains(tn) || r.Name == ".ctor" && r.DeclaringType.Name.StartsWith("Dialog_")) ui = true;
   if (tn == "RimWorld.Selector" || tn == "Verse.Selector") { if (r.Name.StartsWith("get_")) sel = true; else ui = true; }
   var d = Local(r);
   if (d != null && depth < 2) Scan(d, depth + 1);
  }
 }
 Scan(act, 0);
 if (ui && writes.Count > 0) Emit(m.Module, "BTN_UI_WRITES", Short(act), string.Join(", ", writes.Distinct().Take(6)));
 else if (!ui && sel) Emit(m.Module, "BTN_SELECTION", Short(act), "reads selection -> blocked in co-op");
}

// windows and tabs that call into the game (EditWatch cannot send that)
var mutator = new Regex(@"^((Verse|RimWorld)[\w\.]*)::(Spawn|TryPlaceThing|Destroy|MakeThing|TryTakeOrderedJob|StartJob|AddHediff|RemoveHediff|SetFaction|GainAbility|AddGene|RemoveGene|SplitOff|TryAdd|TryAddOrTransfer|TryDrop\w*|ReceiveLetter|GainTrait|RemoveTrait|GeneratePawn|Kill|TryAffectGoodwill\w*|Learn|GainXp|TryGainMemory|Add|MakeJob)$");
var gameThing = new Regex(@"GenSpawn|GenPlace|Thing|Pawn|Hediff|Ability|Gene|Trait|Letter|Faction|Job|Skill|Memory|WorldObjects|Quest");
foreach (var t in types.Where(t => !t.IsAbstract)) {
 var b = Bases(t);
 bool win = b.Contains("Verse.Window"), tab = b.Contains("Verse.InspectTabBase"), mainTab = b.Contains("RimWorld.MainTabWindow");
 if (!win && !tab) continue;
 var reach = Reach(t.Methods.Concat(t.NestedTypes.SelectMany(n => n.Methods)).Where(m => m.HasBody && !m.IsConstructor), true);
 var hits = reach.Keys.SelectMany(Code).Select(Call).Where(c => c != null && mutator.IsMatch(c) && gameThing.IsMatch(c)).Select(c => c.Split('.').Last()).Distinct().Take(8).ToList();
 var own = reach.Keys.SelectMany(Code).Where(j => j.OpCode == OpCodes.Stfld && j.Operand is FieldReference w && modules.Any(mm => mm.Assembly.Name.Name == w.DeclaringType.Scope.Name || w.DeclaringType.Scope == mm) && !Bases2(w).Contains("Verse.Window") && !w.DeclaringType.Name.StartsWith("<")).Select(j => ((FieldReference)j.Operand).DeclaringType.Name + "." + ((FieldReference)j.Operand).Name).Distinct().Take(6).ToList();
 Emit(t.Module, mainTab ? "MAINTAB" : tab ? "ITAB" : "WINDOW", t.FullName, (hits.Count > 0 ? "CALLS " + string.Join(", ", hits) : "") + (own.Count > 0 ? "  FIELDS " + string.Join(", ", own) : ""));
}
// ---- Harmony patches: they run inside whatever they patch, so the passes above never start from them ----
string Target(MethodDefinition m) {
 string type = "", name = "";
 foreach (var a in m.DeclaringType.CustomAttributes.Concat(m.CustomAttributes).Where(a => a.AttributeType.Name == "HarmonyPatch"))
  foreach (var v in a.ConstructorArguments) {
   if (v.Value is TypeReference t) type = t.Name;
   else if (v.Value is string text) name = text;
  }
 return type.Length == 0 && name.Length == 0 ? "?" : type + "." + name;
}
bool IsPatch(MethodDefinition m) => m.IsStatic && (m.Name is "Prefix" or "Postfix" or "Finalizer" || m.CustomAttributes.Any(a => a.AttributeType.Name is "HarmonyPrefix" or "HarmonyPostfix" or "HarmonyFinalizer")
 || m.DeclaringType.CustomAttributes.Any(a => a.AttributeType.Name == "HarmonyPatch") && (m.Name.EndsWith("Prefix") || m.Name.EndsWith("Postfix")));
var uiTarget = new Regex(@"(Draw|OnGUI|DoWindowContents|FillTab|DoCell|DoHeader|Gizmo|FloatMenu|Label|Tooltip|InspectString|Portrait|Render|Icon|Color|Listing|Window|Tab|UI|Dialog|Page_|Print|Graphic|Mote|Overlay|Camera|Selector|Readout|Alert|Explanation|Description|Summary)");
var button = new Regex(@"^(Verse\.Widgets::(Button\w*|Checkbox\w*|RadioButton\w*|HorizontalSlider|TextField\w*|IntEntry)|Verse\.Listing_Standard::(Button\w*|CheckboxLabeled|Slider\w*|RadioButton)|Verse\.FloatMenuOption::\.ctor)$");
var writesGame = new Regex(@"Thing|Pawn|Comp|Map|Hediff|Bill|Job|Faction|Ideo|Gene|Ability|Caravan|WorldObject|Zone|Area|Policy|Outfit|Research|Quest|Storyteller|Game|World|Settlement|Vehicle|Building");

(List<string> calls, List<string> fields) Effects(MethodDefinition root) {
 var seen = Reach(new[] { root }, true).Keys.Concat(root.DeclaringType.NestedTypes.SelectMany(n => n.Methods).Where(x => x.HasBody && x.Name.Contains("<" + root.Name + ">"))).Distinct().ToList();
 var calls = seen.SelectMany(Code).Select(Call).Where(c => c != null && mutator.IsMatch(c) && gameThing.IsMatch(c)).Select(c => c.Split('.').Last()).Distinct().Take(8).ToList();
 var fields = seen.Where(x => !x.IsConstructor).SelectMany(Code)
  .Where(j => j.OpCode == OpCodes.Stfld && j.Operand is FieldReference w && !w.DeclaringType.Name.StartsWith("<") && writesGame.IsMatch(w.DeclaringType.Name) && !w.DeclaringType.Name.Contains("Settings") && !w.DeclaringType.Name.StartsWith("Command") && !w.DeclaringType.Name.StartsWith("Gizmo"))
  .Select(j => (FieldReference)j.Operand).Select(w => w.DeclaringType.Name + "." + w.Name).Distinct().Take(8).ToList();
 return (calls, fields);
}

foreach (var m in all.Where(IsPatch)) {
 var target = Target(m);
 var reach = Reach(new[] { m }, true).Keys.ToList();
 var calls = reach.SelectMany(Code).Select(Call).Where(c => c != null).Distinct().ToList();
 bool ui = target != "?" && uiTarget.IsMatch(target);
 if (!ui) {
  foreach (var c in calls.Where(c => view.IsMatch(c))) Emit(m.Module, "PATCH_VIEW", Short(m), c.Split('.').Last() + "  @ " + target);
  foreach (var c in calls.Where(c => nondet.IsMatch(c))) Emit(m.Module, "PATCH_NONDET", Short(m), c + "  @ " + target);
  foreach (var x in reach.Where(x => !x.IsConstructor && !x.Name.StartsWith("<.cctor"))) foreach (var i in Code(x))
   if (i.OpCode == OpCodes.Stsfld && i.Operand is FieldReference f && !f.DeclaringType.Name.StartsWith("<")) Emit(m.Module, "PATCH_STATIC", Short(m), "write " + f.DeclaringType.Name + "." + f.Name + "  @ " + target);
 } else {
  var (c, f) = Effects(m);
  if (c.Count + f.Count > 0) Emit(m.Module, "PATCH_UI_WRITES", Short(m), "CALLS " + string.Join(", ", c) + " FIELDS " + string.Join(", ", f) + "  @ " + target);
 }
}

// every place that draws a button, a checkbox or a menu option and changes the game from there
foreach (var m in all.Where(m => Code(m).Select(Call).Any(c => c != null && button.IsMatch(c)))) {
 var (c, f) = Effects(m);
 if (c.Count > 0) Emit(m.Module, "UI_CLICK_CALLS", Short(m), string.Join(", ", c) + (f.Count > 0 ? "  FIELDS " + string.Join(", ", f) : ""));
}

// ---- state a joining guest does not share, the computer's own files and preferences, address-based hashes ----
var playRoots = simRoots.Concat(all.Where(m => IsPatch(m) && !uiTarget.IsMatch(Target(m).Split('.').Last()))).Distinct().ToList();
var play = Reach(playRoots, true);
// Static numbers, flags and number-keyed tables that are both changed and read in play: what survives loading a game on one computer.
var written = new Dictionary<string, (FieldDefinition f, List<MethodDefinition> by)>();
var readInPlay = new HashSet<string>();
FieldDefinition StaticField(Instruction i) { if (i.Operand is not FieldReference r) return null; try { var d = r.Resolve(); return d != null && d.IsStatic && !d.IsInitOnly && modules.Contains(d.Module) || d != null && d.IsStatic && modules.Contains(d.Module) ? d : null; } catch { return null; } }
bool Stateful(TypeReference t) => t.FullName is "System.Int32" or "System.Int64" or "System.Boolean" or "System.Single" || Regex.IsMatch(t.FullName, @"(Dictionary|HashSet|SortedList)`\d<(System\.Int32|System\.Int64|System\.String|System\.ValueTuple)");
foreach (var m in play.Keys.Where(m => !m.IsConstructor && !m.Name.StartsWith("<.cctor"))) foreach (var i in Code(m)) {
 if (i.OpCode != OpCodes.Stsfld && i.OpCode != OpCodes.Ldsfld && i.OpCode != OpCodes.Ldsflda) continue;
 var f = StaticField(i); if (f == null || f.DeclaringType.Name.StartsWith("<") || f.Name.Contains("<>") || !Stateful(f.FieldType)) continue;
 bool write = i.OpCode == OpCodes.Stsfld || i.OpCode == OpCodes.Ldsflda;
 if (!write) { var n = i.Next; for (int k = 0; k < 5 && n != null; k++, n = n.Next) if (Call(n) is string c && Regex.IsMatch(c, @"::(Add|Remove|set_Item|SetOrAdd|TryAdd|Increment)$")) { write = true; break; } readInPlay.Add(f.FullName); }
 if (write) { if (!written.TryGetValue(f.FullName, out var w)) written[f.FullName] = w = (f, new()); if (!w.by.Contains(m)) w.by.Add(m); }
}
foreach (var (key, (f, by)) in written.Select(p => (p.Key, p.Value)))
 if (readInPlay.Contains(key)) Emit(f.Module, "STATE", f.DeclaringType.FullName + "." + f.Name, f.FieldType.Name + " written by " + string.Join(", ", by.Take(3).Select(x => x.DeclaringType.Name + "::" + x.Name)));

var machine = new Regex(@"^(System\.IO\.(File|Directory|StreamReader|FileStream)::(\w*Read\w*|Exists|GetFiles|EnumerateFiles|\.ctor|Open\w*)|Verse\.Prefs::get_\w+|System\.Environment::get_(ProcessorCount|MachineName|UserName|OSVersion)|UnityEngine\.SystemInfo::\w+|UnityEngine\.Screen::get_\w+|System\.GC::GetTotalMemory|UnityEngine\.QualitySettings::\w+|Verse\.LongEventHandler::(QueueLongEvent|ExecuteWhenFinished))$");
foreach (var m in play.Keys) foreach (var c in Code(m).Select(Call).Where(c => c != null && machine.IsMatch(c) && !c.EndsWith("get_DevMode") && !c.EndsWith("get_LogVerbose")).Distinct())
 Emit(m.Module, "MACHINE", Short(m), c.Split('.').Last() + "  <= " + Short(play[m]));
foreach (var m in play.Keys.Where(m => m.Name is not ("GetHashCode" or "Equals"))) foreach (var i in Code(m))
 if (Call(i) is "System.Object::GetHashCode" or "System.Runtime.CompilerServices.RuntimeHelpers::GetHashCode") {
  var near = new List<string>(); var n = i.Next; for (int k = 0; k < 6 && n != null; k++, n = n.Next) near.Add(Call(n) ?? n.OpCode.Name);
  Emit(m.Module, "OBJ_HASH", Short(m), string.Join(" ", near.Where(x => x.StartsWith("rem") || x.Contains("Rand") || x.Contains("Combine"))));
 }

HashSet<string> Bases2(FieldReference f) { try { var d = f.DeclaringType.Resolve(); return d == null ? new() : Bases(d); } catch { return new(); } }
