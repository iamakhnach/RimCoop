using System.IO;
namespace RimCoop.Core {
public sealed class WorldState {public string Scope="";public bool Busy;}
public static class WorldStateWire {
 public static byte[] Encode(WorldState state)=>Wire.Payload(w=>{if(state.Scope.Length!=32)throw new InvalidDataException("Invalid world scope");Wire.Text(w,state.Scope);w.Write(state.Busy);});
 public static WorldState Decode(byte[] data)=>Wire.Decode(data,r=>{var state=new WorldState{Scope=Wire.Text(r),Busy=r.ReadBoolean()};if(state.Scope.Length!=32)throw new InvalidDataException("Invalid world scope");return state;});
}
}
