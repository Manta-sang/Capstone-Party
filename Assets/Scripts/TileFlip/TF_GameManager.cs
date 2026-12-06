using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;
using Random = UnityEngine.Random;

/// <summary>
/// 타일 뒤집기 미니게임의 입장, 진행, 시간 관리, 승패 판정. 제한 시간 안에 타일을 가장 많이 차지한 플레이어가 승리한다.
/// 
/// SD_GameManager의 구조를 그대로 따른다.
///  1) 로비에서 Host가 이 씬을 네트워크로 불러온다 (SceneLoader)
///  2) 모두 씬 로딩을 마치면 Host가 캐릭터를 생성한다 (공유 캐릭터 프리팹, 접속 ID로 배정, 시작 위치는 섞어서 한 곳씩)
///  3) 각자 모든 캐릭터가 도착한 걸 확인하면 준비 응답을 보낸다
///  4) 모두 준비되면 서버 시간 기준 공통 시각에 같이 시작하고, 종료 시각도 같이 정해진다
/// 칠하기: 각 컴퓨터의 TF_TilePaintTracker가 "내 플레이어"가 새 타일에 들어간 것을 직접 확인해서 보고한다.
///  - 보고한 컴퓨터는 자기 화면의 타일 색을 바로 바꾼다 (예측 표시. 내 경로가 지연 없이 보이게 한다)
///  - 서버가 보고를 받아 확정하고, 바뀌었으면 ClientRpc로 모든 참가자에게 알린다 (서버 결과가 최종이다)
///  - 점수와 승패는 서버 기준이다
/// 다시 시작은 씬을 네트워크로 다시 불러온다.
/// 
/// 플레이어 번호(자리, 0~3)는 접속 ID 오름차순 순서이고, 타일 색은 그 캐릭터 프리팹 번호와 같은 번호의 색을 쓴다.
/// (캐릭터 프리팹은 접속 ID % 개수로 배정된다. 점수는 자리별로 따로 센다)
/// 
/// 씬에 이 오브젝트를 하나 두고 NetworkObject를 같이 붙인다 (씬에 배치된 NetworkObject).
/// NetworkManager의 Player Prefab은 비워둔다 (캐릭터는 이 매니저가 생성한다).
/// 캐릭터 프리팹에는 NetworkObject가 필요하다. TF_TileGridManager와 TF_TilePaintTracker는 일반 컴포넌트이고 씬에서 자동으로 찾는다.
/// </summary>
[DisallowMultipleComponent]
public class TF_GameManager : NetworkBehaviour
{
    public enum MatchState { Waiting, Countdown, Running, Ended }

    public static TF_GameManager Instance { get; private set; }

    private const int NoResult = -1; // 아직 승패가 정해지지 않음 (승자 없음으로 끝난 경우는 0)
    private const int MaxPlayers = TF_TileGridManager.MaxPlayers;

    [Header("참조 (비워 두면 씬에서 자동으로 찾는다)")]
    [SerializeField] private TF_TileGridManager grid;
    [SerializeField] private TF_TilePaintTracker tracker;
    [Tooltip("내 플레이어를 따라다니는 카메라. 없어도 동작한다")]
    [SerializeField] private TF_CameraFollow cameraFollow;

    [Header("플레이어 생성")]
    [Tooltip("캐릭터 프리팹 (NetworkObject 필요). 접속 ID % 개수로 배정된다. TF_TileGridManager의 playerMaterials와 같은 번호끼리 짝이다 (캐릭터 k번 = 타일 색 k번)")]
    [SerializeField] private GameObject[] characterPrefabs;
    [Tooltip("시작 위치들 (접속한 인원 수 이상). 이 중 서로 다른 곳이 랜덤으로 하나씩 배정된다. 회전 방향이 처음 바라보는 방향이 된다")]
    [SerializeField] private Transform[] spawnPoints;

    [Header("진행")]
    [Tooltip("게임 시간(초). 시작된 뒤 이 시간이 지나면 종료되고 승자가 정해진다")]
    [SerializeField] private float gameDuration = 60f;
    [Tooltip("종료 시각이 지난 뒤에도 이 시간(초)만큼은 서버가 칠하기 보고를 받아 준다. 종료 직전에 칠한 타일의 보고가 네트워크 지연으로 늦게 도착해도 반영되게 한다. 이 시간이 지나면 종료가 확정된다 (보통 참가자의 핑보다 조금 크게)")]
    [SerializeField, Min(0f)] private float paintEndGrace = 0.3f;
    [Tooltip("서버가 보는 다른 참가자의 위치는 네트워크 지연만큼 늦다. 칠하기 보고가 먼저 도착해서 아직 타일에 닿지 않은 것으로 보일 때, 이 시간(초) 동안 기다리며 다시 확인한다. 이 안에 닿으면 확정하고, 끝까지 안 닿으면 거부한다. 0이면 기다리지 않고 바로 거부한다")]
    [SerializeField, Min(0f)] private float paintValidationWait = 0.5f;
    [Tooltip("켜면 서버가 칠하기를 확정/대기/거부한 기록과 거부 이유를 Console에 남긴다 (원인 찾기용. 평소에는 끈다. 호스트의 Console에 나온다)")]
    [SerializeField] private bool debugPaintLog = false;
    [Tooltip("이 시간(초) 안에 모두 준비되지 않으면 입장 실패로 처리")]
    [SerializeField] private float readyTimeout = 30f;
    [Tooltip("이 씬에서 NetworkManager를 직접 시작해 테스트할 때만 켠다 (씬 전환 이벤트가 없어서 시작 신호를 직접 준다)")]
    [SerializeField] private bool beginWithoutSceneEvent = false;
    [Tooltip("시작 전(카운트다운) 동안 플레이어 조작(이동/밀치기)을 잠근다")]
    [SerializeField] private bool lockControlsBeforeStart = true;
    [Tooltip("게임이 끝나면 플레이어 조작을 잠그고, 내 캐릭터를 멈춘다 (이동/달리기 애니메이션도 멈춘다)")]
    [SerializeField] private bool lockControlsAtEnd = true;
    [Tooltip("게임이 끝나면 내 캐릭터가 카메라 쪽(화면 정면)을 바라보게 한다. Y축으로만 회전한다. 조작 잠금이 켜져 있을 때만 동작한다")]
    [SerializeField] private bool faceCameraAtEnd = true;
    [Tooltip("카메라 쪽으로 돌아서는 데 걸리는 시간(초)")]
    [SerializeField] private float faceCameraDuration = 0.4f;

