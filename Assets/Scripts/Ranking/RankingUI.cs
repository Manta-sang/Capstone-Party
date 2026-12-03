using System.Collections.Generic;
using TMPro;
using UnityEngine;
using Unity.Netcode;
using UnityEngine.SceneManagement;
using CrosswalkRun;

// 누적 순위를 표시하고 남은 게임으로 이어갑니다. 순회가 끝나면 캐릭터 로비로 돌아갑니다.
public class RankingUI : MonoBehaviour
{
    [Header("순위 텍스트 UI (1등~4등)")]
    public TextMeshProUGUI[] rankTexts;
    public TMP_Text[] scoreValues;
    [Header("이번 판 결과")]
    public TMP_Text[] roundRankTexts;
    public TMP_Text[] roundScoreValues;
    [Header("버튼 UI 연결")]
    public UnityEngine.UI.Button actionButton;
    public TextMeshProUGUI actionButtonText;
    [Header("랭킹 확인 후 이동")]
    [SerializeField] private string returnSceneName = "Character";
    [SerializeField] private string returnButtonLabel = "다음 게임으로 가기";
    [SerializeField] private TMP_Text flowHint;
    [Header("중간정산 배경음악")]
    [SerializeField] private AudioClip intermissionMusic;
    [SerializeField, Range(0f, 1f)] private float musicVolume = .35f;
    private AudioSource musicSource;
    private RankingManager ranking;
    private NetworkManager network;
    private bool sceneReady;
    private bool loading;
    private string travelError;
    private void LateUpdate()
    {
        if (!FinalResult) return;
        if (musicSource != null && musicSource.isPlaying) musicSource.Stop();
        if (sceneReady && !loading && network != null && network.IsServer)
            loading = network.SceneManager.LoadScene("FinalRanking", LoadSceneMode.Single) == SceneEventProgressStatus.Started;
    }
    private bool FinalResult => PartyRoster.Current != null ? PartyRoster.Current.GamesStarted.Value >= PartyGameRotation.Scenes.Length : PartyGameRotation.IsComplete;

    // 모든 참가자의 랭킹 씬 로딩이 끝나기 전에 다음 씬을 요청하지 않습니다.
    private void Awake()
    {
        network = NetworkManager.Singleton;
        if (network != null && network.IsListening)
            network.SceneManager.OnLoadEventCompleted += OnLoadCompleted;
    }

    private void Start()
    {
        if (actionButtonText != null) actionButtonText.text = returnButtonLabel;
        RefreshScores();
        if (!FinalResult && intermissionMusic != null)
        {
            // Scene-owned 2D audio runs locally for each participant and ends on scene unload.
            musicSource = gameObject.AddComponent<AudioSource>();
            musicSource.playOnAwake = false;
            musicSource.spatialBlend = 0;
            musicSource.loop = false;
            musicSource.volume = musicVolume;
            musicSource.clip = intermissionMusic;
            musicSource.Play();
        }
    }

    private void OnLoadCompleted(string scene, LoadSceneMode mode, List<ulong> completed, List<ulong> timedOut)
    {
        if (scene != gameObject.scene.name || network == null || !network.IsServer) return;
        sceneReady = PartyGameRotation.ExcludeUnloadedClients(network, completed);
    }

    // 점수 동기화가 UI Start보다 늦어도 연결하고, 이후 변경은 이벤트로 갱신합니다.
    private void Update()
    {
        var current = RankingManager.Instance;
        if (ranking != current)
        {
            if (ranking != null && ranking.ScoreList != null)
            {
                ranking.ScoreList.OnListChanged -= OnScoreChanged;
                ranking.RoundScoreList.OnListChanged -= OnScoreChanged;
            }
            ranking = current;
            if (ranking != null && ranking.ScoreList != null)
            {
                ranking.ScoreList.OnListChanged += OnScoreChanged;
                ranking.RoundScoreList.OnListChanged += OnScoreChanged;
            }
            RefreshScores();
        }
        if (actionButton != null)
            actionButton.interactable = network != null && network.IsListening && network.IsServer && sceneReady && !loading && !FinalResult;
        if(actionButtonText!=null)actionButtonText.text=FinalResult?"캐릭터 로비로 돌아가기":"다음 게임으로 가기";
        if(flowHint!=null)flowHint.text=FinalResult?"최종 누적 결과입니다. 호스트가 버튼을 누르면 모두 로비로 돌아갑니다.":"호스트가 버튼을 누르면 모두 다음 무작위 게임으로 이동합니다.";
        if (flowHint != null && !string.IsNullOrEmpty(travelError)) flowHint.text = travelError;
    }

