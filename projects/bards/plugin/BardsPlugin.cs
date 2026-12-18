using Kettle;
using Kettle.Hosting;

namespace Bards.Host
{
    /// <summary>Installs Bards' glue after the engine and the editor, before the first scene.</summary>
    public sealed class BardsPlugin : IKettlePlugin
    {
        public void Install(EngineOptions o, KettleProject project)
        {
            WorldRegen.Install(o);
            PlanEditor.Install(o);
            if (Kettle.Editor.EditorApp.Installed) BardsEditor.Install();
            XrQuality.Install();
#if KETTLE_STEAM
            // Host/Join through Steam lobbies and its relay when Steam is there; LAN room codes otherwise
            Unity.Services.Multiplayer.MultiplayerService.Rooms = new SteamRooms();
#endif
        }
    }
}
