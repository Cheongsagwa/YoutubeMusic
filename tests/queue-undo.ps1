Push-Location (Split-Path $PSScriptRoot)
try {

Add-Type -TypeDefinition @"
using System;
using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
public static class UndoTest {
public static string Run(string path){
 var app=Assembly.LoadFrom(path);
 var type=app.GetType("OneMusic.Core.PlayerService");
 var track=app.GetType("OneMusic.Core.Track");
 var player=RuntimeHelpers.GetUninitializedObject(type);
 var queue=(IList)Activator.CreateInstance(type.GetProperty("Queue").PropertyType);
 for(int i=0;i<6;i++) queue.Add(Activator.CreateInstance(track,new object[]{""+i,"A","B",null,null,30,null,null}));
 type.GetProperty("Queue").SetValue(player,queue);
 type.GetProperty("VideoMode").SetValue(player,true);
 type.GetProperty("Index").SetValue(player,2);
 type.GetProperty("AutoStart").SetValue(player,4);
 Action undo=null;
 type.GetEvent("QueueUndoAvailable").AddEventHandler(player,(Action<Action>)(a=>undo=a));
 foreach(int idx in new int[]{0,1,3,4,5}){
 var old=queue[idx];
 type.GetMethod("RemoveFromQueue").Invoke(player,new object[]{idx});
 if(queue.Count!=5)throw new Exception("remove");
 undo();undo();
 if(queue.Count!=6 || !Object.ReferenceEquals(old,queue[idx]) || (int)type.GetProperty("Index").GetValue(player)!=2 || (int)type.GetProperty("AutoStart").GetValue(player)!=4)throw new Exception("undo");
 }
 return "PASS queue undo, current index, autoplay boundary, double undo";
}}
"@
[UndoTest]::Run((Resolve-Path tests/obj/after/OneMusic.dll).Path)
} finally { Pop-Location }
