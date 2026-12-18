using UnityEngine;

/// <summary>Walks its object back and forth along x and hops, from a MovementTuning asset: game code that changes the
/// live transform every frame, so the authored values (the scene file) and the live ones differ.</summary>
public class Mover : MonoBehaviour
{
    public MovementTuning tuning;
    Vector3 start;

    void Start() => start = transform.position;

    void Update()
    {
        if (tuning == null) return;
        float t = Time.time * tuning.speed;
        float x = Mathf.PingPong(t, tuning.distance * 2f) - tuning.distance;
        float y = Mathf.Abs(Mathf.Sin(t * 2f)) * tuning.jumpHeight;
        transform.position = start + new Vector3(x, y, 0f);
    }
}
