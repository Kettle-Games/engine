using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>An example behaviour: turns its object. Change the speed in the editor's inspector, or edit this file
/// while the game runs: the change applies at once (hot reload).</summary>
public class Spinner : MonoBehaviour
{
    public float degreesPerSecond = 45f;
    public float bobHeight = 0.25f;

    Vector3 start;
    InputAction jump;

    void Start()
    {
        start = transform.position;
        // the project's input map (Assets/Input/Controls.inputactions, the "input" setting): hold Jump to spin faster
        jump = InputSystem.actions?.FindAction("Jump");
    }

    void Update()
    {
        float speed = jump != null && jump.IsPressed() ? degreesPerSecond * 4f : degreesPerSecond;
        transform.Rotate(0f, speed * Time.deltaTime, 0f);
        transform.position = start + Vector3.up * (Mathf.Sin(Time.time * 2f) * bobHeight);
    }
}
