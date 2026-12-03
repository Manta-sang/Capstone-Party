using UnityEngine;
using UnityEngine.SceneManagement;
using CrosswalkRun;
using BlockFall;

// Presentation only. Each client observes the existing round state locally.
public sealed class SelectedGameMusic : MonoBehaviour
{
    private static SelectedGameMusic instance;
    private AudioSource source;
    private CrosswalkGameManager crosswalk;
    private BlockFallGame blockFall;
    private bool started, ending;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetState() { instance = null; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Register()
    {
        SceneManager.sceneLoaded -= Loaded;
        SceneManager.sceneLoaded += Loaded;
    }

    private static void Loaded(Scene scene, LoadSceneMode mode)
    {
        if (mode == LoadSceneMode.Additive && scene != SceneManager.GetActiveScene()) return;
        if (instance != null)
        {
            if (instance.gameObject.scene == scene) return;
            instance.source.Stop();
            Destroy(instance.gameObject);
            instance = null;
        }
        if (scene.name != "BlockFall" && scene.name != "CrosswalkRun") return;
        var root = new GameObject(scene.name + " BGM");
        SceneManager.MoveGameObjectToScene(root, scene);
        instance = root.AddComponent<SelectedGameMusic>();
    }

    private void Awake()
    {
        source = gameObject.AddComponent<AudioSource>();
        source.playOnAwake = false;
        source.loop = true;
        source.spatialBlend = 0;
        source.priority = 160;
        source.volume = 0;
        string music = gameObject.scene.name == "BlockFall" ? "Determination" : "Four Beers Polka";
        source.clip = Resources.Load<AudioClip>("MiniGameAudio/" + music);
        if (source.clip == null) Debug.LogError("[SelectedGameMusic] Missing music: " + music, this);
        else source.clip.LoadAudioData();
    }

    private void Start()
    {
        crosswalk = FindObjectOfType<CrosswalkGameManager>();
        blockFall = FindObjectOfType<BlockFallGame>();
    }

    private void Update()
    {
        bool running = gameObject.scene.name == "BlockFall"
            ? blockFall != null && blockFall.IsSpawned && blockFall.HasRoundStarted && !blockFall.HasRoundEnded
            : crosswalk != null && crosswalk.IsGameActive;
        if (!started && running && source.clip != null && source.clip.loadState == AudioDataLoadState.Loaded)
        {
            started = true;
            source.Play();
        }
        if (!started) return;
        if (!running) ending = true;
        source.volume = Mathf.MoveTowards(source.volume, ending ? 0 : .36f,
            Time.unscaledDeltaTime * (ending ? .45f : .72f));
        if (ending && source.volume <= 0 && source.isPlaying) source.Stop();
    }

    private void OnDestroy()
    {
        if (source != null) source.Stop();
        if (instance == this) instance = null;
    }
}