    // 모든 참가자에게 공유되는 상태 (값을 바꾸는 건 Host만)
    private readonly NetworkVariable<int> expectedPlayersNet = new NetworkVariable<int>(0);
    private readonly NetworkVariable<double> startTimeNet = new NetworkVariable<double>(-1d);
    private readonly NetworkVariable<double> endTimeNet = new NetworkVariable<double>(-1d);
    private readonly NetworkVariable<bool> runningNet = new NetworkVariable<bool>(false);
    private readonly NetworkVariable<int> winnersMaskNet = new NetworkVariable<int>(NoResult); // 비트 i가 켜져 있으면 i번 자리가 승자

    private readonly HashSet<ulong> readyClients = new HashSet<ulong>();
    private bool beginRequested;
    private bool entryBegun;
    private bool entryFailed;
    private float entryDeadline;
    private bool localReady;
    private bool roundStarted;
    public bool HasRoundStarted => roundStarted;
    /// <summary>이 컴퓨터의 내 플레이어 자리 번호. 아직 정해지지 않았으면 -1. 소리 등 다른 스크립트가 "내 칠하기"를 가려낼 때 쓴다</summary>
    public int LocalSlot => localSlot;
    /// <summary>이 라운드에 참가한 플레이어 수 (자리 번호는 0부터 이 수 미만). UI가 몇 칸을 보여줄지 정할 때 쓴다</summary>
    public int PlayerCount => Mathf.Min(players.Count, MaxPlayers);
    private bool gameOverRaised;

    [Header("게임 종료 후 이동 (SD_GameManager와 같은 방식)")]
    [Tooltip("게임이 끝난 뒤 Host가 네트워크로 불러올 결과 씬. Build Settings에 등록되어 있어야 한다")]
    [SerializeField] private string resultSceneName = "Ranking";
    [Tooltip("게임이 끝난 뒤 결과 씬으로 이동하기까지 기다리는 시간(초)")]
    [SerializeField, Min(0f)] private float resultDelay = 3f;
    [Tooltip("게임이 끝난 뒤 결과/이동 안내(와 이동 실패 시 재시도 버튼)를 화면에 띄운다")]
    [SerializeField] private bool showResultHUD = true;

    private bool returningToLobby;
    private string returnError;

    // 칠하기 보고를 한 참가자가 몇 번 자리인지 서버가 직접 알아내기 위한 표 (Host에서만 사용)
    private readonly Dictionary<ulong, int> slotOfClient = new Dictionary<ulong, int>();
    private struct PaintPose { public double time; public Bounds bounds; }
    private readonly Dictionary<ulong, Queue<PaintPose>> paintHistory = new Dictionary<ulong, Queue<PaintPose>>();
    private readonly Dictionary<ulong, double> paintWindow = new Dictionary<ulong, double>();
    private readonly Dictionary<ulong, int> paintRequests = new Dictionary<ulong, int>();

    // 검사 결과: Ok면 확정, NotTouching이면 위치가 아직 닿지 않은 것으로 보인다 (지연일 수 있어 잠깐 기다린다)
    private enum PaintCheck { Ok, NoPlayer, NoTile, Disabled, KnockedBack, NotTouching }
    private struct PendingPaint { public ulong id; public int tileIndex; public int slot; public double deadline; }
    private readonly List<PendingPaint> pendingPaints = new List<PendingPaint>();
    private int localSlot = -1; // 이 컴퓨터의 내 플레이어 자리 번호
    private NetworkObject localPlayerObject; // 이 컴퓨터의 내 플레이어

    // 서버가 칠하기 보고를 받아 주는 시간 여유(초). 컴퓨터마다 시작 시각을 느끼는 시점이 조금씩 달라서 둔다
    private const float PaintGrace = 0.3f;

    private static readonly int IsMovingHash = Animator.StringToHash("isMoving");

    // 이 컴퓨터에 도착한 플레이어들 (접속 ID 오름차순 = 자리 순서)
    private readonly List<NetworkObject> players = new List<NetworkObject>();
    private readonly HashSet<ulong> knownPlayerIds = new HashSet<ulong>();
    private readonly List<int> winners = new List<int>();

    /// <summary>카운트다운이 끝나고 진행이 시작될 때 한 번 호출된다 (모든 컴퓨터에서)</summary>
    public event Action GameStarted;
    /// <summary>
    /// 게임이 끝났을 때 한 번 호출된다 (모든 컴퓨터에서). 인자는 승자 자리 번호 목록.
    /// 1명이면 단독 승리, 2명 이상이면 공동 승리(무승부), 비어 있으면 아무도 칠하지 못한 것.
    /// </summary>
    public event Action<IReadOnlyList<int>> GameOver;

