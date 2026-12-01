using UnityEngine;
using UnityEngine.Rendering;

[RequireComponent(typeof(Camera))]
public sealed class PushCameraShake : MonoBehaviour
{
    private Camera view;
    private float startedAt = -1f;
    private const float Duration = .24f;
    private Vector3 restingPosition;
    private Quaternion restingRotation;
    private bool applied;

    public static void Play()
    {
        var camera = Camera.main;
        if (camera == null) return;
        var shake = camera.GetComponent<PushCameraShake>();
        if (shake == null) shake = camera.gameObject.AddComponent<PushCameraShake>();
        shake.startedAt = Time.unscaledTime;
    }

    private void OnEnable()
    {
        view = GetComponent<Camera>();
        RenderPipelineManager.beginCameraRendering += BeginRendering;
        RenderPipelineManager.endCameraRendering += EndRendering;
    }

    private void OnPreCull() => ApplyOffset();
    private void OnPostRender() => Restore();
    private void BeginRendering(ScriptableRenderContext context, Camera camera)
    {
        if (camera == view) ApplyOffset();
    }
    private void EndRendering(ScriptableRenderContext context, Camera camera)
    {
        if (camera == view) Restore();
    }

    private void ApplyOffset()
    {
        float age = Time.unscaledTime - startedAt;
        if (applied || startedAt < 0 || age >= Duration) return;
        float envelope = Mathf.Pow(1f - age / Duration, 2);
        restingPosition = transform.position;
        restingRotation = transform.rotation;
        Vector3 offset = new Vector3(Mathf.Sin(age * 92f), Mathf.Sin(age * 117f + .7f) * .55f, 0) * (.10f * envelope);
        transform.position += restingRotation * offset;
        transform.rotation *= Quaternion.Euler(0, 0, Mathf.Sin(age * 80f) * .65f * envelope);
        applied = true;
    }

    private void Restore()
    {
        if (!applied) return;
        transform.SetPositionAndRotation(restingPosition, restingRotation);
        applied = false;
    }

    private void OnDisable()
    {
        Restore();
        RenderPipelineManager.beginCameraRendering -= BeginRendering;
        RenderPipelineManager.endCameraRendering -= EndRendering;
    }
}
