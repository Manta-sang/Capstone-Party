using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

// Observe UI presses before EventSystem dispatch, so scene-changing buttons also sound.
[DefaultExecutionOrder(-1000)]
public sealed class PartyUiClickAudio : MonoBehaviour
{
    private static PartyUiClickAudio instance;
    private readonly List<RaycastResult> hits = new List<RaycastResult>(16);
    private AudioSource source;
    private AudioClip click;
    private EventSystem observedEvents;
    private PointerEventData pointer;
    private Button pressedButton;
    private Vector2 pressPosition;
    private bool dragged;
    private int fingerId = -1;
    private float lastPlayedAt = -1;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetState() { instance = null; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Install()
    {
        if (instance != null) return;
        var root = new GameObject("UI Click Audio");
        instance = root.AddComponent<PartyUiClickAudio>();
        DontDestroyOnLoad(root);
    }

    private void Awake()
    {
        source = gameObject.AddComponent<AudioSource>();
        source.playOnAwake = false;
        source.loop = false;
        source.spatialBlend = 0;
        source.priority = 64;
        source.volume = .42f;
        click = Resources.Load<AudioClip>("UiAudio/ButtonClick");
        if (click != null) click.LoadAudioData();
    }

    private void Update()
    {
        var events = EventSystem.current;
        if (events == null || !events.isActiveAndEnabled || events.currentInputModule == null ||
            !events.currentInputModule.isActiveAndEnabled)
        {
            pressedButton = null;
            fingerId = -1;
            return;
        }
        if (events != observedEvents)
        {
            observedEvents = events;
            pointer = new PointerEventData(events);
            pressedButton = null;
        }
        // Touch takes precedence over its emulated mouse events.
        if (Input.touchCount > 0)
        {
            for (int i = 0; i < Input.touchCount; i++)
            {
                var touch = Input.GetTouch(i);
                if (touch.phase == TouchPhase.Began && fingerId < 0)
                {
                    fingerId = touch.fingerId;
                    Press(touch.position);
                }
                if (touch.fingerId != fingerId) continue;
                TrackDrag(touch.position);
                if (touch.phase == TouchPhase.Ended)
                {
                    Release(touch.position);
                    fingerId = -1;
                }
                else if (touch.phase == TouchPhase.Canceled)
                {
                    pressedButton = null;
                    fingerId = -1;
                }
            }
        }
        else
        {
            fingerId = -1;
            Vector2 position = Input.mousePosition;
            if (Input.GetMouseButtonDown(0)) Press(position);
            if (Input.GetMouseButton(0) || Input.GetMouseButtonUp(0)) TrackDrag(position);
            if (Input.GetMouseButtonUp(0)) Release(position);
        }
        if (events.sendNavigationEvents && Input.GetButtonDown("Submit") &&
            events.currentSelectedGameObject != null)
        {
            var button = events.currentSelectedGameObject.GetComponent<Button>();
            if (CanClick(button)) PlayClick();
        }
    }

    private void Press(Vector2 position)
    {
        pressPosition = position;
        dragged = false;
        pressedButton = ButtonAt(position);
    }
    private void TrackDrag(Vector2 position)
    {
        float threshold = observedEvents.pixelDragThreshold;
        if ((position - pressPosition).sqrMagnitude > threshold * threshold) dragged = true;
    }
    private void Release(Vector2 position)
    {
        if (!dragged && CanClick(pressedButton) && ButtonAt(position) == pressedButton) PlayClick();
        pressedButton = null;
    }
    private Button ButtonAt(Vector2 position)
    {
        pointer.Reset();
        pointer.position = position;
        hits.Clear();
        observedEvents.RaycastAll(pointer, hits);
        if (hits.Count == 0) return null;
        // The top hit alone counts: modal overlays must block buttons behind them.
        var button = hits[0].gameObject.GetComponentInParent<Button>();
        return CanClick(button) ? button : null;
    }
    private static bool CanClick(Button button)
    {
        return button != null && button.isActiveAndEnabled && button.IsInteractable();
    }
    private void PlayClick()
    {
        if (click == null || Time.unscaledTime - lastPlayedAt < .055f) return;
        lastPlayedAt = Time.unscaledTime;
        source.PlayOneShot(click);
    }
    private void OnDestroy() { if (instance == this) instance = null; }
}