    /// <summary>가장 최근 게임의 승자 자리 번호 목록 (진행 중에는 비어 있다)</summary>
    public IReadOnlyList<int> Winners => winners;

    public MatchState State
    {
        get
        {
            if (!IsSpawned) return MatchState.Waiting;
            if (winnersMaskNet.Value != NoResult) return MatchState.Ended;
            if (runningNet.Value) return MatchState.Running;
            if (startTimeNet.Value >= 0) return MatchState.Countdown;
            return MatchState.Waiting;
        }
    }

    public bool IsGameOver => IsSpawned && winnersMaskNet.Value != NoResult;

    /// <summary>카운트다운이 끝나기까지 남은 시간(초)</summary>
    public float CountdownRemaining
    {
        get
        {
            if (!IsSpawned || roundStarted || startTimeNet.Value < 0) return 0f;
            return Mathf.Max(0f, (float)(startTimeNet.Value - NetworkManager.ServerTime.Time));
        }
    }

    /// <summary>게임이 끝나기까지 남은 시간(초). 진행 전에는 전체 게임 시간, 종료 후에는 0</summary>
    public float RemainingTime
    {
        get
        {
            switch (State)
            {
                case MatchState.Running: return Mathf.Max(0f, (float)(endTimeNet.Value - NetworkManager.ServerTime.Time));
                case MatchState.Ended: return 0f;
                default: return gameDuration;
            }
        }
    }

    private void Awake()
    {
        Instance = this;

        if (grid == null) grid = FindObjectOfType<TF_TileGridManager>();
        if (tracker == null) tracker = FindObjectOfType<TF_TilePaintTracker>();
        if (cameraFollow == null) cameraFollow = FindObjectOfType<TF_CameraFollow>(); // 선택 사항

        if (grid == null) Debug.LogError("[TF_GameManager] 씬에서 TF_TileGridManager를 찾지 못했습니다.");
        if (tracker == null) Debug.LogError("[TF_GameManager] 씬에서 TF_TilePaintTracker를 찾지 못했습니다.");
    }

    public override void OnDestroy()
    {
        if (Instance == this) Instance = null;
        base.OnDestroy();
    }

    public override void OnNetworkSpawn()
    {
        winnersMaskNet.OnValueChanged += OnWinnersChanged;

        if (IsServer)
        {
            if (NetworkManager.SceneManager != null) NetworkManager.SceneManager.OnLoadEventCompleted += OnSceneLoadCompleted;
            if (beginWithoutSceneEvent) beginRequested = true;
        }
    }

    public override void OnNetworkDespawn()
    {
        winnersMaskNet.OnValueChanged -= OnWinnersChanged;

        if (IsServer && NetworkManager != null && NetworkManager.SceneManager != null)
            NetworkManager.SceneManager.OnLoadEventCompleted -= OnSceneLoadCompleted;
    }

    // ---------------------------------------------------------------- 입장 (Host)

    // 모든 참가자의 씬 로딩이 끝나면 Host가 캐릭터를 생성한다
    private void OnSceneLoadCompleted(string sceneName, LoadSceneMode mode,
                                      List<ulong> completed, List<ulong> timedOut)
    {
        if (!IsServer || sceneName != gameObject.scene.name || entryBegun) return;

        if (!PartyGameRotation.ExcludeUnloadedClients(NetworkManager, completed))
        {
            entryBegun = true;
            Fail("참가자의 씬 로딩이 시간 초과되었습니다. 방에서 다시 시작해 주세요.");
            return;
        }

        beginRequested = true; // 다음 Update에서 시작 (씬 초기화가 끝난 뒤 생성)
    }

    private void BeginEntry()
    {
        if (entryBegun) return;
        entryBegun = true;

        ulong[] clients = PartyGameRotation.ParticipantsFor(NetworkManager);

        if (clients.Length == 0 || clients.Length > MaxPlayers || spawnPoints == null || spawnPoints.Length < clients.Length ||
            characterPrefabs == null || characterPrefabs.Length == 0 ||
            spawnPoints.Any(p => p == null) ||
            characterPrefabs.Any(p => p == null || p.GetComponent<NetworkObject>() == null))
        {
            Fail("캐릭터 프리팹(NetworkObject 필요) 또는 시작 위치(접속 인원 수 이상) 설정을 확인해 주세요.");
            return;
        }

        // 기존 PlayerObject를 덮어쓰지 않는다. NetworkManager의 Player Prefab이 비어 있어야 한다
        if (clients.Any(id => NetworkManager.SpawnManager.GetPlayerNetworkObject(id) != null))
        {
            Fail("이전 PlayerObject가 남아 있습니다. NetworkManager의 Player Prefab이 비어 있는지 확인해 주세요.");
            return;
        }

        if (grid != null && grid.ColorCount < characterPrefabs.Length)
        {
            Debug.LogWarning($"[TF 입장] playerMaterials({grid.ColorCount}개)가 characterPrefabs({characterPrefabs.Length}개)보다 적습니다. " +
                             "모자란 번호의 캐릭터는 타일 색이 흰색으로 보입니다.");
        }

        // 시작 위치 번호를 섞어서 앞에서부터 한 명에 하나씩 배정한다 (같은 위치에 겹치지 않는다)
        List<int> order = new List<int>();
        for (int i = 0; i < spawnPoints.Length; i++) order.Add(i);
        Shuffle(order);

        for (int slot = 0; slot < clients.Length; slot++)
        {
            ulong id = clients[slot];
            int character = (int)(id % (ulong)characterPrefabs.Length);
            Transform point = spawnPoints[order[slot]];

            GameObject instance = Instantiate(characterPrefabs[character], point.position, point.rotation);
            NetworkObject spawned = instance.GetComponent<NetworkObject>();
            spawned.SpawnAsPlayerObject(id, true);
            PlacePlayerClientRpc(spawned.NetworkObjectId, point.position, point.rotation,
                                 new ClientRpcParams { Send = new ClientRpcSendParams { TargetClientIds = new[] { id } } });

            slotOfClient[id] = slot; // 칠하기 보고를 받으면 보낸 사람의 자리를 이 표로 알아낸다

            Debug.Log($"[TF 입장] 참가자 {id}, 자리 {slot}, 캐릭터 {character}, 시작 위치 {order[slot]} 생성 완료");
        }

        expectedPlayersNet.Value = clients.Length;
        entryDeadline = Time.realtimeSinceStartup + readyTimeout;
    }

