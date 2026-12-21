using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Kettle.Shells;

namespace Kettle.Checks;

/// <summary>The shell contract (docs/Shells.md): a shell issues commands and reads the kernel (queries, selection, the
/// feed, the session), drives the viewport and draws with the UI widgets, and nothing else. This reads each shell
/// assembly's metadata (every type and member it references) and fails on a reference past the kernel that isn't in
/// <c>shells/past-the-kernel.txt</c>, the list of today's known exceptions, each with its reason. An entry nothing
/// uses any more fails too, so the list only shrinks. A new shell (one copied from shells/Template) starts with none.</summary>
static class ShellContractChecks
{
    /// <summary>Kernel members that change things without a command line (no undo entry, no share, no record): a
    /// shell sends the command instead (<c>select</c>, <c>undo</c>, <c>save</c> …).</summary>
    static readonly HashSet<string> KernelWrites = new(StringComparer.Ordinal)
    {
        "Kettle.Kernel.Kernel::Do", "Kettle.Kernel.Kernel::ApplyShared", "Kettle.Kernel.Kernel::BeginGroup",
        "Kettle.Kernel.Kernel::EndGroup", "Kettle.Kernel.Kernel::CancelGroup", "Kettle.Kernel.Kernel::RunHere",
        "Kettle.Kernel.Kernel::SaveFiles", "Kettle.Kernel.Kernel::Save", "Kettle.Kernel.Kernel::Undo",
        "Kettle.Kernel.Kernel::Redo", "Kettle.Kernel.Kernel::Checkpoint", "Kettle.Kernel.Kernel::Back",
        "Kettle.Kernel.Kernel::Revert", "Kettle.Kernel.Kernel::Select", "Kettle.Kernel.Kernel::Hover",
        "Kettle.Kernel.Kernel::Point", "Kettle.Kernel.Kernel::Drain", "Kettle.Kernel.Kernel::set_Through",
        "Kettle.Kernel.Kernel::Through", "Kettle.Kernel.Kernel::set_Recorder", "Kettle.Kernel.Kernel::Recorder",
    };

    /// <summary>Kettle.Core types a shell may read: values, the saved scene's data (as queries return it), the
    /// project's settings, type information, the log, and the terrain brush's parameters.</summary>
    static readonly HashSet<string> CoreReads = new(StringComparer.Ordinal)
    {
        "Kettle.Color", "Kettle.Euler", "Kettle.ObjectId", "Kettle.Bounds", "Kettle.Value", "Kettle.ValueKind",
        "Kettle.Log", "Kettle.Project", "Kettle.ScatterSetting", "Kettle.SceneData", "Kettle.ObjectData",
        "Kettle.ComponentData", "Kettle.ComponentList", "Kettle.ComponentTypes", "Kettle.ComponentType",
        "Kettle.SceneFormat", "Kettle.SceneFormat+ReadReport", "Kettle.KettleInfo",
    };

    /// <summary>Members of those types that write (the saved scene is changed with commands, never in place).</summary>
    static bool CoreWrite(string type, string member) =>
        type is "Kettle.SceneData" or "Kettle.ObjectData" or "Kettle.ComponentData" or "Kettle.ComponentList"
        && (member.StartsWith("set_", StringComparison.Ordinal) || member is "Set" or "Add" or "Remove" or "RemoveAll"
            or "RemoveAt" or "RemoveLeaf" or "Insert" or "Clear" or "Move" or "Reparent" or "Rename" or "SetActive");

    /// <summary>The viewport: where the shell's view looks from.</summary>
    static readonly HashSet<string> Viewport = new(StringComparer.Ordinal)
    {
        "Kettle.Render.SceneRenderer::SetView", "Kettle.Render.SceneRenderer::SetCamera",
        "Kettle.Render.SceneRenderer::UseSceneCamera", "Kettle.Render.SceneRenderer::get_Width",
        "Kettle.Render.SceneRenderer::get_Height", "Kettle.Render.SceneRenderer::get_SceneViewCamera",
        // the overlay: a look drawn in the editor's view only, a drawn box and a scene camera's view, by id
        "Kettle.Render.SceneRenderer::LookOf", "Kettle.Render.SceneRenderer::DrawInView",
        "Kettle.Render.SceneRenderer::TryBounds", "Kettle.Render.SceneRenderer::TryCameraView",
    };

