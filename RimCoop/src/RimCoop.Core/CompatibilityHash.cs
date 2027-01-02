using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
namespace RimCoop.Core {
/// <summary>An active mod. Official content (Core and DLC) is identified by its id only: it is part of the
/// game version, and its files differ between the Windows, Mac and Linux installs.</summary>
public sealed class ContentPack {public string Id="",Root="";public bool Official;}
public static class CompatibilityHash {
 /// <summary>Files read as text by the game or its tools. They are compared as text: a byte-order mark and Windows
 /// line endings (added by some editors, archivers, git and transfer tools) do not change what the game loads.</summary>
 static readonly HashSet<string> TextExtensions=new HashSet<string>(StringComparer.OrdinalIgnoreCase){".xml",".json",".yaml",".yml",".csv",".cfg",".config",".ini",".xsl",".xslt",".glsl",".shader",".cginc",".rwa",".ctlr",".txt"};
 static string ContentDigest(string path){
  if(!TextExtensions.Contains(Path.GetExtension(path)))return Digest(path);
  var before=new FileInfo(path);long length=before.Length;var modified=before.LastWriteTimeUtc;byte[] bytes=File.ReadAllBytes(path);var after=new FileInfo(path);if(after.Length!=length||after.LastWriteTimeUtc!=modified)throw new IOException("Content changed while fingerprinting");
  int start=bytes.Length>=3&&bytes[0]==0xEF&&bytes[1]==0xBB&&bytes[2]==0xBF?3:0;var clean=new List<byte>(bytes.Length);for(int i=start;i<bytes.Length;i++)if(bytes[i]!=(byte)'\r')clean.Add(bytes[i]);
  using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(clean.ToArray())).Replace("-","");
 }
 static string Digest(string path){var before=new FileInfo(path);long length=before.Length;var modified=before.LastWriteTimeUtc;byte[] result;using(var stream=File.OpenRead(path))using(var sha=SHA256.Create())result=sha.ComputeHash(stream);var after=new FileInfo(path);if(after.Length!=length||after.LastWriteTimeUtc!=modified)throw new IOException("Content changed while fingerprinting");return BitConverter.ToString(result).Replace("-","");}
 /// <summary>Files that differ between computers without changing the game: Finder/Explorer metadata,
 /// hidden files, documentation, the Workshop id.</summary>
 /// <summary>Files and folders of a mod that the game never loads: source code and build leftovers (their
 /// <c>obj</c> caches hold the author's local paths), art sources, backups, and the Workshop page pictures.
 /// They differ between a Workshop copy, a local copy and a git checkout without changing the game.</summary>
 static readonly HashSet<string> NotLoadedExtensions=new HashSet<string>(StringComparer.OrdinalIgnoreCase){".cs",".csproj",".sln",".user",".cache",".pdb",".props",".targets",".dotsettings",".nupkg",".tt",".manifest",".psd",".pdn",".xcf",".kra",".blend",".old",".bak",".backup",".orig",".log",".zip",".rar",".7z",".gitignore",".gitattributes"};
 static readonly HashSet<string> NotLoadedFolders=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"Source","Sources","src","obj"};
 static readonly HashSet<string> ContentFolders=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"Textures","Sounds","Defs","Patches","Languages","Assemblies","AssetBundles"};
 static bool NotLoaded(string relative){
  var parts=relative.Split('/');string name=parts[parts.Length-1];
  // A folder of that name inside the game's content (Textures/.../src) is loaded like any other.
  for(int i=0;i<parts.Length-1;i++){if(ContentFolders.Contains(parts[i]))break;if(NotLoadedFolders.Contains(parts[i]))return true;}
  if(NotLoadedExtensions.Contains(Path.GetExtension(name)))return true;
  // A .txt is documentation, except the word lists the game makes names and texts from.
  if(string.Equals(Path.GetExtension(name),".txt",StringComparison.OrdinalIgnoreCase))return !IsWordList(parts);
  // About/ holds the Workshop page (preview, manifest); only About.xml (order, dependencies) matters.
  if(parts.Length==2&&string.Equals(parts[0],"About",StringComparison.OrdinalIgnoreCase)&&!string.Equals(name,"About.xml",StringComparison.OrdinalIgnoreCase))return true;
  return false;
 }
 /// <summary>Languages/&lt;language&gt;/Strings/…, in the mod's root or in a version folder.</summary>
 static bool IsWordList(string[] parts){
  for(int i=0;i+3<parts.Length;i++)if(string.Equals(parts[i],"Languages",StringComparison.OrdinalIgnoreCase)&&string.Equals(parts[i+2],"Strings",StringComparison.OrdinalIgnoreCase))return true;
  return false;
 }
 static bool Junk(string name)=>name.StartsWith(".",StringComparison.Ordinal)||string.Equals(name,"Thumbs.db",StringComparison.OrdinalIgnoreCase)||string.Equals(name,"desktop.ini",StringComparison.OrdinalIgnoreCase);
 /// <param name="gameVersion">When given, the game is identified by its version text (the same on every
 /// platform) instead of the digest of its assembly.</param>
 /// <param name="report">Receives one line per part ("game", each mod), for comparing two computers.</param>
 /// <param name="settingsFiles">When given, exactly these saved settings (stable name → file path) instead
 /// of every Mod_*.xml in the folder: the active mods' own settings, named by mod id, not by folder name.</param>
 /// <summary>Small mods (RimCoop itself among them) also list each file in the report, so a refusal names
 /// the exact file that differs.</summary>
 const int FileLinesLimit=40;
 /// <param name="settingsValues">Settings that are not a file of their own (name → normalized value), e.g. the
 /// game-changing part of a mod's entry in HugsLib's shared settings file.</param>
 public static string Compute(string gameAssembly,IEnumerable<ContentPack> packs,string settingsFolder,string? gameVersion=null,List<string>? report=null,IEnumerable<KeyValuePair<string,string>>? settingsFiles=null,IEnumerable<KeyValuePair<string,string>>? settingsValues=null){
  using(var data=new MemoryStream())using(var writer=new BinaryWriter(data,Encoding.UTF8,true)){
   writer.Write("RimCoop-content-3");string game=gameVersion??Digest(gameAssembly);writer.Write(game);report?.Add("game "+game);var list=packs.Where(p=>!ModListDiff.Ignored(p.Id)).ToList();writer.Write(list.Count);var fileLines=new List<string>();
   // The id without the "_steam"/"_copy" ending the game adds when a mod is installed twice (a local copy
   // and the Workshop one): the same mod on another computer has the plain id.
   foreach(var pack in list){if(string.IsNullOrEmpty(pack.Id)||!Directory.Exists(pack.Root))throw new InvalidDataException("Missing active content pack");writer.Write(ModListDiff.Normalize(pack.Id));
    if(pack.Official){writer.Write(-1);report?.Add("mod "+pack.Id+" (official)");continue;}
    string root=Path.GetFullPath(pack.Root).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)+Path.DirectorySeparatorChar;
    var files=Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories).Where(p=>{var relative=p.Substring(root.Length);var parts=relative.Split(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);var name=Path.GetFileName(p);return !parts.Any(part=>part==".git"||part==".svn"||part==".hg"||part=="__MACOSX"||part.StartsWith(".",StringComparison.Ordinal))&&!Junk(name)&&!string.Equals(Path.GetExtension(name),".md",StringComparison.OrdinalIgnoreCase)&&!string.Equals(Path.GetExtension(name),".html",StringComparison.OrdinalIgnoreCase)&&!string.Equals(Path.GetExtension(name),".htm",StringComparison.OrdinalIgnoreCase);}).Select(p=>new{Path=p,Name=p.Substring(root.Length).Replace('\\','/')}).Where(p=>!NotLoaded(p.Name)).OrderBy(p=>p.Name,StringComparer.Ordinal).ToList();writer.Write(files.Count);var packHash=new StringBuilder();foreach(var f in files){var d=ContentDigest(f.Path);writer.Write(f.Name);writer.Write(d);packHash.Append(f.Name).Append(d);if(files.Count<=FileLinesLimit)fileLines.Add("file "+pack.Id+"/"+f.Name.Replace(' ','_')+" "+d.Substring(0,12));}
    if(report!=null){using(var sha=SHA256.Create())report.Add("mod "+pack.Id+" "+files.Count+" files "+BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(packHash.ToString()))).Replace("-","").Substring(0,12));}
   }
   var settings=settingsFiles!=null?settingsFiles.Where(e=>File.Exists(e.Value)).OrderBy(e=>e.Key,StringComparer.Ordinal).ToList()
    :(Directory.Exists(settingsFolder)?Directory.EnumerateFiles(settingsFolder,"*",SearchOption.TopDirectoryOnly).Where(p=>Path.GetFileName(p).StartsWith("Mod_",StringComparison.OrdinalIgnoreCase)&&Path.GetFileName(p).IndexOf("RimCoop",StringComparison.OrdinalIgnoreCase)<0&&string.Equals(Path.GetExtension(p),".xml",StringComparison.OrdinalIgnoreCase)).Select(p=>new KeyValuePair<string,string>(Path.GetFileName(p),p)).OrderBy(e=>e.Key,StringComparer.Ordinal).ToList():new List<KeyValuePair<string,string>>());
   // Keys and passwords are each player's own: the settings are compared without them.
   var compared=settings.Select(e=>new KeyValuePair<string,string?>(e.Key,SecretSettings.Digest(File.ReadAllBytes(e.Value)))).Where(e=>e.Value!=null).ToList();
   writer.Write(compared.Count);foreach(var e in compared){var d=e.Value!;writer.Write(e.Key);writer.Write(d);report?.Add("settings "+e.Key+" "+d.Substring(0,12));}
   if(settingsValues!=null)foreach(var e in settingsValues.OrderBy(e=>e.Key,StringComparer.Ordinal)){string d;using(var sha=SHA256.Create())d=BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(e.Value))).Replace("-","");writer.Write("value:"+e.Key);writer.Write(d);report?.Add("settings "+e.Key+" "+d.Substring(0,12)+" ("+e.Value+")");}report?.AddRange(fileLines);writer.Flush();data.Position=0;using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(data)).Replace("-","");
  }
 }
}
}
