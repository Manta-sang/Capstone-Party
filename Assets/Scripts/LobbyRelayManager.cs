using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using Unity.Networking.Transport.Relay;
using Unity.Services.Authentication;
using Unity.Services.Core;
using Unity.Services.Lobbies;
using Unity.Services.Lobbies.Models;
using Unity.Services.Relay;
using UnityEngine;
using UnityEngine.SceneManagement;

public class LobbyRelayManager : MonoBehaviour
{
    private const int MaxPlayers = 4;
    private const string RelayJoinCodeKey = "relayJoinCode";
    private const string CreationTokenKey = "creationToken";
    private const float ConnectDeadlineSeconds = 75;
    [SerializeField] private NetworkManager networkManager;
    [SerializeField] private UnityTransport unityTransport;
    [SerializeField] private string waitingScene = "Character";
    private Lobby currentLobby;
    private bool isHost, busy, returning, quitting, intentionalStop;
    private CancellationTokenSource operation;
    private Coroutine heartbeatCoroutine;
    private bool heartbeatInFlight;
    private float stageStarted, nextStatusAt;
    private string stage = "", detail = "", transportFailure = "";
    public bool IsBusy => busy;
    public bool CanCancel => busy && !returning && operation != null && !operation.IsCancellationRequested;
    public bool IsRecovering { get; private set; }
    public string LastStatus { get; private set; } = "방을 만들거나 방 코드를 입력하세요.";
    public static string RoomNumber { get; private set; }
    public static LobbyRelayManager Current { get; private set; }
    public event Action<string> StatusChanged;

