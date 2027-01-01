// Plays a save without anybody at the keyboard and checks that tooltips and planet windows still open.
// Settings come from environment variables (start-copies.ps1 sets them). Without SE_TEST_SAVE it only does SE_TEST_LEAN.
// It refuses to run in the real game: only copies with their own name (make-test-copy.ps1) are allowed.
//   SE_TEST_SAVE     name of the save to load
//   SE_TEST_WALLMIN  real minutes to play          SE_TEST_DAYS  game days to play (0 = no limit)
//   SE_TEST_LEAN=1   lowest graphics quality       SE_TEST_MINRAM  end the run below this many GB of free memory
// Result: lines with "DRIVER" in BepInEx\LogOutput.log, and the saves DRIVER-START and DRIVER-END in the copy's save folder.
using System;using System.Collections;using System.Collections.Generic;using System.Globalization;using System.Linq;using System.Runtime.InteropServices;
using BepInEx;using Manager;using ScriptableObjectScripts;using UnityEngine;
namespace TestDriver{
[BepInPlugin("com.grimacester.solarexpanse.testdriver","Test Driver","1.0.0")]
public class Plugin:BaseUnityPlugin{
 void Awake(){
  if(Application.productName=="Solar Expanse"){Logger.LogWarning("DRIVER off: this is the real game, not a test copy");return;}
  if(Env("SE_TEST_LEAN")=="1")Add<Lean>();
  if(string.IsNullOrEmpty(Env("SE_TEST_SAVE"))){Logger.LogInfo("DRIVER off: no SE_TEST_SAVE, play by hand");return;}
  Application.runInBackground=true;Application.targetFrameRate=-1;QualitySettings.vSyncCount=0;AudioListener.volume=0;
  Add<Run>().L=Logger;}
 static T Add<T>()where T:Component{var g=new GameObject(typeof(T).Name);DontDestroyOnLoad(g);g.hideFlags=HideFlags.HideAndDontSave;return g.AddComponent<T>();}
 public static string Env(string n){return Environment.GetEnvironmentVariable(n);}
 public static double Num(string n){double d;return double.TryParse(Env(n),NumberStyles.Float,CultureInfo.InvariantCulture,out d)?d:0;}
}
// the game sets its own quality level again while loading, so this keeps it down
public class Lean:MonoBehaviour{void Update(){if(QualitySettings.GetQualityLevel()!=0)QualitySettings.SetQualityLevel(0,true);}}
public class Run:MonoBehaviour{
 public BepInEx.Logging.ManualLogSource L;
 void Start(){StartCoroutine(Go());}
 IEnumerator Go(){
  string save=Plugin.Env("SE_TEST_SAVE");double minutes=Plugin.Num("SE_TEST_WALLMIN"),days=Plugin.Num("SE_TEST_DAYS");
  float t0=Time.realtimeSinceStartup;
  while(FindObjectOfType<MenuSceneUI>()==null){if(Time.realtimeSinceStartup-t0>300){L.LogError("DRIVER no main menu after 5 minutes");Application.Quit();yield break;}yield return null;}
  yield return new WaitForSecondsRealtime(5);
  var m=SerializedMonoBehaviourSingleton<LoadSaveManager>.Instance;
  if(!m.Load(save,false)){L.LogError("DRIVER could not load '"+save+"'");Application.Quit();yield break;}
  t0=Time.realtimeSinceStartup;
  while(m==null||m.IsScheduledToLoadAfterMainSceneReload||MonoBehaviourSingleton<TimeController>.InstanceIsNull){
   if(Time.realtimeSinceStartup-t0>600){L.LogError("DRIVER loading did not finish");Application.Quit();yield break;}
   yield return null;m=SerializedMonoBehaviourSingleton<LoadSaveManager>.Instance;}
  yield return new WaitForSecondsRealtime(20);
  var tc=MonoBehaviourSingleton<TimeController>.Instance;var start=tc.CurrentTime;
  L.LogInfo("DRIVER loaded "+save+", "+start.ToString("yyyy-MM-dd")+", graphics "+QualitySettings.names[QualitySettings.GetQualityLevel()]);
  Save("DRIVER-START");Tooltips();Windows();
  Time.maximumDeltaTime=Time.fixedDeltaTime*2;float r0=Time.realtimeSinceStartup,said=r0;double d0=0;
  while((days<=0||(tc.CurrentTime-start).TotalDays<days)&&(minutes<=0||Time.realtimeSinceStartup-r0<minutes*60)&&!LowMemory()){
   // top speed again whenever the game pauses itself for an event
   var e=MonoBehaviourSingleton<GameManager>.Instance.Economic;float want=(int)((float)e.baseTimeScale*e.multiTime6);
   if(tc.CurrentTimeScale!=want)tc.SetTimescale(want,true,false);
   if(Time.realtimeSinceStartup-said>30){double d=(tc.CurrentTime-start).TotalDays;
    L.LogInfo("DRIVER "+tc.CurrentTime.ToString("yyyy-MM-dd")+", "+((d-d0)/(Time.realtimeSinceStartup-said)).ToString("0.0")+" days per second, "+memory);d0=d;said=Time.realtimeSinceStartup;}
   yield return null;}
  tc.SetTimescale(0,true,false);yield return new WaitForSecondsRealtime(2);
  Save("DRIVER-END");Tooltips();Windows();
  L.LogInfo("DRIVER done, "+tc.CurrentTime.ToString("yyyy-MM-dd")+" after "+(int)(Time.realtimeSinceStartup-r0)+" seconds");
  yield return new WaitForSecondsRealtime(3);Application.Quit();
 }
 // every place where the player owns a building
 IEnumerable<Game.ObjectInfoDataScripts.ObjectInfoData> Mine(){
  var p=MonoBehaviourSingleton<GameManager>.Instance.Player;
  foreach(var o in MonoBehaviourSingleton<ObjectInfoManager>.Instance.allObjectInfos.ToList()){if(o==null)continue;
   Game.ObjectInfoDataScripts.ObjectInfoData d=null;try{d=o.GetObjectInfoData(p);}catch{}
   if(d!=null&&d.ListFacility.Count>0)yield return d;}}
 void Tooltips(){int ok=0,bad=0;var p=MonoBehaviourSingleton<GameManager>.Instance.Player;
  foreach(var d in Mine())foreach(var f in d.ListFacility.ToList())
   try{f.facilityDescriptor.GetFacilityStats(p,d.ObjectInfo,f,false);ok++;}
   catch(Exception e){if(bad++<5)L.LogError("DRIVER FAILED: tooltip "+d.ObjectInfo.ObjectName+" "+f.facilityDescriptor.ID+": "+e);}
  L.LogInfo("DRIVER tooltips: "+ok+" ok, "+bad+" failed");}
 void Windows(){int ok=0,bad=0;
  try{var w=SerializedMonoBehaviourSingleton<Game.UI.UIManager>.Instance.GetWindow<Game.UI.Windows.Windows.ObjectInfoWindow>();w.Show();
   foreach(var d in Mine())try{w.SetData((object)d.ObjectInfo);ok++;}catch(Exception e){if(bad++<5)L.LogError("DRIVER FAILED: window "+d.ObjectInfo.ObjectName+": "+e);}
   w.HideImmediately();}catch(Exception e){bad++;L.LogError("DRIVER FAILED: planet window: "+e);}
  L.LogInfo("DRIVER planet windows: "+ok+" ok, "+bad+" failed");}
 void Save(string n){L.LogInfo("DRIVER saved "+n+": "+SerializedMonoBehaviourSingleton<LoadSaveManager>.Instance.SaveToFile(n));}
 // three checks in a row, 10 seconds apart, so a short peak doesn't end the run
 [StructLayout(LayoutKind.Sequential)]struct MemS{public uint len,load;public ulong ram,freeRam,limit,freeLimit,virt,freeVirt,ext;}
 [DllImport("kernel32.dll")]static extern bool GlobalMemoryStatusEx(ref MemS m);
 double minRam=Plugin.Num("SE_TEST_MINRAM");float lastM;int low;string memory="";
 bool LowMemory(){
  if(Time.realtimeSinceStartup-lastM<10)return low>=3;lastM=Time.realtimeSinceStartup;
  var s=new MemS();s.len=(uint)Marshal.SizeOf(typeof(MemS));if(!GlobalMemoryStatusEx(ref s))return false;
  double free=s.freeRam/1073741824.0;memory="free memory "+free.ToString("0.0")+" GB";
  low=minRam>0&&free<minRam?low+1:0;if(low==3)L.LogWarning("DRIVER ends early: "+memory);return low>=3;}
}}
