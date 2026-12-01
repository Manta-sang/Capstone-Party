using UnityEngine;
using UnityEngine.Rendering;

// Local presentation only: no collisions, network objects or gameplay state.
public sealed class QteRaceVfx : MonoBehaviour
{
    private ParticleSystem dust, wind, impact, confetti;
    private Material softMaterial, paperMaterial;
    private Texture2D softTexture;
    private Transform runner;
    private Camera view;
    private bool boosting, finished;
    private float nextWind, nextDust, edgeAlpha;
    private static readonly Color[] PaperColors = {
        new Color(1f,.73f,.23f), new Color(.25f,.84f,.7f),
        new Color(.94f,.38f,.48f), new Color(.38f,.67f,1f)
    };

    private void Awake()
    {
        softTexture = new Texture2D(32, 32, TextureFormat.RGBA32, false);
        softTexture.name = "QTE soft particle";
        softTexture.wrapMode = TextureWrapMode.Clamp;
        var pixels = new Color[32 * 32];
        for (int y = 0; y < 32; y++)
        for (int x = 0; x < 32; x++)
        {
            float radius = new Vector2((x - 15.5f) / 15.5f, (y - 15.5f) / 15.5f).magnitude;
            float alpha = Mathf.Clamp01(1f - radius);
            pixels[y * 32 + x] = new Color(1, 1, 1, alpha * alpha);
        }
        softTexture.SetPixels(pixels);
        softTexture.Apply(false, true);
        Shader shader = Shader.Find("Particles/Standard Unlit");
        if (shader == null) shader = Shader.Find("Legacy Shaders/Particles/Alpha Blended");
        if (shader == null) shader = Shader.Find("Sprites/Default");
        if (shader == null) { enabled = false; return; }
        softMaterial = MakeMaterial(shader, softTexture);
        paperMaterial = MakeMaterial(shader, Texture2D.whiteTexture);
        dust = MakeSystem("QTE dust", softMaterial, 96, false);
        wind = MakeSystem("QTE boost wind", softMaterial, 64, true);
        impact = MakeSystem("QTE hurdle contact", softMaterial, 32, true);
        confetti = MakeSystem("QTE finish confetti", paperMaterial, 100, false);
        var gravity = confetti.main;
        gravity.gravityModifier = .38f;
    }

    private Material MakeMaterial(Shader shader, Texture texture)
    {
        var material = new Material(shader) { name = "QTE VFX " + texture.name };
        material.mainTexture = texture;
        if (material.HasProperty("_Mode")) material.SetFloat("_Mode", 2);
        material.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
        material.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
        material.SetInt("_ZWrite", 0);
        material.EnableKeyword("_ALPHABLEND_ON");
        material.renderQueue = 3000;
        return material;
    }

    private ParticleSystem MakeSystem(string label, Material material, int capacity, bool stretched)
    {
        var root = new GameObject(label);
        root.transform.SetParent(transform, false);
        var ps = root.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = ps.main;
        main.playOnAwake = false;
        main.loop = true;
        main.duration = 1;
        main.maxParticles = capacity;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.startSpeed = 0;
        main.startLifetime = .4f;
        var emission = ps.emission; emission.enabled = false;
        var shape = ps.shape; shape.enabled = false;
        var color = ps.colorOverLifetime; color.enabled = true;
        var gradient = new Gradient();
        gradient.SetKeys(new[] { new GradientColorKey(Color.white, 0), new GradientColorKey(Color.white, 1) },
            new[] { new GradientAlphaKey(0, 0), new GradientAlphaKey(1, .08f), new GradientAlphaKey(0, 1) });
        color.color = gradient;
        var renderer = ps.GetComponent<ParticleSystemRenderer>();
        renderer.sharedMaterial = material;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        renderer.renderMode = stretched ? ParticleSystemRenderMode.Stretch : ParticleSystemRenderMode.Billboard;
        renderer.lengthScale = 1.6f;
        renderer.velocityScale = .08f;
        ps.Play();
        return ps;
    }

    public void SetRunner(Transform target, Camera camera, bool running, bool boosted, bool airborne)
    {
        runner = target;
        view = camera;
        boosting = running && boosted && !finished;
        if (!enabled || runner == null || dust == null) return;
        if (boosting && Time.time >= nextWind)
        {
            nextWind = Time.time + .055f;
            for (int side = -1; side <= 1; side += 2)
                Emit(wind, runner.position + runner.right * side * .47f + Vector3.up * .35f,
                    -runner.forward * 3f + Vector3.up * .2f, new Color(.76f,.94f,1,.34f), .06f, .28f);
        }
        if (boosting && !airborne && Time.time >= nextDust)
        {
            nextDust = Time.time + .14f;
            Dust(runner.position, 3, .55f);
        }
    }