    /// <summary>System members that write files or reach into objects by reflection.</summary>
    static bool SystemWrite(string type, string member) =>
        type is "System.IO.File" && (member.StartsWith("Write", StringComparison.Ordinal) || member.StartsWith("Append", StringComparison.Ordinal)
                                     || member is "Delete" or "Move" or "Copy" or "Create" or "Replace" or "Open" or "OpenWrite")
        || type is "System.IO.Directory" && member is "CreateDirectory" or "Delete" or "Move"
        || type is "System.IO.FileStream" && member == ".ctor"
        || type is "System.Reflection.FieldInfo" or "System.Reflection.PropertyInfo" && member == "SetValue"
        || type is "System.Reflection.MethodBase" or "System.Reflection.MethodInfo" && member == "Invoke";

    /// <summary>Why a reference is past the kernel, or null when the contract allows it.</summary>
    internal static string Past(string assembly, string type, string member)
    {
        string full = member == null ? type : type + "::" + member;
        switch (assembly)
        {
            case "Kettle.UI": case "Kettle.Shell": return null;   // the UI widgets, and the shells' own toolkit
            case "Kettle.Kernel":
                return KernelWrites.Contains(full) ? "changes the kernel without a command" : null;
            case "Kettle.Core":
                if (type.StartsWith("Kettle.Terrain.", StringComparison.Ordinal)) return null;   // the brush's parameters
                if (!CoreReads.Contains(type)) return "the running game or the runtime";
                return member != null && CoreWrite(type, member) ? "writes scene data in place" : null;
            case "Kettle.Render":
                if (type == "Kettle.Render.SceneRenderer" && (member == null || Viewport.Contains(full))) return null;
                if (type == "Kettle.Render.ViewLook") return null;   // the overlay's look (a handle: no mesh or material in reach)
                return "the renderer beyond the viewport";
            default:
                if (assembly.StartsWith("Kettle", StringComparison.Ordinal)) return "a module or platform layer under the kernel";
                return member != null && SystemWrite(type, member) ? "writes files or objects behind the kernel's back" : null;
        }
    }

    /// <summary>Every Kettle and System type and member an assembly references: (assembly, type, member or null).</summary>
    internal static IEnumerable<(string Assembly, string Type, string Member)> References(string dll)
    {
        using var pe = new PEReader(File.OpenRead(dll));
        var md = pe.GetMetadataReader();
        string Scope(TypeReference t) => t.ResolutionScope.Kind switch
        {
            HandleKind.AssemblyReference => md.GetString(md.GetAssemblyReference((AssemblyReferenceHandle)t.ResolutionScope).Name),
            HandleKind.TypeReference => Scope(md.GetTypeReference((TypeReferenceHandle)t.ResolutionScope)),
            _ => null,
        };
        string Name(TypeReference t) => t.ResolutionScope.Kind == HandleKind.TypeReference
            ? Name(md.GetTypeReference((TypeReferenceHandle)t.ResolutionScope)) + "+" + md.GetString(t.Name)
            : md.GetString(t.Namespace) + "." + md.GetString(t.Name);
        var found = new List<(string, string, string)>();
        foreach (var h in md.TypeReferences)
        {
            var t = md.GetTypeReference(h);
            if (Scope(t) is { } a) found.Add((a, Name(t), null));
        }
        foreach (var h in md.MemberReferences)
        {
            var m = md.GetMemberReference(h);
            if (m.Parent.Kind != HandleKind.TypeReference) continue;   // generic instantiations: their type is listed above
            var t = md.GetTypeReference((TypeReferenceHandle)m.Parent);
            if (Scope(t) is { } a) found.Add((a, Name(t), md.GetString(m.Name)));
        }
        return found.Distinct();
    }

    /// <summary>The known exceptions: "Assembly.dll  Kettle.Type[::Member]  # why" lines.</summary>
    internal static List<(string Dll, string What, string Line)> Exceptions(string file)
    {
        var list = new List<(string, string, string)>();
        foreach (var raw in File.ReadAllLines(file))
        {
            string line = raw.Trim();
            int hash = line.IndexOf('#');
            string body = (hash >= 0 ? line[..hash] : line).Trim();
            if (body.Length == 0) continue;
            var parts = body.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            Expect.That(parts.Length == 2, $"{Path.GetFileName(file)}: \"{raw}\" should be an assembly and a type or member");
            list.Add((parts[0], parts[1], raw));
        }
        return list;
    }