    private void OnScoreChanged(NetworkListEvent<PlayerScoreData> change) => RefreshScores();

    // 각 게임의 호스트가 기록한 누적 점수를 내림차순으로 표시합니다. 로비 복귀 시 초기화하지 않습니다.
    private void RefreshScores()
    {
        RefreshBoard(ranking != null ? ranking.ScoreList : null, rankTexts, scoreValues, false);
        RefreshBoard(ranking != null ? ranking.RoundScoreList : null, roundRankTexts, roundScoreValues, true);
    }

    private static void RefreshBoard(NetworkList<PlayerScoreData> list, TMP_Text[] names, TMP_Text[] values, bool round)
    {
        if (names == null) return;
        var scores = new List<PlayerScoreData>();
        string scorePrefix = round ? "+" : "";
        if (list != null)
            foreach (var entry in list) scores.Add(entry);
        scores.Sort((a, b) => { int order = b.Score.CompareTo(a.Score); return order != 0 ? order : a.ClientId.CompareTo(b.ClientId); });
        for (int i = 0; i < names.Length; i++)
        {
            if (names[i] == null) continue;
            int rank = i + 1;
            while (rank > 1 && i < scores.Count && scores[rank - 2].Score == scores[i].Score) rank--;
            names[i].text = i < scores.Count ? $"{rank}위  {scores[i].PlayerName}" : $"{i + 1}위  —";
            if (values != null && i < values.Length && values[i] != null)
                values[i].text = i < scores.Count ? $"{scorePrefix}{scores[i].Score}점" : "—";
        }
    }

    // 중간 결과에서는 다음 게임, 최종 결과에서는 Inspector의 로비 씬으로 이동합니다.
    public void OnActionButtonClicked()
    {
        if(FinalResult)return; // Final results advance automatically after everyone has loaded.
        if (network == null || !network.IsListening || !network.IsServer || !sceneReady || loading) return;
        if(!PartyGameRotation.IsComplete)
        {
            loading=true;travelError=null;if(actionButton!=null)actionButton.interactable=false;
            if(!PartyGameRotation.StartRandom(network,out string error, reason=>{if(this!=null){loading=false;travelError=reason;Debug.LogWarning(reason);}})){loading=false;travelError=error;Debug.LogError("[Ranking 다음 게임] "+error);}
            return;
        }
        if (string.IsNullOrWhiteSpace(returnSceneName) || !Application.CanStreamedLevelBeLoaded(returnSceneName))
        {
            Debug.LogError("[Ranking 이동] Build Settings에서 이동할 씬을 확인해 주세요: " + returnSceneName);
            return;
        }
        loading = true;
        if (actionButton != null) actionButton.interactable = false;
        var status = network.SceneManager.LoadScene(returnSceneName, LoadSceneMode.Single);
        if (status != SceneEventProgressStatus.Started)
        {
            loading = false;
            Debug.LogError("[Ranking 이동] 씬 이동 실패: " + status);
        }
    }

    private void OnDestroy()
    {
        if (ranking != null && ranking.ScoreList != null)
        {
            ranking.ScoreList.OnListChanged -= OnScoreChanged;
            ranking.RoundScoreList.OnListChanged -= OnScoreChanged;
        }
        if (network != null && network.SceneManager != null) network.SceneManager.OnLoadEventCompleted -= OnLoadCompleted;
    }
}
