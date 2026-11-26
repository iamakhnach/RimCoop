using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
namespace RimCoop.Core {
// Opaque transport identity follows an object instance, never its reusable native ID or name.
//
// With a stable key function (the game's own load ID), the key is derived from it, so it is the same
// on every peer and in every process: a command naming the object can be executed by all lockstep
// peers, each finding the object among its own candidates. Without one, keys are random per process
// and only resolve on the peer that issued them. Both kinds are 32 lowercase hex characters, the
// format every state codec validates.
public sealed class ObjectKeys<T> where T:class {
 sealed class Identity:IEqualityComparer<T>{public bool Equals(T x,T y)=>ReferenceEquals(x,y);public int GetHashCode(T value)=>RuntimeHelpers.GetHashCode(value);}
 readonly Dictionary<T,string> keys=new Dictionary<T,string>(new Identity());readonly Dictionary<string,T> objects=new Dictionary<string,T>();
 readonly Func<T,string?>? stable;
 public ObjectKeys(Func<T,string?>? stable=null){this.stable=stable;}
 public bool Deterministic=>stable!=null;

 /// <summary>32 hex characters derived from a stable identity string.</summary>
 public static string Derive(string identity){
  using(var sha=SHA256.Create()){
   var hash=sha.ComputeHash(Encoding.UTF8.GetBytes("rimcoop-key:"+identity));
   var sb=new StringBuilder(32);for(int i=0;i<16;i++)sb.Append(hash[i].ToString("x2"));return sb.ToString();
  }
 }

 string? StableKey(T value){var id=stable?.Invoke(value);return string.IsNullOrEmpty(id)?null:Derive(id!);}

 public string Get(T value){
  if(keys.TryGetValue(value,out string key))return key;
  key=StableKey(value)??Guid.NewGuid().ToString("N");
  keys.Add(value,key);objects[key]=value;return key;
 }
 public T? Resolve(string key)=>key!=null&&objects.TryGetValue(key,out var value)?value:null;

 /// <summary>
 /// Finds the object among the live candidates. Stable keys are matched by recomputing them, so this
 /// works on a peer that never issued the key; random keys only resolve where they were issued.
 /// </summary>
 public T? Resolve(string key,IEnumerable<T> candidates){
  if(string.IsNullOrEmpty(key))return null;
  if(stable!=null)foreach(var c in candidates)if(c!=null&&StableKey(c)==key)return c;
  var found=Resolve(key);if(found==null)return null;
  foreach(var c in candidates)if(ReferenceEquals(c,found))return found;
  return null;
 }
 public void Retain(IEnumerable<T> values){var live=new HashSet<T>(values,new Identity());var removed=new List<T>();foreach(var value in keys.Keys)if(!live.Contains(value))removed.Add(value);foreach(var value in removed){objects.Remove(keys[value]);keys.Remove(value);}}
 public void Clear(){keys.Clear();objects.Clear();}
}
}
