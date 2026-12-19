using UnityEngine;

/// <summary>Turns its object to face a target in the scene: a scene reference (object → object) for the inspector and
/// set-ref tests.</summary>
public class Facing : MonoBehaviour
{
    public Transform target;

    void LateUpdate()
    {
        if (target == null) return;
        var to = target.position - transform.position;
        to.y = 0f;
        if (to.sqrMagnitude > 1e-4f) transform.rotation = Quaternion.LookRotation(to);
    }
}
