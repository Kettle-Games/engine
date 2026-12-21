namespace Kettle;

/// <summary>A component that draws something and knows the box around it in its object's own space (a renderer).
/// Lets code that can't see the module (the kernel, the editor's checks with no renderer) frame, pick and box an
/// object: the box times the object's localToWorld matrix is where it is.</summary>
public interface ILocalBounds
{
    /// <summary>The box around what it draws, in its object's space; false when it has nothing to draw yet.</summary>
    bool TryLocalBounds(out Bounds local);
}
