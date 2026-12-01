using TMPro;
using UnityEngine;
using UnityEngine.UI;

[DisallowMultipleComponent]
public sealed class PartyMasterVolume : MonoBehaviour
{
    private const string VolumeKey = "Party.Volume";
    private Slider slider;
    private TMP_Text percentage;
    private bool wasVisible;
    private bool changed;

    private void Awake()
    {
        AudioListener.volume = Mathf.Clamp01(PlayerPrefs.GetFloat(VolumeKey, 1f));
    }

    private void Start()
    {
        var tools = GetComponent<PartyDeveloperTools>();
        var card = Image("Master sound settings", tools.panel.transform, new Vector2(400, 0),
            new Vector2(430, 205), new Color(.97f, .96f, .93f));
        Label("Master sound heading", card, "마스터 사운드", new Vector2(25, -24), new Vector2(300, 40), 27, tools.status.font);
        percentage = Label("Master sound percentage", card, "", new Vector2(310, -80), new Vector2(95, 32), 23, tools.status.font);
        percentage.alignment = TextAlignmentOptions.MidlineRight;
        Label("Master sound hint", card, "드래그하여 전체 음량 조절  ·  ESC 닫기", new Vector2(25, -157), new Vector2(385, 30), 17, tools.status.font);

        var area = new GameObject("Master volume slider", typeof(RectTransform), typeof(Image), typeof(Slider));
        area.GetComponent<Image>().color = Color.clear;
        var rect = area.GetComponent<RectTransform>();
        rect.SetParent(card, false);
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0, 1);
        rect.anchoredPosition = new Vector2(25, -115);
        rect.sizeDelta = new Vector2(380, 40);
        Image("Track", rect, new Vector2(12, -16), new Vector2(356, 8), new Color(.76f, .80f, .80f));
        var fillArea = new GameObject("Fill area", typeof(RectTransform)).GetComponent<RectTransform>();
        fillArea.SetParent(rect, false);
        fillArea.anchorMin = new Vector2(0, .4f); fillArea.anchorMax = new Vector2(1, .6f);
        fillArea.offsetMin = new Vector2(12, 0); fillArea.offsetMax = new Vector2(-12, 0);
        var fill = Image("Volume fill", fillArea, Vector2.zero, Vector2.zero, new Color(.12f, .48f, .53f));
        fill.anchorMin = Vector2.zero; fill.anchorMax = Vector2.one; fill.offsetMin = fill.offsetMax = Vector2.zero;
        var handleArea = new GameObject("Handle area", typeof(RectTransform)).GetComponent<RectTransform>();
        handleArea.SetParent(rect, false);
        handleArea.anchorMin = Vector2.zero; handleArea.anchorMax = Vector2.one;
        handleArea.offsetMin = new Vector2(12, 0); handleArea.offsetMax = new Vector2(-12, 0);
        var handle = Image("Drag handle", handleArea, Vector2.zero, new Vector2(24, 32), new Color(1, .57f, .16f));
        handle.pivot = new Vector2(.5f, .5f);
        handle.sizeDelta = new Vector2(24, -8);
        slider = area.GetComponent<Slider>();
        slider.minValue = 0; slider.maxValue = 1; slider.wholeNumbers = false;
        slider.fillRect = fill; slider.handleRect = handle; slider.targetGraphic = handle.GetComponent<Image>();
        slider.direction = Slider.Direction.LeftToRight;
        slider.SetValueWithoutNotify(AudioListener.volume);
        slider.onValueChanged.AddListener(SetMasterVolume);
        RefreshPercentage();
    }

    public void SetMasterVolume(float value)
    {
        AudioListener.volume = Mathf.Clamp01(value);
        PlayerPrefs.SetFloat(VolumeKey, AudioListener.volume);
        changed = true;
        RefreshPercentage();
    }

    private void Update()
    {
        if (slider == null) return;
        if (PartyDeveloperTools.Visible)
        {
            slider.SetValueWithoutNotify(AudioListener.volume);
            RefreshPercentage();
        }
        else if (wasVisible) Save();
        wasVisible = PartyDeveloperTools.Visible;
    }

    private void RefreshPercentage()
    {
        if (percentage != null) percentage.text = Mathf.RoundToInt(AudioListener.volume * 100) + "%";
    }

    private void Save() { if (changed) { PlayerPrefs.Save(); changed = false; } }
    private void OnApplicationPause(bool paused) { if (paused) Save(); }
    private void OnApplicationQuit() => Save();
    private void OnDestroy() => Save();

    private static RectTransform Image(string name, Transform parent, Vector2 position, Vector2 size, Color color)
    {
        var root = new GameObject(name, typeof(RectTransform), typeof(Image));
        var rect = root.GetComponent<RectTransform>(); rect.SetParent(parent, false);
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0, 1);
        rect.anchoredPosition = position; rect.sizeDelta = size;
        root.GetComponent<Image>().color = color;
        return rect;
    }

    private static TMP_Text Label(string name, Transform parent, string value, Vector2 position, Vector2 size, float fontSize, TMP_FontAsset font)
    {
        var root = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI));
        var rect = root.GetComponent<RectTransform>(); rect.SetParent(parent, false);
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0, 1);
        rect.anchoredPosition = position; rect.sizeDelta = size;
        var text = root.GetComponent<TMP_Text>(); text.font = font; text.text = value; text.fontSize = fontSize;
        text.color = new Color(.14f, .18f, .22f); text.raycastTarget = false;
        return text;
    }
}
