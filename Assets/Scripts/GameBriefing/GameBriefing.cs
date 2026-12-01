using System.Collections.Generic;
using TMPro;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;

public sealed class GameBriefing : MonoBehaviour
{
    [System.Serializable] public class Guide { public string scene, title; [TextArea(3,8)] public string rules; [TextArea(3,8)] public string controls; }
    public Guide[] guides;
    public TMP_Text titleText, rulesText, controlsText, statusText, countdownText;
    [Min(1)] public float readingSeconds = 5;
    AudioSource briefingMusic;
    bool musicScheduled;
    NetworkManager network;
    bool ready, leaving;
    int shown = -1, lastSecond = -2;
    readonly HashSet<ulong> loadedClients = new HashSet<ulong>();
    float loadingDeadline, nextTravelAttempt;
    int departureAttempts;
    string travelError;
    bool returningToCabin;
    void Awake()
    {
        readingSeconds = 5f;
        network = NetworkManager.Singleton;
        loadingDeadline = Time.realtimeSinceStartup + 120;
        var clip = Resources.Load<AudioClip>("BriefingAudio/BossaNovaCountdown5s");
        if (clip != null)
        {
            briefingMusic = gameObject.AddComponent<AudioSource>();
            briefingMusic.playOnAwake = false;
            briefingMusic.loop = false;
            briefingMusic.spatialBlend = 0;
            briefingMusic.volume = .3f;
            briefingMusic.clip = clip;
            clip.LoadAudioData();
        }
        else Debug.LogError("[GameBriefing] Missing Bossa Nova countdown music.");
        if (network != null && network.IsServer && PartyRoster.Current != null) PartyRoster.Current.BriefingEndsAt.Value = -1;
        if (network != null && network.IsListening) network.SceneManager.OnLoadEventCompleted += Loaded;
    }
    void Loaded(string scene, LoadSceneMode mode, List<ulong> completed, List<ulong> timedOut)
    {
        if (scene != gameObject.scene.name || !network.IsServer) return;
        ready = PartyGameRotation.ExcludeUnloadedClients(network, completed);
        foreach (ulong id in completed) loadedClients.Add(id);
    }
    void Update()
    {
        var roster = PartyRoster.Current;
        if (network != null && network.IsServer && loadedClients.Count > 0)
        {
            ready = true;
            foreach (ulong id in PartyGameRotation.ParticipantsFor(network)) if (!loadedClients.Contains(id)) ready = false;
        }
        int index = roster != null ? roster.BriefingGame.Value : 0;
        if (index >= 0 && index < guides.Length && index != shown)
        {
            shown = index; titleText.text = guides[index].title;
            rulesText.text = guides[index].rules; controlsText.text = guides[index].controls;
        }
        // Start the reading period only when every current participant is here and the tickets have cleared.
        if (network != null && network.IsServer && ready && roster != null && !PartyTicketTravel.Busy && roster.BriefingEndsAt.Value < 0)
            roster.BriefingEndsAt.Value = network.ServerTime.Time + readingSeconds;
        double endsAt = roster != null ? roster.BriefingEndsAt.Value : -1;
        UpdateBriefingMusic(endsAt);
        int seconds = endsAt < 0 || network == null ? -1 : Mathf.Max(0, Mathf.CeilToInt((float)(endsAt - network.ServerTime.Time)));
        if (seconds != lastSecond)
        {
            lastSecond = seconds;
            countdownText.text = seconds < 0 ? "—" : seconds.ToString("0");
            statusText.text = seconds < 0 ? "참가자의 로딩을 기다리고 있습니다." : "조작법을 확인해 주세요. 잠시 후 자동으로 출발합니다.";
        }
        if (!string.IsNullOrEmpty(travelError)) statusText.text = travelError;
        if (network == null || !network.IsServer || leaving || Time.realtimeSinceStartup < nextTravelAttempt) return;
        if (returningToCabin) { ReturnToCabin(); return; }
        if (!ready && Time.realtimeSinceStartup >= loadingDeadline)
        { ReturnToCabin(); return; }
        if (endsAt < 0 || seconds > 0 || shown < 0) return;
        leaving = true;
        roster.CoverTravelClientRpc();
        PartyTicketTravel.LoadAfterCover(network, guides[shown].scene, started =>
        {
            if (this == null || started) return;
            leaving = false; departureAttempts++; nextTravelAttempt = Time.realtimeSinceStartup + 3;
            travelError = "씬 이동이 지연되고 있습니다. 다시 연결하는 중입니다.";
            if (departureAttempts >= 3) ReturnToCabin();
        });
    }
    void ReturnToCabin()
    {
        returningToCabin = true;
        PartyGameRotation.CancelPending();
        leaving = true;
        travelError = "로딩을 완료하지 못해 대기실로 돌아갑니다.";
        PartyTicketTravel.LoadAfterCover(network, "Character", started =>
        {
            if (this == null || started) return;
            leaving = false; nextTravelAttempt = Time.realtimeSinceStartup + 5;
        });
    }
    void UpdateBriefingMusic(double endsAt)
    {
        if (briefingMusic == null || network == null || endsAt < 0) return;
        double remaining = endsAt - network.ServerTime.Time;
        if (remaining <= 0)
        {
            briefingMusic.Stop();
            return;
        }
        if (musicScheduled || briefingMusic.clip.loadState != AudioDataLoadState.Loaded) return;
        const double schedulingLead = .04;
        if (remaining <= schedulingLead) return;
        // Seek into the same five-second phrase on late clients instead of replaying its beginning.
        double elapsed = System.Math.Max(0, readingSeconds - remaining + schedulingLead);
        briefingMusic.timeSamples = Mathf.Clamp((int)(elapsed * briefingMusic.clip.frequency), 0, briefingMusic.clip.samples - 1);
        double dspNow = AudioSettings.dspTime;
        briefingMusic.PlayScheduled(dspNow + schedulingLead);
        briefingMusic.SetScheduledEndTime(dspNow + remaining);
        musicScheduled = true;
    }
    void OnDestroy() { if (network != null && network.SceneManager != null) network.SceneManager.OnLoadEventCompleted -= Loaded; }
}
