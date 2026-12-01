using UnityEngine;

// One stereo paper sweep per transition phase, attached to its persistent owner.
public sealed class TicketTransitionAudio : MonoBehaviour
{
    private AudioSource source;
    private AudioClip coverClip, revealClip;

    private void Awake()
    {
        source = gameObject.AddComponent<AudioSource>();
        source.playOnAwake = false;
        source.loop = false;
        source.spatialBlend = 0;
        source.priority = 80;
        source.volume = .85f;
        coverClip = Resources.Load<AudioClip>("TransitionAudio/PaperCover");
        revealClip = Resources.Load<AudioClip>("TransitionAudio/PaperReveal");
    }

    public static void Play(GameObject owner, bool revealing, float duration)
    {
        var audio = owner.GetComponent<TicketTransitionAudio>();
        if (audio == null) audio = owner.AddComponent<TicketTransitionAudio>();
        audio.source.Stop();
        var clip = revealing ? audio.revealClip : audio.coverClip;
        if (clip == null) return;
        audio.source.clip = clip;
        // Leave a short quiet interval before the next phase and its countdown music.
        audio.source.pitch = Mathf.Max(1f, clip.length / Mathf.Max(.2f, duration * .86f));
        audio.source.Play();
    }
}