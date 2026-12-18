using Kettle;
using Kettle.Hosting;

namespace Bards.Host
{
    /// <summary>Installs Bards' glue after the engine and the editor, before the first scene.</summary>
    public sealed class BardsPlugin : IKettlePlugin
    {
        public void Install(EngineOptions o, KettleProject project)
        {
            // Bards' UI shaders drawn natively by Kettle.UI (the map's round edge, GlassPanel, the radial wheels)
            Kettle.Compat.UiShaderMap.Map("Bards/UI Map Circle", Kettle.Compat.UiShaderKind.CircleClip);
            Kettle.Compat.UiShaderMap.Map("Bards/UI Glass", Kettle.Compat.UiShaderKind.Glass);
            Kettle.Compat.UiShaderMap.Map("Bards/Overlay Line", Kettle.Compat.UiShaderKind.OverlayLine);
            Kettle.Compat.UiShaderMap.Map("Bards/Glass Line", Kettle.Compat.UiShaderKind.GlassLine);
            Kettle.Compat.UiShaderMap.CircleClipGlobal = "_BardsMapCircle";
            Kettle.Compat.UiShaderMap.GlassReadyGlobal = "_BardsGlassReady";
            Kettle.Compat.UiShaderMap.GlassLookGlobal = "_BardsGlassLook";
            Kettle.Compat.UiShaderMap.GlassShapeGlobal = "_BardsGlassShape";
            BardsWorld.Install();
            BardsSession.Install();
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
