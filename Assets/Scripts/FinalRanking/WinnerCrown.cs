using UnityEngine;

public sealed class WinnerCrown : MonoBehaviour
{
    public float rotationSpeed = 58, hoverHeight = .09f, flashSpeed = 3;
    public Renderer[] jewels;
    public Light glow;

    Vector3 origin, initialHeadPosition;
    Transform player, head;
    MaterialPropertyBlock properties;

    void Start()
    {
        origin = transform.localPosition;
        properties = new MaterialPropertyBlock();
        player = transform.parent;
        if (player == null) return;

        foreach (var animator in player.GetComponentsInChildren<Animator>(true))
        {
            if (!animator.isHuman) continue;
            head = animator.GetBoneTransform(HumanBodyBones.Head);
            if (head != null) break;
        }
        // The party characters also support a generic rig with a named Head bone.
        if (head == null)
        {
            foreach (var bone in player.GetComponentsInChildren<Transform>(true))
            {
                if (!string.Equals(bone.name, "Head", System.StringComparison.OrdinalIgnoreCase)) continue;
                head = bone;
                break;
            }
        }
        if (head != null) initialHeadPosition = player.InverseTransformPoint(head.position);
    }

    void LateUpdate()
    {
        // Read the animated pose after the Animator has moved the head. Keep the
        // original clearance and crown scale without inheriting bone rotation/scale.
        Vector3 headOffset = player != null && head != null
            ? player.InverseTransformPoint(head.position) - initialHeadPosition
            : Vector3.zero;
        transform.localPosition = origin + headOffset
            + Vector3.up * (Mathf.Sin(Time.unscaledTime * 2) * hoverHeight);
        transform.localRotation = Quaternion.Euler(0, Time.unscaledTime * rotationSpeed, 0);

        float pulse = .5f + .5f * Mathf.Sin(Time.unscaledTime * flashSpeed);
        if (glow != null) glow.intensity = 1.4f + pulse * 2;
        if (jewels == null) return;
        foreach (var jewel in jewels)
        {
            if (jewel == null) continue;
            jewel.GetPropertyBlock(properties);
            properties.SetColor("_EmissionColor", new Color(1, .72f, .15f) * (1 + pulse * 3));
            jewel.SetPropertyBlock(properties);
        }
    }
}
