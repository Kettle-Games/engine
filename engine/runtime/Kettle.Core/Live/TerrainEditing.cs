namespace Kettle.Terrain;

/// <summary>
/// The running copies of terrain files, as the kernel's brush commands change them (the Terrain module's system
/// implements it). The kernel writes the file and History; this keeps what the game shows in step: a stroke being
/// drawn shows dab by dab (<see cref="Begin"/>, <see cref="Dab"/>, <see cref="End"/>), then the file's own changes
/// follow (<see cref="Added"/>, <see cref="Removed"/>). Paths are relative to the project.
/// </summary>
public interface ITerrainEditing : IRuntimeSystem
{
    /// <summary>Whether a terrain file is loaded (a scene uses it): only then do brushes show live.</summary>
    bool Loaded(string path);

    /// <summary>The ground's height (metres above the terrain's corner) at terrain-local x, z; NaN if not loaded.</summary>
    float Height(string path, float x, float z);

    /// <summary>Starts drawing a stroke live, into <paramref name="layer"/> (made if missing). The stroke is kept by
    /// reference: <see cref="Dab"/> adds to it. False when the terrain isn't loaded.</summary>
    bool Begin(string path, string layer, TerrainStroke stroke);

    /// <summary>One more dab on the stroke being drawn, shown at once. Allocates nothing (past the stroke's own list
    /// growing).</summary>
    void Dab(TerrainDab dab);

    /// <summary>Ends the stroke being drawn. Kept: it stays as drawn until the file's own <see cref="Added"/> for it
    /// arrives (or <see cref="PutBackForNow"/> for one made for now). Not kept: it is taken back.</summary>
    void End(bool keep);

    /// <summary>The file has a new stroke at <paramref name="index"/> of <paramref name="layer"/> (a command, undo,
    /// redo, a peer's). For now (Live edit off while running): the running copy only, until Stop or Play.</summary>
    void Added(string path, string layer, int index, TerrainStroke stroke, bool forNow);

    /// <summary>The file lost the stroke at <paramref name="index"/> of <paramref name="layer"/>.</summary>
    void Removed(string path, string layer, int index, bool forNow);

    /// <summary>The file changed in a way strokes don't describe (a paint layer or detail map added): read it again.</summary>
    void Reload(string path);

    /// <summary>The prop kinds scatter strokes can place (the loaded prop fields'; the woods generator picks from them).</summary>
    IEnumerable<string> PropKinds => [];

    /// <summary>A road mask's red at a terrain-local point (0..1, the distance to the nearest road over the mask's span);
    /// NaN if it can't be read.</summary>
    float RoadMaskAt(string terrainPath, string maskPath, float x, float z) => float.NaN;
}
