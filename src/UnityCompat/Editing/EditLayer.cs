using System;
using System.IO;
using Kettle.Compat.Loading;

namespace Kettle.Compat.Editing
{
    /// <summary>Starts live editing: the edit layer folder (`--edits dir`, default `edits/<project name>` in the working
    /// folder; `--edits none` turns it off), file watching (`--no-watch` turns it off) and an edit script if given.</summary>
    public static class EditLayer
    {
        public static void Init(EngineOptions o)
        {
            var db = AssetLoader.Db;
            if (db == null) return;
            string dir = null;
            o?.Extra.TryGetValue("edits", out dir);
            if (dir == null) dir = Path.Combine(Environment.CurrentDirectory, "edits", Path.GetFileName(db.ProjectRoot));
            if (dir != "none")
            {
                db.SetEditRoot(dir);
                int n = 0;
                foreach (var p in db.AssetPaths) if (db.IsEdited(p)) { n++; Log.Info($"edit layer: {p} is read from {Path.Combine(db.EditRoot, p)}"); }
                Log.Info($"edit layer: {db.EditRoot} ({n} edited file{(n == 1 ? "" : "s")})");
            }
            TerrainEdits.Install(o);
            if (o == null || !o.Extra.ContainsKey("no-watch")) LiveReload.Start();
            if (o != null && o.Extra.TryGetValue("edit-script", out var script)) EditScript.Start(script);
            Commands.WatchInbox(o != null && o.Extra.TryGetValue("inbox", out var inbox) ? inbox : Environment.GetEnvironmentVariable("KETTLE_INBOX"));
        }
    }
}
