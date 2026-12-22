using Kettle.Unity.Import;

namespace Kettle.Checks;

/// <summary>Bards' port.json reads: its name, the scripts it drops, its replacements and shader map.</summary>
static class BardsPortReadsChecks
{
    [Check("port-bards-reads", Order = 46)]
    static void Reads()
    {
        var bards = PortPlan.Load(BardsPort.Dir);
        Expect.That(bards.Name == "Bards" && bards.Drop.Count > 0 && bards.Replacements.Count > 0 && bards.ShaderMap != null, $"Bards' port reads: {bards.Name}, {bards.Drop.Count} dropped, {bards.Replacements.Count} replacements");
        Note.Add($"Bards' port: {bards.Replacements.Count} replacements, sources {string.Join(", ", bards.Sources)}");
    }
}
