using Kettle;

namespace Kettle.Hosting
{
    /// <summary>A project's own engine-side code (editor panels, world tools, checks), in an assembly the project lists
    /// under "plugins". Every public type implementing this, with a parameterless constructor, is made once and
    /// installed after the engine and the editor, before the first scene loads.</summary>
    public interface IKettlePlugin
    {
        void Install(EngineOptions options, KettleProject project);
    }
}