    private void Awake()
    {
        Current = this;
        if (networkManager == null) networkManager = GetComponent<NetworkManager>();
        if (unityTransport == null) unityTransport = GetComponent<UnityTransport>();
        // Keep transport retry/inactivity settings, but allow a slow approval handshake.
        networkManager.NetworkConfig.ClientConnectionBufferTimeout = Mathf.Max(30, networkManager.NetworkConfig.ClientConnectionBufferTimeout);
        networkManager.OnClientStopped += OnNetworkStopped;
        networkManager.OnTransportFailure += OnTransportFailure;
    }
    private void OnApplicationQuit() { quitting = true; operation?.Cancel(); }
    private void OnDestroy()
    {
        operation?.Cancel();
        operation?.Dispose();
        if (Current == this) Current = null;
        if (networkManager == null) return;
        networkManager.OnClientStopped -= OnNetworkStopped;
        networkManager.OnTransportFailure -= OnTransportFailure;
    }
    private void Update()
    {
        if (!busy || stage.Length == 0 || Time.unscaledTime < nextStatusAt) return;
        nextStatusAt = Time.unscaledTime + 1;
        Publish($"{stage} · {Time.realtimeSinceStartup - stageStarted:0}초{detail}", false);
    }
    private void Stage(string value, string extra = "")
    {
        stage = value; detail = extra; stageStarted = Time.realtimeSinceStartup; nextStatusAt = 0;
        Publish(value + extra, false);
    }
    private void Publish(string message, bool error)
    {
        LastStatus = message;
        if (error) Debug.LogWarning($"[Lobby][{stage}][{Time.realtimeSinceStartup-stageStarted:0.0}s] {message}");
        else if (!message.EndsWith("초")) Debug.Log($"[Lobby] {message}");
        StatusChanged?.Invoke(message);
    }
    private void OnTransportFailure()
    {
        transportFailure = "전송 계층 오류";
        Debug.LogWarning($"[Lobby][TransportFailure] stage={stage} elapsed={Time.realtimeSinceStartup-stageStarted:0.0}s");
    }
    private CancellationToken BeginOperation()
    {
        operation?.Dispose(); operation = new CancellationTokenSource();
        busy = true; intentionalStop = false; transportFailure = "";
        return operation.Token;
    }
    private void EndOperation()
    {
        busy = false; IsRecovering = false; stage = ""; detail = "";
        operation?.Dispose(); operation = null;
    }
    public void CancelConnection()
    {
        if (!CanCancel) return;
        operation.Cancel();
        Publish("연결 요청을 취소하고 정리하는 중입니다...", false);
    }
    public static bool IsTransient(Exception exception)
    {
        if (exception is TimeoutException || exception is System.IO.IOException) return true;
        if (!(exception is RequestFailedException request)) return false;
        int code = request.ErrorCode;
        int http = code % 1000;
        return code == CommonErrorCodes.TransportError || code == CommonErrorCodes.Timeout ||
            http == 408 || http == 429 || (http >= 500 && http <= 599);
    }
    private async Task<T> Request<T>(string label, Func<Task<T>> action, CancellationToken token)
    {
        for (int attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try { return await action(); }
            catch (Exception exception) when (IsTransient(exception) && attempt < 2)
            {
                Publish($"{label} 통신 지연 · 재시도 {attempt+1}/2", true);
                await Task.Delay(1500 * (1 << attempt), token);
            }
        }
    }
    private Task<List<Lobby>> FindRooms(string number, CancellationToken token)
    {
        return Request("방 검색", async () => (await LobbyService.Instance.QueryLobbiesAsync(new QueryLobbiesOptions
        {
            Count = 2,
            Filters = new List<QueryFilter> { new QueryFilter(QueryFilter.FieldOptions.S1, number, QueryFilter.OpOptions.EQ) }
        })).Results, token);
    }
    private async Task<Lobby> RecoverCreation(string creationToken, CancellationToken token)
    {
        var joined = await Request("생성된 방 확인", () => LobbyService.Instance.GetJoinedLobbiesAsync(), token);
        Lobby selected = null;
        foreach (string id in joined)
        {
            Lobby room;
            try { room = await Request("생성된 방 조회", () => LobbyService.Instance.GetLobbyAsync(id), token); }
            catch (LobbyServiceException exception) when (exception.Reason == LobbyExceptionReason.LobbyNotFound) { continue; }
            if (room.HostId != AuthenticationService.Instance.PlayerId || room.Data == null ||
                !room.Data.TryGetValue(CreationTokenKey, out var value) || value.Value != creationToken) continue;
            if (selected == null) selected = room;
            else await DeleteLobby(room.Id);
        }
        return selected;
    }
    private async Task<Lobby> CreateConfirmed(string number, CreateLobbyOptions options, CancellationToken token)
    {
        string creationToken = Guid.NewGuid().ToString("N");
        options.Data[CreationTokenKey] = new DataObject(DataObject.VisibilityOptions.Member, creationToken);
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (attempt > 0)
            {
                var recovered = await RecoverCreation(creationToken, token);
                if (recovered != null) return recovered;
            }
            token.ThrowIfCancellationRequested();
            try
            {
                var room = await LobbyService.Instance.CreateLobbyAsync("Party " + number, MaxPlayers, options);
                // Hold the returned handle before observing cancellation, so cleanup owns the room.
                currentLobby = room; isHost = true;
                if (attempt > 0)
                {
                    var confirmed = await RecoverCreation(creationToken, CancellationToken.None);
                    if (confirmed != null) { currentLobby = confirmed; return confirmed; }
                }
                return room;
            }
            catch (Exception exception) when (IsTransient(exception))
            {
                Publish($"방 생성 응답 지연 · 생성 결과 재확인 {attempt+1}/3", true);
                // A timed-out write may already have succeeded. Reconcile before another create.
                await Task.Delay(2000);
                var room = await RecoverCreation(creationToken, CancellationToken.None);
                if (room != null) { currentLobby = room; isHost = true; return room; }
                if (attempt == 2 || token.IsCancellationRequested) throw;
            }
        }
        throw new InvalidOperationException("방 생성 결과를 확인하지 못했습니다.");
    }
    private async Task<Lobby> CreateNumberedRoom(CreateLobbyOptions options, CancellationToken token)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            token.ThrowIfCancellationRequested();
            string number = UnityEngine.Random.Range(0, 10000).ToString("D4");
            if ((await FindRooms(number, token)).Count != 0) continue;
            options.Data["partyNumber"] = new DataObject(DataObject.VisibilityOptions.Public, number, DataObject.IndexOptions.S1);
            var room = await CreateConfirmed(number, options, token);
            currentLobby = room; isHost = true;
            Stage("방번호 검색 반영 확인 중");
            bool collision = false;
            for (int check = 0; check < 8; check++)
            {
                await Task.Delay(1500, token);
                var matches = await FindRooms(number, token);
                collision = matches.Any(match => match.Id != room.Id);
                if (collision) break;
                if (matches.Any(match => match.Id == room.Id)) return room;
            }
            if (!collision) throw new TimeoutException("방 생성은 완료됐지만 검색 반영이 지연되고 있습니다. 잠시 후 다시 시도하세요.");
            await DeleteLobby(room.Id); currentLobby = null; isHost = false;
        }
        throw new InvalidOperationException("사용 가능한 방번호를 찾지 못했습니다.");
    }
    private bool CanStartNetwork()
    {
        if (busy || returning || currentLobby != null || networkManager == null) return false;
        if (UnityServices.State != ServicesInitializationState.Initialized || !AuthenticationService.Instance.IsSignedIn)
        { Publish("UGS 로그인이 아직 완료되지 않았습니다.", true); return false; }
        if (networkManager.IsListening || networkManager.ShutdownInProgress)
        { Publish("기존 연결의 종료를 기다려 주세요.", true); return false; }
        return true;
    }
    public async void CreateRoom()
    {
        if (!CanStartNetwork()) return;
        var token = BeginOperation();
        try
        {
            Stage("Relay 연결 준비 중");
            var allocation = await Request("Relay 할당", () => RelayService.Instance.CreateAllocationAsync(MaxPlayers - 1), token);
            token.ThrowIfCancellationRequested();
            unityTransport.SetRelayServerData(new RelayServerData(allocation, "dtls"));
            string relayCode = await Request("Relay 코드 확인", () => RelayService.Instance.GetJoinCodeAsync(allocation.AllocationId), token);
            Stage("방 생성 중");
            currentLobby = await CreateNumberedRoom(new CreateLobbyOptions
            {
                IsPrivate = false,
                Data = new Dictionary<string, DataObject> { { RelayJoinCodeKey, new DataObject(DataObject.VisibilityOptions.Member, relayCode) } }
            }, token);
            isHost = true; token.ThrowIfCancellationRequested();
            RoomNumber = currentLobby.Data["partyNumber"].Value;
            if (!networkManager.StartHost()) throw new InvalidOperationException("호스트를 시작하지 못했습니다.");
            StartHeartbeat(); Stage("대기실 로딩 중");
            await LoadWaitingRoom(token);
            Publish("방 생성 및 대기실 입장이 완료되었습니다.", false);
        }
        catch (Exception exception)
        {
            await ClearRoom();
            string reason = exception is OperationCanceledException ? "방 생성을 취소했습니다." : "방 생성 실패: " + exception.Message;
            Publish(reason, true);
            if (this && !quitting && SceneManager.GetActiveScene().name != "Lobby") { returning = true; await ReturnToLobby(reason); }
        }
        finally { EndOperation(); }
    }
    private async Task LoadWaitingRoom(CancellationToken token)
    {
        var loaded = new TaskCompletionSource<bool>();
        NetworkSceneManager.OnEventCompletedDelegateHandler handler = (scene, mode, complete, timeout) =>
        { if (scene == waitingScene) loaded.TrySetResult(complete.Contains(NetworkManager.ServerClientId)); };
        networkManager.SceneManager.OnLoadEventCompleted += handler;
        try
        {
            var status = networkManager.SceneManager.LoadScene(waitingScene, LoadSceneMode.Single);
            if (status != SceneEventProgressStatus.Started) throw new InvalidOperationException("대기실 이동 실패: " + status);
            float deadline = Time.realtimeSinceStartup + 120;
            while (!loaded.Task.IsCompleted && Time.realtimeSinceStartup < deadline)
            { token.ThrowIfCancellationRequested(); await Task.Delay(100, token); }
            if (!loaded.Task.IsCompleted || !await loaded.Task) throw new TimeoutException("대기실 로딩 시간이 초과되었습니다.");
        }
        finally { if (networkManager != null && networkManager.SceneManager != null) networkManager.SceneManager.OnLoadEventCompleted -= handler; }
    }
    public async void JoinRoom(string number)
    {
        if (!CanStartNetwork()) return;
        if (!System.Text.RegularExpressions.Regex.IsMatch(number ?? "", @"^[0-9]{4}$"))
        { Publish("숫자 네 자리 방번호를 입력하세요.", true); return; }
        var token = BeginOperation();
        try
        {
            Stage("방 검색 중");
            var rooms = await FindRooms(number, token);
            if (rooms.Count != 1) throw new InvalidOperationException(rooms.Count == 0 ? "해당 방번호를 찾지 못했습니다." : "방번호가 중복되어 참가할 수 없습니다.");
            currentLobby = await JoinConfirmed(rooms[0].Id, token);
            RoomNumber = number; isHost = false;
            await ConnectWithRetries(token);
            Publish("호스트 연결 및 대기실 동기화가 완료되었습니다.", false);
        }
        catch (Exception exception)
        {
            await ClearRoom();
            string reason = exception is OperationCanceledException ? "방 참가를 취소했습니다." : "방 참가 실패: " + exception.Message;
            Publish(reason, true);
            if (this && !quitting && SceneManager.GetActiveScene().name != "Lobby") { returning = true; await ReturnToLobby(reason); }
        }
        finally { EndOperation(); }
    }
    private async Task<Lobby> JoinConfirmed(string id, CancellationToken token)
    {
        return await Request("방 참가", async () =>
        {
            var room = await LobbyService.Instance.GetLobbyAsync(id);
            if (room.Players.Any(player => player.Id == AuthenticationService.Instance.PlayerId)) return room;
            return await LobbyService.Instance.JoinLobbyByIdAsync(id);
        }, token);
    }
    private async Task ConnectClient(CancellationToken token)
    {
        await WaitForShutdown(token);
        token.ThrowIfCancellationRequested();
        Stage(IsRecovering ? "같은 방 Relay 재연결 중" : "Relay 연결 준비 중");
        if (currentLobby.Data == null || !currentLobby.Data.TryGetValue(RelayJoinCodeKey, out var relayData))
            throw new InvalidOperationException("Relay 연결 정보를 찾지 못했습니다.");
        var allocation = await Request("Relay 참가", () => RelayService.Instance.JoinAllocationAsync(relayData.Value), token);
        token.ThrowIfCancellationRequested();
        unityTransport.SetRelayServerData(new RelayServerData(allocation, "dtls"));
        var connected = new TaskCompletionSource<bool>();
        var synchronized = new TaskCompletionSource<bool>();
        Action<ulong> onConnected = id => { if (id == networkManager.LocalClientId) connected.TrySetResult(true); };
        NetworkSceneManager.SceneEventDelegate onScene = scene => { if (scene.SceneEventType == SceneEventType.SynchronizeComplete && scene.ClientId == networkManager.LocalClientId) synchronized.TrySetResult(true); };
        Action<bool> onStopped = host => connected.TrySetResult(false);
        networkManager.OnClientConnectedCallback += onConnected;
        networkManager.OnClientStopped += onStopped;
        // SceneManager is available after StartClient. Subscribe to sync before the next update.
        NetworkSceneManager scenes = null;
        try
        {
            Stage("호스트 연결 중", " · 뒤로가기 또는 방 나가기로 취소");
            if (!networkManager.StartClient()) throw new InvalidOperationException("클라이언트를 시작하지 못했습니다.");
            scenes = networkManager.SceneManager;
            scenes.OnSceneEvent += onScene;
            float deadline = Time.realtimeSinceStartup + ConnectDeadlineSeconds;
            while (!connected.Task.IsCompleted && Time.realtimeSinceStartup < deadline)
            { token.ThrowIfCancellationRequested(); await Task.Delay(100, token); }
            if (!connected.Task.IsCompleted || !await connected.Task) throw new TimeoutException("호스트 연결 실패: " + DisconnectReason());
            Stage("대기실 동기화 중");
            deadline = Time.realtimeSinceStartup + 120;
            while (!synchronized.Task.IsCompleted && networkManager.IsConnectedClient && Time.realtimeSinceStartup < deadline)
            { token.ThrowIfCancellationRequested(); await Task.Delay(100, token); }
            if (!synchronized.Task.IsCompleted || !networkManager.IsConnectedClient) throw new TimeoutException("대기실 동기화 실패: " + DisconnectReason());
        }
        finally
        {
            networkManager.OnClientConnectedCallback -= onConnected;
            networkManager.OnClientStopped -= onStopped;
            if (scenes != null) scenes.OnSceneEvent -= onScene;
        }
    }
    private async Task ConnectWithRetries(CancellationToken token)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { await ConnectClient(token); return; }
            catch (Exception exception) when ((IsTransient(exception) || exception is TimeoutException) && attempt < 2)
            {
                intentionalStop = true;
                if (networkManager.IsListening) networkManager.Shutdown();
                await WaitForShutdown(token);
                intentionalStop = false;
                Publish($"호스트 연결 재시도 {attempt+1}/2: {exception.Message}", true);
                await Task.Delay(2000 * (attempt + 1), token);
                currentLobby = await JoinConfirmed(currentLobby.Id, token);
            }
        }
    }
    private string DisconnectReason()
    {
        string reason = networkManager != null ? networkManager.DisconnectReason : "";
        if (!string.IsNullOrWhiteSpace(reason)) return reason;
        return transportFailure.Length > 0 ? transportFailure : "호스트 응답 없음 또는 연결 종료";
    }
    private async void OnNetworkStopped(bool wasHost)
    {
        Debug.LogWarning($"[Lobby][Stopped] host={wasHost} phase={stage} elapsed={Time.realtimeSinceStartup-stageStarted:0.0}s reason={DisconnectReason()}");
        if (currentLobby == null || busy || returning || quitting || intentionalStop) return;
        // A Relay host allocation cannot survive the host transport stopping.
        if (wasHost || isHost) { await ExitAfterFailure("호스트 연결이 종료되어 방을 닫습니다."); return; }
        var token = BeginOperation(); IsRecovering = true;
        string id = currentLobby.Id;
        try
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    Stage("연결 끊김 · 같은 방 재참가 중", $" · {attempt+1}/3");
                    await Task.Delay(2000 * (attempt + 1), token);
                    currentLobby = await JoinConfirmed(id, token);
                    await ConnectClient(token);
                    Publish("같은 방에 다시 연결되었습니다.", false);
                    return;
                }
                catch (Exception exception) when (!(exception is OperationCanceledException))
                {
                    intentionalStop = true;
                    if (networkManager.IsListening) networkManager.Shutdown();
                    await WaitForShutdown(token); intentionalStop = false;
                    if (!IsTransient(exception) && !(exception is TimeoutException)) throw;
                    if (attempt == 2) throw;
                    Publish("재연결 지연: " + exception.Message, true);
                }
            }
        }
        catch (Exception exception) { await ExitAfterFailure(exception is OperationCanceledException ? "재접속을 취소했습니다." : "재접속 실패: " + exception.Message); }
        finally { EndOperation(); }
    }
    private async Task ExitAfterFailure(string message)
    {
        returning = true; busy = true; intentionalStop = true;
        Publish(message, true);
        await ClearRoom();
        if (!quitting && this) await ReturnToLobby(message);
    }
    public async void LeaveRoom()
    {
        if (returning) return;
        if (busy) { CancelConnection(); return; }
        returning = true; busy = true; intentionalStop = true;
        try { await ClearRoom(); }
        finally { if (this && !quitting) await ReturnToLobby("방에서 나왔습니다."); }
    }
    private async Task WaitForShutdown(CancellationToken token)
    {
        float deadline = Time.realtimeSinceStartup + 10;
        while (networkManager != null && networkManager.ShutdownInProgress)
        {
            token.ThrowIfCancellationRequested();
            if (Time.realtimeSinceStartup > deadline) throw new TimeoutException("기존 네트워크 연결 종료가 지연되고 있습니다.");
            await Task.Delay(100, token);
        }
    }
    private static string returnMessage;
    private async Task ReturnToLobby(string message)
    {
        await WaitForShutdown(CancellationToken.None);
        if (!this || quitting) return;
        returnMessage = message;
        if (CrosswalkRun.RankingManager.Instance != null) Destroy(CrosswalkRun.RankingManager.Instance.gameObject);
        var root = networkManager != null ? networkManager.gameObject : gameObject;
        Destroy(root);
        await Task.Yield();
        SceneManager.LoadScene("Lobby");
    }
    public string InitialStatus()
    {
        if (returnMessage == null) return LastStatus;
        string message = returnMessage; returnMessage = null; return message;
    }
    private async Task DeleteLobby(string id)
    {
        try { await Request("방 정리", async () => { await LobbyService.Instance.DeleteLobbyAsync(id); return true; }, CancellationToken.None); }
        catch (LobbyServiceException exception) when (exception.Reason == LobbyExceptionReason.LobbyNotFound) { }
    }
    private async Task ClearRoom()
    {
        StopHeartbeat(); intentionalStop = true;
        if (networkManager != null && networkManager.IsListening) networkManager.Shutdown();
        var room = currentLobby; bool owned = isHost;
        currentLobby = null; isHost = false; RoomNumber = null;
        if (room == null) return;
        try
        {
            if (owned) await DeleteLobby(room.Id);
            else await Request("참가 정보 정리", async () => { await LobbyService.Instance.RemovePlayerAsync(room.Id, AuthenticationService.Instance.PlayerId); return true; }, CancellationToken.None);
        }
        catch (Exception exception) { Debug.LogWarning("[Lobby] 방 정리 지연: " + exception.Message); }
    }
    private void StartHeartbeat() { StopHeartbeat(); heartbeatCoroutine = StartCoroutine(HeartbeatRoutine()); }
    private void StopHeartbeat() { if (heartbeatCoroutine != null) StopCoroutine(heartbeatCoroutine); heartbeatCoroutine = null; }
    private IEnumerator HeartbeatRoutine()
    {
        while (isHost && currentLobby != null) { SendHeartbeat(); yield return new WaitForSecondsRealtime(15); }
    }
    private async void SendHeartbeat()
    {
        if (heartbeatInFlight || currentLobby == null) return;
        string id = currentLobby.Id; heartbeatInFlight = true;
        try { await Request("방 유지 신호", async () => { await LobbyService.Instance.SendHeartbeatPingAsync(id); return true; }, CancellationToken.None); }
        catch (Exception exception) { Debug.LogWarning("[Lobby] 유지 신호 지연 (게임 연결 유지): " + exception.Message); }
        finally { heartbeatInFlight = false; }
    }
}
