using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Kettle.Compat.Loading;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Kettle.Compat.Editing
{
    /// <summary>Runs editor commands from a JSON script at given frames (`--edit-script file.json`), for tests and for
    /// checking live editing headless:
    /// { "commands": [ { "f": 120, "do": "set", "asset": "Assets/…/Player Movement.asset", "field": "jumpHeight", "value": "3" },
    ///                 { "f": 121, "do": "save" }, { "f": 122, "do": "undo" }, { "f": 123, "do": "log", "asset": …, "field": … },
    ///                 { "f": 130, "do": "track", "component": "PlayerController" }, { "f": 200, "do": "report" } ] }
    /// "track" follows the height of the first object with that component (or the GameObject named by "object");
    /// "report" logs the highest and lowest height since then.</summary>
    public static class EditScript
    {
        sealed class Command { public int F; public string Do, Asset, Field, Value, Component, Object; }
        static readonly List<Command> commands = new List<Command>();
        static int next;
        static Transform tracked;
        static float minY, maxY;

        public static void Start(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                foreach (var c in doc.RootElement.GetProperty("commands").EnumerateArray())
                {
                    string S(string k) => c.TryGetProperty(k, out var v) ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText()) : null;
                    commands.Add(new Command
                    {
                        F = c.GetProperty("f").GetInt32(), Do = S("do"), Asset = S("asset"), Field = S("field"), Value = S("value"),
                        Component = S("component"), Object = S("object"),
                    });
                }
                commands.Sort((a, b) => a.F.CompareTo(b.F));
                PlayerLoop.EarlyUpdate += Tick;
                Log.Info($"edit script: {commands.Count} commands from {path}");
            }
            catch (Exception e) { Log.Exception(e, "edit script " + path); }
        }

        static void Tick()
        {
            if (tracked != null)
            {
                float y = tracked.position.y;
                if (y > maxY) maxY = y;
                if (y < minY) minY = y;
            }
            while (next < commands.Count && commands[next].F <= Time.frameCount) Run(commands[next++]);
        }

        static void Run(Command c)
        {
            try
            {
                switch (c.Do)
                {
                    case "set":
                    {
                        var o = AssetLoader.LoadMain(c.Asset, typeof(Object));
                        if (o == null) { Log.Warn($"edit script: no asset {c.Asset}"); return; }
                        if (EditCommands.Set(o, c.Field, c.Value)) Log.Info($"edit script: {o.name}.{c.Field} = {EditCommands.Get(o, c.Field)}");
                        break;
                    }
                    case "log":
                    {
                        var o = AssetLoader.LoadMain(c.Asset, typeof(Object));
                        Log.Info($"edit script: frame {Time.frameCount}: {o?.name}.{c.Field} is {(o != null ? EditCommands.Get(o, c.Field) : null)}");
                        break;
                    }
                    case "save": EditCommands.SaveAll(); break;
                    case "undo": Log.Info($"edit script: undo {(EditCommands.Undo() ? "done" : "(nothing)")}"); break;
                    case "redo": Log.Info($"edit script: redo {(EditCommands.Redo() ? "done" : "(nothing)")}"); break;
                    case "track":
                        tracked = Find(c);
                        if (tracked != null) { minY = maxY = tracked.position.y; Log.Info($"edit script: tracking '{tracked.name}' from y {maxY:0.000}"); }
                        else Log.Warn("edit script: nothing to track");
                        break;
                    case "report":
                        if (tracked != null) Log.Info($"edit script: frame {Time.frameCount}: '{tracked.name}' rose {maxY - minY:0.000} m (y {minY:0.000} .. {maxY:0.000})");
                        if (tracked != null) minY = maxY = tracked.position.y;
                        break;
                    default: Log.Warn($"edit script: unknown command '{c.Do}'"); break;
                }
            }
            catch (Exception e) { Log.Exception(e, "edit script " + c.Do); }
        }

        static Transform Find(Command c)
        {
            if (c.Object != null) return GameObject.Find(c.Object)?.transform;
            foreach (var mb in PlayerLoop.AllScripts)
            {
                if (mb == null || mb.GetType().Name != c.Component) continue;
                // a controller that moves a body elsewhere (Bards' PlayerController drives its Rigidbody): follow the body
                for (var t = mb.GetType(); t != null && t != typeof(MonoBehaviour); t = t.BaseType)
                    foreach (var f in t.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly))
                        if (f.FieldType == typeof(Rigidbody) && f.GetValue(mb) is Rigidbody rb && rb != null) return rb.transform;
                return mb.transform;
            }
            return null;
        }
    }
}