    private void Update()
    {
        edgeAlpha = Mathf.MoveTowards(edgeAlpha, boosting ? .2f : 0, Time.unscaledDeltaTime * 1.3f);
    }

    public void Jump(Vector3 feet) { if (dust != null) Dust(feet, 9, .8f); }
    public void Land(Vector3 feet) { if (dust != null) Dust(feet, 15, 1.35f); }
    public void Hit(Vector3 feet, Vector3 forward)
    {
        if (impact == null) return;
        boosting = false;
        Dust(feet, 16, 1.1f);
        for (int i = 0; i < 10; i++)
        {
            Vector3 velocity = Random.insideUnitSphere * 1.5f;
            velocity.y = Mathf.Abs(velocity.y) + .3f;
            Emit(impact, feet + forward * .4f + Vector3.up * .6f, velocity,
                new Color(1,.83f,.5f,.8f), .055f, .24f);
        }
    }
    public void Finish(Vector3 position, Vector3 right)
    {
        if (finished || confetti == null) return;
        finished = true;
        boosting = false;
        for (int side = -1; side <= 1; side += 2)
        for (int i = 0; i < 40; i++)
        {
            var p = new ParticleSystem.EmitParams {
                position = position + right * side * 2.8f + Vector3.up * .35f,
                velocity = Vector3.up * Random.Range(3.5f, 5.5f) - right * side * Random.Range(.6f, 2f)
                    + Random.insideUnitSphere * .7f,
                startColor = PaperColors[i % PaperColors.Length],
                startSize3D = new Vector3(.07f, .13f, .07f),
                startLifetime = Random.Range(1.5f, 2.5f), rotation = Random.Range(0, 360),
                angularVelocity = Random.Range(-180, 180)
            };
            confetti.Emit(p, 1);
        }
    }

    private void Dust(Vector3 feet, int count, float speed)
    {
        for (int i = 0; i < count; i++)
        {
            Vector2 direction = Random.insideUnitCircle;
            Emit(dust, feet + new Vector3(direction.x * .2f, .08f, direction.y * .2f),
                new Vector3(direction.x * speed, Random.Range(.15f, .45f), direction.y * speed),
                new Color(.85f,.72f,.56f,.4f), Random.Range(.18f,.32f), Random.Range(.3f,.5f));
        }
    }
    private static void Emit(ParticleSystem ps, Vector3 position, Vector3 velocity, Color color, float size, float life)
    {
        var p = new ParticleSystem.EmitParams {
            position = position, velocity = velocity, startColor = color,
            startSize = size, startLifetime = life
        };
        ps.Emit(p, 1);
    }

    private void OnGUI()
    {
        if (edgeAlpha < .005f || view == null || Event.current.type != EventType.Repaint) return;
        // Only the outer 12% of the camera viewport; the runner and arrow HUD stay clear.
        Color oldColor = GUI.color;
        Matrix4x4 oldMatrix = GUI.matrix;
        Rect viewport = view.pixelRect;
        float top = Screen.height - viewport.yMax;
        for (int side = -1; side <= 1; side += 2)
        for (int i = 0; i < 7; i++)
        {
            float phase = Mathf.Repeat(Time.unscaledTime * (1.1f + i * .08f) + i * .137f, 1);
            float x = viewport.x + viewport.width * (side < 0 ? .035f + i % 3 * .035f : .965f - i % 3 * .035f);
            float y = top + viewport.height * (.16f + phase * .65f);
            GUI.color = new Color(.8f,.94f,1, edgeAlpha * Mathf.Sin(phase * Mathf.PI));
            GUIUtility.RotateAroundPivot(side * 20, new Vector2(x,y));
            GUI.DrawTexture(new Rect(x,y,Mathf.Max(1,viewport.width / 1100),viewport.height * .055f),Texture2D.whiteTexture);
            GUI.matrix = oldMatrix;
        }
        GUI.color = oldColor;
    }

    private void OnDestroy()
    {
        if (softMaterial != null) Destroy(softMaterial);
        if (paperMaterial != null) Destroy(paperMaterial);
        if (softTexture != null) Destroy(softTexture);
    }
}
