using UnityEngine;

/// <summary>Tuning data in its own asset, as games keep it: the editor's inspector and commands edit the asset file.</summary>
[CreateAssetMenu(menuName = "Engine Tests/Movement Tuning")]
public class MovementTuning : ScriptableObject
{
    public float speed = 2f;
    public float distance = 3f;
    public float jumpHeight = 1.5f;
    public Color tint = new Color(0.3f, 0.6f, 0.9f, 1f);
}
