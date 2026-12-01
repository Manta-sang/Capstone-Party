using System.Collections.Generic;
using System.Linq;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;

public sealed class PartyGameBag {
 readonly string[] scenes;readonly HashSet<string> played=new HashSet<string>();readonly List<string> candidates=new List<string>();
 public int Count=>played.Count;
 public PartyGameBag(string[] scenes){this.scenes=(string[])scenes.Clone();}
 public string Pick(System.Func<string,bool> enabled){
  candidates.Clear();foreach(var s in scenes)if(!played.Contains(s)&&enabled(s))candidates.Add(s);
  if(candidates.Count==0){foreach(var s in scenes)if(enabled(s))candidates.Add(s);if(candidates.Count>0)played.Clear();}
  return candidates.Count==0?null:candidates[Random.Range(0,candidates.Count)];
 }
 public void Commit(string scene){if(System.Array.IndexOf(scenes,scene)>=0)played.Add(scene);}
 public void Reset(){played.Clear();}
}
public static class PartyGameRotation {
 public static readonly string[] Scenes={"CrosswalkRun","SawBladeDodge","Qte","TileFlip","BlockFall"};
 public static readonly string[] Labels={"횡단보도 달리기","톱날 피하기","QTE","타일 뒤집기","블록폴"};
 static readonly PartyGameBag bag=new PartyGameBag(Scenes);
 static NetworkManager pendingNetwork;
 static string pending;
 static System.Action<string> failed;
 static readonly HashSet<ulong> excludedClients=new HashSet<ulong>();
 public static int PlayedCount=>bag.Count;
 public static bool IsComplete=>bag.Count>=Scenes.Length;
 public static string ResultScene(string normal="Ranking") => (PartyRoster.Current!=null ? PartyRoster.Current.GamesStarted.Value>=Scenes.Length : IsComplete) ? "FinalRanking" : normal;
 public static bool Loading=>pending!=null;
 [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
 public static void Reset(){ClearPending();bag.Reset();excludedClients.Clear();if(PartyRoster.Current!=null&&PartyRoster.Current.IsSpawned&&PartyRoster.Current.IsServer)PartyRoster.Current.GamesStarted.Value=0;}
 public static void CancelPending(){var callback=failed;ClearPending();callback?.Invoke("씬 이동이 지연되어 취소되었습니다. 다시 시도해 주세요.");}
 static void ClearPending(){if(pendingNetwork!=null&&pendingNetwork.SceneManager!=null)pendingNetwork.SceneManager.OnLoadEventCompleted-=Completed;pendingNetwork=null;pending=null;failed=null;}
 public static bool StartRandom(NetworkManager network,out string error,System.Action<string> onFailure=null){
  error="";
  if(network==null||!network.IsServer||!network.IsListening||Loading){error="호스트의 준비 완료 후 시작할 수 있습니다.";return false;}
  return StartSelected(network,bag.Pick(Application.CanStreamedLevelBeLoaded),out error,onFailure);
 }
 public static bool StartSelected(NetworkManager network,string selected,out string error,System.Action<string> onFailure=null){
 error="";if(network==null||!network.IsServer||Loading){error="호스트만 이동할 수 있습니다.";return false;}
 if(System.Array.IndexOf(Scenes,selected)<0||!Application.CanStreamedLevelBeLoaded(selected)||PartyRoster.Current==null){error="게임 안내와 참가자 정보를 확인해 주세요.";return false;}
 pending=selected;failed=onFailure;
  if(pending==null){error="등록된 미니게임이 없습니다.";return false;}
  pendingNetwork=network;network.SceneManager.OnLoadEventCompleted+=Completed;
  if(PartyRoster.Current!=null){PartyRoster.Current.BriefingGame.Value=System.Array.IndexOf(Scenes,pending);PartyRoster.Current.CoverTravelClientRpc();}
  PartyTicketTravel.LoadAfterCover(network,"GameBriefing",started=>{if(!started)CancelPending();});return true;
 }
 static void Completed(string scene,LoadSceneMode mode,List<ulong> completed,List<ulong> timedOut){
  if(scene!=pending)return;
  if(!ExcludeUnloadedClients(pendingNetwork,completed)){CancelPending();return;}
  if(CrosswalkRun.RankingManager.Instance!=null)CrosswalkRun.RankingManager.Instance.BeginRound();
  bag.Commit(scene);if(PartyRoster.Current!=null&&PartyRoster.Current.IsSpawned)PartyRoster.Current.GamesStarted.Value=bag.Count;
  ClearPending();
 }
 public static bool ExcludeUnloadedClients(NetworkManager network,List<ulong> completed){
  if(network==null||!network.IsServer||!completed.Contains(NetworkManager.ServerClientId))return false;
  foreach(var id in network.ConnectedClientsIds.ToArray())if(!completed.Contains(id)&&id!=NetworkManager.ServerClientId){
   if(excludedClients.Add(id))network.DisconnectClient(id,"씬 로딩 시간이 초과되었습니다. 대기실에서 다시 참가해 주세요.");
  }
  return true;
 }
 public static ulong[] ParticipantsFor(NetworkManager network)=>network.ConnectedClientsIds.Where(id=>!excludedClients.Contains(id)).OrderBy(id=>id).ToArray();
}