    /// <summary>The shell assemblies: every Kettle.Shell*.dll beside the checks (each shell project is referenced).</summary>
    internal static string[] ShellAssemblies() =>
        Directory.GetFiles(AppContext.BaseDirectory, "Kettle.Shell*.dll").Order(StringComparer.Ordinal).ToArray();

    [Check("shell-contract", Order = 3)]
    static void Contract()
    {
        string listFile = Paths.Of("shells/past-the-kernel.txt");
        var known = Exceptions(listFile);
        var used = new HashSet<(string, string)>();
        var problems = new List<string>();
        var dlls = ShellAssemblies();
        Expect.That(dlls.Any(d => d.EndsWith("Kettle.Shell.Studio.dll")) && dlls.Any(d => d.EndsWith("Kettle.Shell.Template.dll")),
                    "the shells are all here: " + string.Join(", ", dlls.Select(Path.GetFileName)));
        // every shell is found, nothing lists them: one IShell per shell assembly, named by its class
        var names = ShellCatalog.Names.ToList();
        Expect.That(names.Count == dlls.Length - 1 && names.Contains("studio") && names.Contains("level") && names.Contains("template"),
                    $"the catalog finds every shell ({string.Join(", ", names)}) in {dlls.Length - 1} shell assemblies");
        int refs = 0;
        foreach (var dll in dlls)
        {
            string name = Path.GetFileName(dll);
            foreach (var (asm, type, member) in References(dll))
            {
                refs++;
                if (Past(asm, type, member) is not { } why) continue;
                string full = member == null ? type : type + "::" + member;
                var hit = known.FirstOrDefault(k => k.Dll == name && (k.What == type || k.What == full));
                if (hit.Dll != null) { used.Add((hit.Dll, hit.What)); continue; }
                problems.Add($"{name} uses {full} ({asm}): {why}");
            }
        }
        foreach (var k in known)
            if (!used.Contains((k.Dll, k.What)))
                problems.Add($"past-the-kernel.txt lists {k.Dll} {k.What}, which nothing uses any more: take it off the list");
        Expect.That(problems.Count == 0, $"shells reach past the kernel ({problems.Count}); send a command or read the kernel instead (docs/Shells.md), " +
                                         "or, for a reason that can't wait, add it to shells/past-the-kernel.txt with that reason:\n  " + string.Join("\n  ", problems.Distinct()));
        Note.Add($"{dlls.Length} shell assemblies, {refs} references; {known.Count} known exceptions, " +
                   string.Join(", ", dlls.Select(d => $"{Path.GetFileNameWithoutExtension(d)} {known.Count(k => k.Dll == Path.GetFileName(d))}")));

        // the rule itself: a made-up shell reaching into the game, the GPU or the kernel's insides is caught
        Expect.That(Past("Kettle.Core", "Kettle.Entity", "get_transform") != null, "the running game's objects are past the kernel");
        Expect.That(Past("Kettle.Core", "Kettle.ObjectData", "set_Name") != null, "writing scene data in place is past the kernel");
        Expect.That(Past("Kettle.Kernel", "Kettle.Kernel.Kernel", "Do") != null, "Kernel.Do skips the command line");
        Expect.That(Past("Kettle.Platform", "Kettle.Platform.GpuDevice", "WritePng") != null, "the platform layer is past the kernel");
        Expect.That(Past("System.Runtime", "System.IO.File", "WriteAllText") != null, "writing files is past the kernel");
        Expect.That(Past("Kettle.Kernel", "Kettle.Kernel.Kernel", "Run") == null && Past("Kettle.Core", "Kettle.SceneData", "Get") == null
                    && Past("Kettle.Render", "Kettle.Render.SceneRenderer", "SetView") == null && Past("Kettle.UI", "Kettle.UI.UiCanvas", "Text") == null,
                    "commands, queries, the viewport and the widgets are within it");
    }
}
