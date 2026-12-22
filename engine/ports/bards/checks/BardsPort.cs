namespace Kettle.Checks;

/// <summary>Where Bards' port is (this repository): KETTLE_BARDS_PORT, else the folder these checks were built from,
/// else bards-kettle beside the engine's repository.</summary>
static class BardsPort
{
    public static string Dir => Paths.Game("KETTLE_BARDS_PORT", "bards-kettle")
        ?? throw new SkipCheck("no Bards port: set KETTLE_BARDS_PORT or clone Kettle-Games/bards-kettle beside the engine");

    /// <summary>A file in the port.</summary>
    public static string Of(string rel) => Path.Combine(Dir, rel);
}
