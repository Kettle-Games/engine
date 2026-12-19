using System.Numerics;
using Kettle;

namespace Meadow;

/// <summary>Walks toward its target and turns back when it gets there.</summary>
public sealed class Walker : Behaviour
{
    public float speed = 2;
    public Entity target;
    Vector3 home;
    bool returning;

    protected override void Start() => home = transform.position;

    protected override void Update()
    {
        var goal = returning || target == null ? home : target.transform.position;
        var to = goal - transform.position;
        to.Y = 0;
        float step = speed * Time.deltaTime;
        if (to.Length() <= step) { transform.position = new Vector3(goal.X, transform.position.Y, goal.Z); returning = !returning; return; }
        transform.position += Vector3.Normalize(to) * step;
    }
}

public sealed class MeadowGame : Game
{
    public override void OnSceneLoaded(LiveScene scene) => Log.Info($"Meadow: {scene.name} loaded with {scene.Count} objects");
}