    // 소유자의 컴퓨터에서 캐릭터를 시작 위치에 직접 놓는다.
    // 위치를 소유자가 정하는 방식(ClientNetworkTransform)에서는 서버가 정해 준 시작 위치가 소유자의 캐릭터에 적용되지 않고
    // 월드 원점에서 시작하는 경우가 있어서, 스폰 직후 소유자에게 위치를 한 번 더 알려 준다. (소유자가 놓으면 다른 참가자에게도 그 위치가 전달된다)
    [ClientRpc]
    private void PlacePlayerClientRpc(ulong objectId, Vector3 position, Quaternion rotation, ClientRpcParams rpcParams = default)
    {
        if (!NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(objectId, out NetworkObject player)) return;
        if (!player.IsOwner) return;

        Rigidbody body = player.GetComponent<Rigidbody>();
        if (body != null && !body.isKinematic)
        {
            body.velocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
        }

        player.transform.SetPositionAndRotation(position, rotation);
        if (body != null)
        {
            body.position = position;
            body.rotation = rotation;
        }
        Physics.SyncTransforms();
    }

    private void Fail(string reason)
    {
        entryFailed = true;
        Debug.LogError("[TF 입장] " + reason);
    }

    // Fisher-Yates 섞기
    private static void Shuffle(List<int> list)
    {
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = Random.Range(0, i + 1);
            int temp = list[i];
            list[i] = list[j];
            list[j] = temp;
        }
    }

    // ---------------------------------------------------------------- 매 프레임

    private void Update()
    {
        if (!IsSpawned) return;

        // 모든 플레이어가 도착하기 전까지, 이 컴퓨터에 도착한 플레이어를 파악한다
        if (!localReady) RefreshPlayers();

        if (IsServer)
        {
            RecordPaintPositions();
            ProcessPendingPaints();
            if (beginRequested && !entryBegun)
            {
                beginRequested = false;
                BeginEntry();
            }
            ServerTick();
        }

        ClientTick();
    }

    // 생성된 모든 PlayerObject를 접속 ID 오름차순(= 자리 순서)으로 모은다 (모든 컴퓨터에서, 프리팹은 수정하지 않는다)
    private void RefreshPlayers()
    {
        players.Clear();
        foreach (NetworkObject spawned in NetworkManager.SpawnManager.SpawnedObjects.Values)
        {
            if (spawned.IsPlayerObject) players.Add(spawned);
        }
        players.Sort((a, b) => a.OwnerClientId.CompareTo(b.OwnerClientId));

        // 새로 도착한 플레이어는 시작 전 대기 동안 조작을 잠근다
        foreach (NetworkObject player in players)
        {
            if (knownPlayerIds.Add(player.OwnerClientId) && !roundStarted && lockControlsBeforeStart)
                SetControls(player, false);
        }
    }

    // 모든 컴퓨터(Host 포함)에서 실행: 준비 확인과 공통 시작
    private void ClientTick()
    {
        NetworkObject localPlayer = NetworkManager.LocalClient != null ? NetworkManager.LocalClient.PlayerObject : null;

        // 모든 캐릭터가 이 컴퓨터에 도착했으면 자리/색을 정리하고 서버에 준비 응답
        if (!localReady && expectedPlayersNet.Value > 0 && localPlayer != null &&
            players.Count >= expectedPlayersNet.Value)
        {
            localReady = true;
            SetupRoster(localPlayer);
            ReadyServerRpc();
        }

        // 서버가 정한 공통 시각이 되면 시작
        if (!roundStarted && localReady && startTimeNet.Value >= 0 && NetworkManager.ServerTime.Time >= startTimeNet.Value)
        {
            StartRoundLocal();
        }

        // 종료 시각이 지나면 내 화면의 칠하기도 멈춘다 (승자가 정해졌다는 알림보다 먼저 멈추기 위해)
        if (roundStarted && tracker != null && tracker.IsPainting && endTimeNet.Value >= 0 &&
            NetworkManager.ServerTime.Time >= endTimeNet.Value)
        {
            tracker.StopPainting();
        }
    }

    // 도착한 플레이어들의 자리 순서대로 타일 색을 정하고, 내 자리를 확인해서 내 플레이어만 트래커에 등록하고,
    // 카메라를 내 플레이어에 연결한다 (모든 컴퓨터가 같은 순서로 계산하므로 같은 결과가 나온다)
    private void SetupRoster(NetworkObject localPlayer)
    {
        if (grid != null)
        {
            for (int slot = 0; slot < players.Count && slot < MaxPlayers; slot++)
            {
                int character = (int)(players[slot].OwnerClientId % (ulong)characterPrefabs.Length);
                grid.SetPlayerColorIndex(slot, character);
            }
        }

        // 칠하기는 각 컴퓨터가 "내 플레이어"만 확인해서 보고한다 (다른 사람 것은 그 사람의 컴퓨터가 보고한다)
        localPlayerObject = localPlayer;
        localSlot = players.IndexOf(localPlayer);
        if (localSlot < 0 || localSlot >= MaxPlayers)
            Debug.LogError("[TF] 내 플레이어의 자리를 찾지 못했습니다.");
        else if (tracker != null)
            tracker.Register(localPlayer.transform, localSlot);

        if (cameraFollow != null) cameraFollow.SetTarget(localPlayer.transform);
    }

    [ServerRpc(RequireOwnership = false)]
    private void ReadyServerRpc(ServerRpcParams rpcParams = default)
    {
        readyClients.Add(rpcParams.Receive.SenderClientId);
    }

    private void StartRoundLocal()
    {
        roundStarted = true;

        SetPlayersControl(true);
        GameStarted?.Invoke();

        // 내 플레이어 확인은 모든 컴퓨터에서 한다
        if (tracker != null) tracker.StartPainting();

        if (IsServer)
        {
            runningNet.Value = true;
            Debug.Log($"[TF] 게임 시작 ({players.Count}명)");
        }
    }

    // Host 전용: 시작/종료 시각 지정, 입장 실패 처리, 종료 판정
    private void ServerTick()
    {
        if (!entryBegun || entryFailed) return;

        if (startTimeNet.Value < 0)
        {
            if (expectedPlayersNet.Value > 0 && readyClients.Count >= expectedPlayersNet.Value)
            {
                double start = NetworkManager.ServerTime.Time + GameStartPresentation.ScheduledStartDelay;
                startTimeNet.Value = start;
                endTimeNet.Value = start + gameDuration;
            }
            else if (Time.realtimeSinceStartup > entryDeadline)
            {
                Fail("플레이어 준비 확인 시간이 초과되었습니다. 연결 상태를 확인해 주세요.");
            }
            return;
        }

        if (!runningNet.Value || IsGameOver) return;

        // 종료 시각 + 유예 시간이 지나야 확정한다 (종료 직전에 칠한 타일의 보고가 늦게 도착해도 반영되게)
        if (NetworkManager.ServerTime.Time >= endTimeNet.Value + paintEndGrace) EndGame();
    }

    // ---------------------------------------------------------------- 칠하기

    /// <summary>
    /// 트래커가 "내 플레이어가 새 타일에 들어왔다"고 보고한다. (모든 컴퓨터에서 호출된다. playerIndex는 내 자리 번호)
    ///  - Host: 바로 확정하고 다른 참가자에게 알린다
    ///  - 그 밖의 참가자: 내 화면의 색을 먼저 바꾸고(예측 표시), 서버에 보고한다. 서버가 확정한 결과가 최종이다
    /// </summary>
    public void ReportPaint(int tileIndex, int playerIndex)
    {
        if (!IsSpawned || !roundStarted || IsGameOver || grid == null) return;

        if (IsServer)
        {
            if (slotOfClient.TryGetValue(NetworkManager.LocalClientId, out int localSlot)) ValidatePaint(NetworkManager.LocalClientId, tileIndex, localSlot);
        }
        else
        {
            grid.SetTileOwner(tileIndex, playerIndex); // 예측 표시: 내 화면에서는 바로 칠해진다
            PaintServerRpc(tileIndex);                  // 이미 내 색으로 보이는 타일이어도 서버의 상태는 다를 수 있어서 항상 보고한다
        }
    }

    // 서버가 칠하기 보고를 받는다. 보낸 사람의 자리는 요청 값이 아니라 서버가 아는 표로 알아낸다
    [ServerRpc(RequireOwnership = false)]
    private void PaintServerRpc(int tileIndex, ServerRpcParams rpcParams = default)
    {
        if (!slotOfClient.TryGetValue(rpcParams.Receive.SenderClientId, out int slot)) return;

        ValidatePaint(rpcParams.Receive.SenderClientId, tileIndex, slot);
    }

    private void RecordPaintPositions()
    {
        foreach (ulong id in slotOfClient.Keys)
        {
            var player = NetworkManager.SpawnManager.GetPlayerNetworkObject(id);
            if (player == null) continue;
            var body = player.GetComponent<Collider>();
            if (body == null || !body.enabled) continue;
            if (!paintHistory.TryGetValue(id, out var history)) { history = new Queue<PaintPose>(); paintHistory.Add(id, history); }
            double now = NetworkManager.ServerTime.Time;
            while (history.Count > 0 && (now - history.Peek().time > .5 || history.Count >= 32)) history.Dequeue();
            history.Enqueue(new PaintPose { time = now, bounds = body.bounds });
        }
    }

    // 서버가 칠하기 보고를 검사한다. 보고한 참가자의 몸이 서버가 보는 위치에서 그 타일에 닿아 있어야 확정한다.
    // 다만 서버가 보는 다른 참가자의 위치는 네트워크 지연만큼 늦어서, 보고가 위치보다 먼저 도착할 수 있다.
    // 그래서 위치 때문에 통과하지 못한 보고는 바로 거부하지 않고 paintValidationWait 동안 다시 확인한다.
    private void ValidatePaint(ulong id, int tileIndex, int slot)
    {
        if (!IsSpawned || !IsServer || grid == null) return;
        double now = NetworkManager.ServerTime.Time;
        if (!paintWindow.TryGetValue(id, out double window) || now - window >= .25)
        { paintWindow[id] = now; paintRequests[id] = 0; }
        paintRequests[id]++;
        if (paintRequests[id] > 16)
        {
            PaintLog($"서버 무시(보고가 너무 많음): 보낸 사람 {id}, 타일 {tileIndex}");
            return;
        }

        PaintCheck check = CheckPaint(id, tileIndex, now);
        if (check == PaintCheck.Ok)
        {
            PaintLog($"서버 확정: 보낸 사람 {id}, 타일 {tileIndex}, 자리 {slot}");
            ServerApplyPaint(tileIndex, slot);
            return;
        }

        if (check == PaintCheck.NotTouching && paintValidationWait > 0f)
        {
            pendingPaints.Add(new PendingPaint { id = id, tileIndex = tileIndex, slot = slot, deadline = now + paintValidationWait });
            PaintLog($"서버 대기(아직 타일에 닿지 않은 것으로 보임): 보낸 사람 {id}, 타일 {tileIndex}");
            return;
        }

        RejectPaint(id, tileIndex, check);
    }

    // 대기 중인 보고를 매 프레임 다시 확인한다. 닿으면 확정하고, 시간이 다 되거나 다른 이유로 안 되면 거부한다 (들어온 순서대로 처리)
    private void ProcessPendingPaints()
    {
        if (pendingPaints.Count == 0) return;

        double now = NetworkManager.ServerTime.Time;
        int i = 0;
        while (i < pendingPaints.Count)
        {
            PendingPaint pending = pendingPaints[i];
            PaintCheck check = CheckPaint(pending.id, pending.tileIndex, now);

            if (check == PaintCheck.Ok)
            {
                pendingPaints.RemoveAt(i);
                PaintLog($"서버 확정(기다린 뒤 닿음): 보낸 사람 {pending.id}, 타일 {pending.tileIndex}, 자리 {pending.slot}");
                ServerApplyPaint(pending.tileIndex, pending.slot);
            }
            else if (check != PaintCheck.NotTouching || now >= pending.deadline)
            {
                pendingPaints.RemoveAt(i);
                RejectPaint(pending.id, pending.tileIndex, check);
            }
            else
            {
                i++;
            }
        }
    }

    // 지금 서버가 보는 상태에서 이 참가자가 이 타일을 칠할 수 있는지 검사한다
    private PaintCheck CheckPaint(ulong id, int tileIndex, double now)
    {
        var player = NetworkManager.SpawnManager.GetPlayerNetworkObject(id);
        if (player == null) return PaintCheck.NoPlayer;
        if (!grid.TryGetTileBounds(tileIndex, out Bounds tileBounds)) return PaintCheck.NoTile;

        var movement = player.GetComponent<PlayerMovement>();
        var interaction = player.GetComponent<PlayerInteraction>();
        if (movement == null || !movement.enabled || interaction == null) return PaintCheck.Disabled;
        if (interaction.ServerKnockedBack) return PaintCheck.KnockedBack;

        // 작은 접촉 오차와, 서버가 관찰한 최근 0.5초의 위치로 늦게 도착한 보고를 허용한다
        tileBounds.Expand(new Vector3(.12f, .20f, .12f));
        var body = player.GetComponent<Collider>();
        if (body != null && body.enabled && tileBounds.Intersects(body.bounds)) return PaintCheck.Ok;
        if (paintHistory.TryGetValue(id, out var history))
        {
            foreach (var pose in history)
                if (now - pose.time <= .5 && tileBounds.Intersects(pose.bounds)) return PaintCheck.Ok;
        }
        return PaintCheck.NotTouching;
    }

    // 거부한다: 보낸 참가자에게 서버가 아는 타일 주인을 알려서, 예측으로 칠했던 색을 되돌린다 (호스트 자신의 보고는 되돌릴 것이 없다)
    private void RejectPaint(ulong id, int tileIndex, PaintCheck reason)
    {
        PaintLog($"서버 거부({reason}): 보낸 사람 {id}, 타일 {tileIndex}");
        if (id != NetworkManager.ServerClientId)
            RejectPaintClientRpc(tileIndex, grid.GetTileOwner(tileIndex), new ClientRpcParams { Send = new ClientRpcSendParams { TargetClientIds = new[] { id } } });
    }

    private void PaintLog(string message)
    {
        if (debugPaintLog) Debug.Log($"[TF 칠하기] {message}");
    }

    [ClientRpc]
    private void RejectPaintClientRpc(int tileIndex, int owner, ClientRpcParams rpc = default)
    {
        if (grid != null) grid.SetTileOwner(tileIndex, owner);
    }

    // Host 전용: 서버가 칠하기를 확정한다. 실제로 바뀌었으면 모든 참가자에게 알린다.
    // 보고가 도착한 순서대로 처리하므로 같은 타일은 나중에 보고된 쪽이 최종 주인이다.
    // (SD_GameManager.ReportHit이 ApplyDeath + KillClientRpc를 하는 것과 같다)
    private void ServerApplyPaint(int tileIndex, int slot)
    {
        if (!IsServer || grid == null) return;
        if (!entryBegun || startTimeNet.Value < 0 || IsGameOver) return;
        if (NetworkManager.ServerTime.Time < startTimeNet.Value - PaintGrace) return; // 시작 전 보고는 무시
        if (NetworkManager.ServerTime.Time > endTimeNet.Value + paintEndGrace) return; // 종료 유예 시간이 지난 보고는 무시

        if (grid.SetTileOwner(tileIndex, slot))
            PaintClientRpc(tileIndex, slot);
    }

    // 서버가 확정한 결과를 받는다. 예측 표시와 다르면 서버 결과로 바로잡힌다
    [ClientRpc]
    private void PaintClientRpc(int tileIndex, int playerIndex)
    {
        if (IsServer) return; // Host는 이미 처리했다

        if (grid != null) grid.SetTileOwner(tileIndex, playerIndex);
    }

    // ---------------------------------------------------------------- 승패, 다시 시작

    // Host 전용: 가장 많은 타일을 차지한 자리가 승자. 동점이면 모두 승자(공동 승리). 아무도 못 칠했으면 승자 없음
    private void EndGame()
    {
        runningNet.Value = false;
        if (tracker != null) tracker.StopPainting();

        int max = 0;
        for (int p = 0; p < MaxPlayers; p++)
            max = Mathf.Max(max, grid.GetScore(p));

        int mask = 0;
        if (max > 0)
        {
            for (int p = 0; p < MaxPlayers; p++)
            {
                if (grid.GetScore(p) == max) mask |= 1 << p;
            }
        }

        string scoreText = "";
        for (int p = 0; p < MaxPlayers; p++)
            scoreText += $"P{p + 1}={grid.GetScore(p)} ";

        Debug.Log($"[TF] 게임 종료. 점수: {scoreText}/ 승자 마스크: {mask}");

        AwardRankingScores(max);
        winnersMaskNet.Value = mask;
        BeginLobbyReturn();
    }

    // 모든 컴퓨터에서 호출된다
    private void OnWinnersChanged(int previous, int current)
    {
        if (current == NoResult || gameOverRaised) return;
        gameOverRaised = true;

        winners.Clear();
        for (int p = 0; p < MaxPlayers; p++)
        {
            if ((current & (1 << p)) != 0) winners.Add(p);
        }

        if (tracker != null) tracker.StopPainting();

        if (lockControlsAtEnd)
        {
            SetPlayersControl(false);
            StartCoroutine(EndPoseRoutine());
        }

        GameOver?.Invoke(winners);
    }

    /// <summary>다시 시작한다 (Host만). 같은 씬을 네트워크로 다시 불러와서 모두를 새로 생성한다</summary>
    [ContextMenu("Restart Game")]
    public void RestartGame()
    {
        if (!IsSpawned || !IsServer || IsGameOver || returningToLobby) return;
        NetworkManager.SceneManager.LoadScene(gameObject.scene.name, LoadSceneMode.Single);
    }

    // ---------------------------------------------------------------- 종료 후 처리 (점수 기록, 결과 씬 이동)

    // Host 전용: 타일 수 순위로 랭킹 점수를 기록한다. 횡단보도·SD와 같은 6/4/2/1점 규칙이고, 동점은 같은 순위(같은 점수)로 본다.
    // 아무도 칠하지 못했으면(max가 0) 기록하지 않는다. 매니저가 없더라도 기존 종료·이동 처리는 유지한다.
    private void AwardRankingScores(int max)
    {
        if (!IsServer || max <= 0 || grid == null) return;

        var ranking = CrosswalkRun.RankingManager.Instance;
        if (ranking == null || !ranking.IsSpawned)
        {
            Debug.LogError("[TF 점수] RankingManager가 네트워크에 생성되지 않아 점수를 기록하지 못했습니다.");
            return;
        }

        foreach (KeyValuePair<ulong, int> participant in slotOfClient)
        {
            int score = grid.GetScore(participant.Value);
            int rank = 1 + slotOfClient.Values.Count(otherSlot => grid.GetScore(otherSlot) > score);
            ranking.AddScore(participant.Key, $"Player {participant.Key}", PartyScoreRules.ForRank(rank));
        }
    }

    // 최초 이동과 실패 후 재시도 모두 호스트만 실행한다.
    private void BeginLobbyReturn()
    {
        if (!IsSpawned || !IsServer || !IsGameOver || returningToLobby) return;
        returningToLobby = true;
        returnError = null;
        StartCoroutine(ReturnToLobby());
    }

    private IEnumerator ReturnToLobby()
    {
        // 타임스케일과 무관하게 Inspector에 지정한 시간만큼 종료 연출을 보여 준 뒤 방 연결을 유지하며 이동한다.
        yield return new WaitForSecondsRealtime(resultDelay);
        if (!IsSpawned || NetworkManager == null || !NetworkManager.IsListening || !IsServer)
        {
            returningToLobby = false;
            yield break;
        }
        var sceneManager = NetworkManager.SceneManager;
        if (sceneManager == null)
        {
            returnError = "네트워크 씬 관리자가 없습니다.";
        }
        else if (string.IsNullOrWhiteSpace(resultSceneName) || !Application.CanStreamedLevelBeLoaded(resultSceneName))
        {
            returnError = "Build Settings에서 결과 씬을 확인해 주세요: " + resultSceneName;
        }
        else
        {
            var status = sceneManager.LoadScene(PartyGameRotation.ResultScene(resultSceneName), LoadSceneMode.Single);
            if (status == SceneEventProgressStatus.Started) yield break;
            returnError = resultSceneName + " 이동 실패: " + status;
        }
        returningToLobby = false;
        Debug.LogError("[TF 복귀] " + returnError);
    }

    // 게임이 끝난 뒤에만 보이는 작은 안내창. 이동 요청이 실패하면 자동 반복 대신 호스트가 명시적으로 다시 시도한다.
    private void OnGUI()
    {
        if (!showResultHUD || !IsGameOver) return;

        GUILayout.BeginArea(new Rect(Screen.width - 260f, 10f, 250f, 160f), GUI.skin.box);
        GUILayout.Label("[ 타일 뒤집기 ]");

        if (winners.Count == 0)
        {
            GUILayout.Label("게임 종료: 승자 없음");
        }
        else
        {
            string names = string.Join(", ", winners.Select(slot => "P" + (slot + 1)));
            GUILayout.Label(winners.Count == 1 ? $"승리: {names}" : $"공동 승리: {names}");
        }

        GUILayout.Label(resultSceneName + " 씬으로 이동합니다...");
        if (IsServer && !returningToLobby && !string.IsNullOrEmpty(returnError))
        {
            GUILayout.Label(returnError);
            if (GUILayout.Button("결과 화면 이동 재시도")) BeginLobbyReturn();
        }

        GUILayout.EndArea();
    }

    // ---------------------------------------------------------------- 종료 연출

    // 게임이 끝나면 내 캐릭터를 멈추고, 카메라 쪽(화면 정면)을 바라보게 한다. (Y축 회전만)
    // 캐릭터의 위치와 회전은 그 캐릭터의 주인 컴퓨터만 정하고, 다른 컴퓨터에는 위치 동기화로 보인다.
    // (SD_PlayerDeath가 날아가는 연출을 주인 컴퓨터에서만 움직이는 것과 같은 방식. 그래서 내 플레이어만 처리한다)
    private IEnumerator EndPoseRoutine()
    {
        NetworkObject player = localPlayerObject;
        if (player == null) yield break;
        RoundEndFacing.Face(player);

        Rigidbody rb = player.GetComponent<Rigidbody>();

        // 달리기 애니메이션 정지 (PlayerMovement가 쓰는 isMoving)
        Animator anim = player.GetComponentInChildren<Animator>();
        if (anim != null) anim.SetBool(IsMovingHash, false);

        Quaternion startRotation = player.transform.rotation;
        Quaternion targetRotation = startRotation;
        bool canFace = faceCameraAtEnd && TryGetFacingRotation(out targetRotation);

        float duration = Mathf.Max(0.01f, faceCameraDuration);
        float elapsed = 0f;

        while (elapsed < duration)
        {
            if (player == null) yield break;

            elapsed += Time.deltaTime;

            // 돌아서는 동안 남은 이동 속도(관성, 늦게 도착한 밀치기)를 계속 지워서 미끄러지지 않게 한다
            if (rb != null)
            {
                rb.velocity = new Vector3(0f, rb.velocity.y, 0f);
                rb.angularVelocity = Vector3.zero;
            }

            if (canFace)
                player.transform.rotation = Quaternion.Slerp(startRotation, targetRotation, Mathf.Clamp01(elapsed / duration));

            yield return null;
        }
    }

    // 카메라 쪽을 바라보는 회전값 (Y축으로만 회전). 카메라가 바라보는 방향의 반대(화면 정면)를 향한다
    private bool TryGetFacingRotation(out Quaternion rotation)
    {
        Transform cam = cameraFollow != null ? cameraFollow.transform : (Camera.main != null ? Camera.main.transform : null);
        rotation = Quaternion.identity;
        if (cam == null) return false;

        Vector3 facing = -cam.forward;
        facing.y = 0f;

        // 카메라가 거의 수직으로 내려다보면 화면 아래쪽을 정면으로 본다
        if (facing.sqrMagnitude < 0.0001f)
        {
            facing = -cam.up;
            facing.y = 0f;
        }
        if (facing.sqrMagnitude < 0.0001f) return false;

        rotation = Quaternion.LookRotation(facing.normalized, Vector3.up);
        return true;
    }

    // ---------------------------------------------------------------- 조작 잠금

    // 이 컴퓨터에 도착한 모든 플레이어의 이동/밀치기 조작을 켜고 끈다 (SD_PlayerDeath.SetControlsEnabled와 같은 방식)
    private void SetPlayersControl(bool controlsEnabled)
    {
        foreach (NetworkObject player in players)
            SetControls(player, controlsEnabled);
    }

    private static void SetControls(NetworkObject player, bool controlsEnabled)
    {
        if (player == null) return;

        PlayerMovement movement = player.GetComponent<PlayerMovement>();
        if (movement != null) movement.enabled = controlsEnabled;

        PlayerInteraction interaction = player.GetComponent<PlayerInteraction>();
        if (interaction != null) interaction.enabled = controlsEnabled;
    }

    // ---------------------------------------------------------------- 에디터 보조

    // 씬 뷰에서 시작 위치와 바라보는 방향을 확인할 수 있다.
    private void OnDrawGizmos()
    {
        if (spawnPoints == null) return;

        Gizmos.color = Color.cyan;
        foreach (Transform point in spawnPoints)
        {
            if (point == null) continue;

            Vector3 center = point.position + Vector3.up * 0.5f;
            Gizmos.DrawWireSphere(center, 0.5f);
            Gizmos.DrawLine(center, center + point.forward * 1.2f);
        }
    }
}