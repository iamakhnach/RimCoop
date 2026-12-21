using System;
namespace RimCoop.Core {
public enum ColonyTask:int{None=0,Mine=1,Cut=2,Harvest=3,Deconstruct=4,Haul=5,Forbid=6,Unforbid=7,Cancel=8,Chop=9,Hunt=10,Strip=11,Claim=12,Uninstall=13,MarkAdd=14,MarkRemove=15}
[Flags] public enum TaskMarks:ushort{None=0,Mine=1,Cut=2,Harvest=4,Deconstruct=8,Haul=16,Forbidden=32,Hunt=64,Strip=128,Uninstall=256}
public static class TaskNames {
 public static string Label(ColonyTask task){switch(task){case ColonyTask.Mine:return "Mine";case ColonyTask.Cut:return "Cut plants";case ColonyTask.Chop:return "Chop wood";case ColonyTask.Harvest:return "Harvest";case ColonyTask.Deconstruct:return "Deconstruct";case ColonyTask.Haul:return "Haul";case ColonyTask.Forbid:return "Forbid";case ColonyTask.Unforbid:return "Allow";case ColonyTask.Cancel:return "Cancel orders";case ColonyTask.Hunt:return "Hunt";case ColonyTask.Strip:return "Strip";case ColonyTask.Claim:return "Claim";case ColonyTask.Uninstall:return "Uninstall";default:return "Select";}}
}
}
