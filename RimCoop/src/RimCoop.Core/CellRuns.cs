using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace RimCoop.Core {
/// <summary>
/// Map cells of one drag as runs of neighbouring indexes ("@width;first.length,..."): a large rectangle takes a few
/// bytes a row, so the whole drag stays one command (a zone split into several commands becomes several zones).
/// </summary>
public static class CellRuns {
 public const char Mark='@';
 public static string Encode(IEnumerable<(int x,int z)> cells,int width){
  var indexes=cells.Select(c=>c.z*width+c.x).Distinct().OrderBy(i=>i).ToList();
  var text=new StringBuilder().Append(Mark).Append(width.ToString(CultureInfo.InvariantCulture)).Append(';');
  for(int i=0;i<indexes.Count;){
   int from=i++;while(i<indexes.Count&&indexes[i]==indexes[i-1]+1)i++;
   if(from>0)text.Append(',');
   text.Append(indexes[from].ToString(CultureInfo.InvariantCulture)).Append('.').Append((i-from).ToString(CultureInfo.InvariantCulture));
  }
  return text.ToString();
 }
 public static List<(int x,int z)> Decode(string text){
  const int Most=1_000_000;
  int split=text.IndexOf(';');
  if(text.Length<1||text[0]!=Mark||split<0||!int.TryParse(text.Substring(1,split-1),NumberStyles.None,CultureInfo.InvariantCulture,out int width)||width<1)throw new InvalidDataException("Invalid cell list");
  var cells=new List<(int x,int z)>();
  foreach(var run in text.Substring(split+1).Split(new[]{','},StringSplitOptions.RemoveEmptyEntries)){
   var p=run.Split('.');
   if(p.Length!=2||!int.TryParse(p[0],NumberStyles.None,CultureInfo.InvariantCulture,out int from)||!int.TryParse(p[1],NumberStyles.None,CultureInfo.InvariantCulture,out int count)||count<1||count>Most-cells.Count||from>int.MaxValue-count)throw new InvalidDataException("Invalid cell list");
   for(int i=from;i<from+count;i++)cells.Add((i%width,i/width));
  }
  return cells;
 }
}
}
