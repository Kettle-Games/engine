using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Kettle.Kernel;
using Kettle.UI;

namespace Kettle.Shells.Studio;

using Rect = Kettle.UI.Rect;

/// <summary>The library (P, docs/EditorLook.md round 3): the project as a large window over the middle of the game.
/// Categories with counts and the top folders on the left, the assets as tiles (most used first) in the middle, and
/// an asset's own pane on the right once it's clicked; a prefab dragged out of it is placed where it's dropped.
/// Everything shown is listed once per change (a timeline step, a file added, the category or search changing),
/// never per frame.</summary>
public sealed partial class StudioShell
{
    sealed class LibAsset
    {
        public FileIndex.Entry E;
        public string Name, Id, Note, Folder, Short;
        public float ShortFor;
        public int Uses;
        public Icon Icon;
        public Color Tint;
    }

    static readonly (string label, string type)[] LibCategories =
    {
        ("Everything", null), ("Prefabs", "prefab"), ("Models", "model"), ("Materials", "material"), ("Profiles", "data"),
        ("Sounds and music", "audio"), ("Scripts", "script"), ("Scenes", "scene"),
    };
    static readonly string[] LibCategoryIds = LibCategories.Select(c => "library " + c.label).ToArray();
    static readonly Color[] LibTints =
    {
        Hex(0xC85A50), Hex(0xA0674A), Hex(0xB8884F), Hex(0x7BA860), Hex(0x8A6A50), Hex(0xD98A3E),
        Hex(0xC9A060), Hex(0x7A6A5E), Hex(0xA86A55), Hex(0x8E7A60), Hex(0x7E8C99), Hex(0xB04A5E),
        Hex(0x5E7298), Hex(0x7A5E98), Hex(0x5E8C7A),
    };
    static Color Hex(int rgb) => new(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, 1);

    readonly List<LibAsset> libAll = new();
    readonly List<LibAsset> libShown = new();
    readonly List<(string name, string id, int count)> libFolders = new();
    readonly string[] libCounts = new string[LibCategories.Length];
    int libSeen = -1, libFileCount = -1;
    string libSceneSeen;
    /// <summary>The library's category (an index into its list), or -1 while a folder is chosen.</summary>
    public int LibraryCategory = 1;
    /// <summary>The top folder the library shows (with <see cref="LibraryCategory"/> -1).</summary>
    public string LibraryFolder;
    public bool LibraryList;
    string libQuery = "", libShownFor, libShownTitle, libSearchHint;
    int libShownCategory = -2, libShownStamp = -1, libStamp;
    string libShownFolder;

    // the asset being edited, in the pane on the right
    /// <summary>The asset open in the library's pane (its path), or null.</summary>
    public string LibraryAsset;
    string paneFor, paneTitle, paneWhere, paneUsedBy, paneNote;
    int paneStamp = -1;
    readonly List<(ObjectId id, string label, string widget)> paneChips = new();
    /// <summary>The pane's lines; an editable one has the widget id it draws with and the line `file set` sends before
    /// the typed value.</summary>
    readonly List<(string label, string value, bool heading, string id, string set)> paneLines = new();
    /// <summary>The pane's lists and nested classes, by their line's id: each opens large.</summary>
    readonly Dictionary<string, FieldModel> paneRoom = new();

    // a press on a tile, and the asset being placed
    LibAsset libPressed, placing;
    Vector2 libPressAt;
    string placingBar, placingReadout;
    Vector3 placingAt = new(float.NaN);
    bool placingOnGround;

    /// <summary>The asset being dragged into the world (its path), or null.</summary>
    public string Placing => placing?.E.Path;

    void RefreshLibrary()
    {
        if (k.Workspace == null) return;
        int seen = k.History.Timeline.Count;
        int count = k.Workspace.Files.All is ICollection<FileIndex.Entry> all ? all.Count : -2;
        if (seen == libSeen && count == libFileCount && ReferenceEquals(libSceneSeen, k.ActiveScene) && count >= 0) return;
        libSeen = seen; libFileCount = count; libSceneSeen = k.ActiveScene;
        libStamp++;
        libSearchHint = $"Search everything in {k.Project?.Name ?? "the project"}...";

        // how often each prefab is used: objects in the open scene named as it ("Lamp", "Lamp2" …)
        var names = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (k.ActiveScene != null)
            foreach (var o in k.Scene.DepthFirst()) { string n = Stem(o.Name); names[n] = names.GetValueOrDefault(n) + 1; }
        libAll.Clear();
        var counts = new int[LibCategories.Length];
        var folders = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in k.Workspace.Files.All)
        {
            if (f.Path == null) continue;
            string file = f.Path[(f.Path.LastIndexOf('/') + 1)..];
            string name = Bare(file);
            if (f.Type is not ("prefab" or "material" or "data" or "scene")) name = Path.GetFileNameWithoutExtension(file);
            if (f.Type == "prefab") name = PrefabName(f.Path, name);
            int slash = f.Path.IndexOf('/');
            string folder = slash < 0 ? "" : f.Path[..slash];
            var a = new LibAsset { E = f, Name = name, Id = "asset " + f.Path, Folder = folder, Icon = IconOfFile(f.Type) };
            a.Tint = LibTints[(int)((uint)StableHash(name) % (uint)LibTints.Length)];
            switch (f.Type)
            {
                case "prefab":
                    a.Uses = names.GetValueOrDefault(name);
                    a.Note = a.Uses > 0 ? $"used {a.Uses}×" : "not used";
                    break;
                case "scene":
                    a.Uses = k.Workspace.Scenes.TryGetValue(f.Path, out var doc) ? doc.Data.Count : 0;
                    a.Note = ReferenceEquals(f.Path, k.ActiveScene) || f.Path == k.ActiveScene ? "open" : a.Uses > 0 ? $"{a.Uses} objects" : "scene";
                    break;
                default: a.Note = KindWord(f.Type); break;
            }
            libAll.Add(a);
            counts[0]++;
            for (int i = 1; i < LibCategories.Length; i++) if (LibCategories[i].type == f.Type) counts[i]++;
            if (folder.Length > 0) folders[folder] = folders.GetValueOrDefault(folder) + 1;
        }
        libAll.Sort((a, b) => a.Uses != b.Uses ? b.Uses.CompareTo(a.Uses) : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        for (int i = 0; i < counts.Length; i++) libCounts[i] = counts[i].ToString("N0", CultureInfo.InvariantCulture);
        libFolders.Clear();
        foreach (var (folder, n) in folders) libFolders.Add((folder, "library folder " + folder, n));
    }

    readonly Dictionary<string, string> prefabNames = new();

    /// <summary>A prefab's own name (its root object's, "Pine" for pine.prefab.json), read once per file.</summary>
    string PrefabName(string path, string fallback)
    {
        if (prefabNames.TryGetValue(path, out var known)) return known;
        string name = fallback;
        try
        {
            using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(k.Workspace.Abs(path)));
            if (doc.RootElement.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String && n.GetString() is { Length: > 0 } s) name = s;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or CommandError) { }
        prefabNames[path] = name;
        return name;
    }

    /// <summary>A name without the number a copy gets ("Lamp2" → "Lamp", "Pine 3" → "Pine").</summary>
    static string Stem(string name)
    {
        string s = name.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9').TrimEnd();
        return s.Length == 0 ? name : s;
    }

    static int StableHash(string s) { int h = 17; foreach (char ch in s) h = h * 31 + char.ToLowerInvariant(ch); return h; }

    static Icon IconOfFile(string type) => type switch
    {
        "prefab" or "model" => Icon.Object,
        "material" => Icon.Sphere,
        "data" => Icon.Settings,
        "audio" => Icon.Sound,
        "script" or "shader" => Icon.Script,
        "scene" => Icon.Scene,
        "texture" => Icon.Material,
        "font" or "commands" => Icon.Script,
        _ => Icon.Script,
    };

    static string KindWord(string type) => type switch
    {
        "data" => "profile",
        "audio" => "sound",
        "commands" => "command list",
        null => "file",
        _ => type,
    };

    static string KindTitle(string type) => type switch
    {
        "prefab" => "Prefab", "model" => "Model", "material" => "Material", "data" => "Profile", "audio" => "Sound",
        "script" => "Script", "shader" => "Shader", "scene" => "Scene", "texture" => "Texture", "font" => "Font",
        "commands" => "Command list", _ => "File",
    };

    /// <summary>The assets in the chosen category or folder that match the search, most used first.</summary>
    void FilterLibrary(string query)
    {
        if (libShownStamp == libStamp && libShownCategory == LibraryCategory && libShownFolder == LibraryFolder && ReferenceEquals(libShownFor, query)) return;
        libShownStamp = libStamp; libShownCategory = LibraryCategory; libShownFolder = LibraryFolder; libShownFor = query;
        libShown.Clear();
        string type = LibraryCategory > 0 ? LibCategories[LibraryCategory].type : null;
        foreach (var a in libAll)
        {
            if (LibraryCategory < 0 ? !string.Equals(a.Folder, LibraryFolder, StringComparison.OrdinalIgnoreCase) : type != null && a.E.Type != type) continue;
            if (query.Length > 0 && !a.Name.Contains(query, StringComparison.OrdinalIgnoreCase) && !a.E.Path.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
            libShown.Add(a);
        }
        string what = LibraryCategory < 0 ? LibraryFolder : LibCategories[Math.Max(0, LibraryCategory)].label;
        string order = LibraryCategory == 4 ? "data your behaviours share" : "most used first";
        libShownTitle = query.Length > 0 ? $"{what} · {libShown.Count} matching \u201C{query}\u201D" : $"{what} · {libShown.Count} · {order}";
    }

    /// <summary>The library (P): over the middle of the game, the game dimmed behind it. While a prefab is dragged out
    /// of it, it steps aside for the placing. The console, Changes and History still open in the interim panel.</summary>
    /// <summary>The library's window over the middle, <paramref name="t"/> of the way in.</summary>
    Rect LibraryRect(float t)
    {
        float w = MathF.Round(screenW * 0.675f), h = MathF.Round(screenH * 0.787f);
        float x = MathF.Round((screenW - w) / 2), y = MathF.Round(screenH * 0.063f);
        // the run pill sits over the library's head (R3Library); on a narrow window, where it would cover the head's
        // buttons (about 340 from the right), the library starts under it instead
        if (runPillRect.W > 0 && x + w - 354 < runPillRect.Right && y < runPillRect.Bottom + 8)
        {
            float top = runPillRect.Bottom + 8;
            h = y + h - top;   // the same bottom
            y = top;
        }
        return new Rect(x, y + (1 - t) * 30, w, h);
    }

    void Library(float t, in ShellInput input)
    {
        var c = ui.Canvas;
        if (placing != null) { PlacingFrame(input); return; }
        var r = LibraryRect(t);
        c.Fill(new Rect(0, 0, screenW, screenH), new Color(0, 0, 0, 0.18f * t));
        if (BottomTab != 0) { Bottom(r); return; }
        RefreshLibrary();
        ui.Panel(r, 22);
        var was = c.ClipWithin(r);
        if (large != null) { LargeWindow(r, input); c.Clip(was); return; }

        // the top: Library, search, grid or list, New, Import, close
        const float pad = 14, headH = 34;
        var head = new Rect(r.X + pad, r.Y + 12, r.W - 2 * pad, headH);
        Icons.Draw(c, Icon.Library, new Vector2(head.X + 12, head.Center.Y), 16, Theme.Text);
        c.Text(head.X + 26, ui.TextY(head, TextSize.LargeBold), "Library", Theme.Text, TextSize.LargeBold);
        float right = head.Right;
        var close = new Rect(right - 64, head.Y + 3, 64, headH - 6);
        ui.Place("library close", close);
        bool overClose = close.Contains(input.Pointer);
        if (overClose) c.RoundFill(close, 9, FocusChrome.HoverFill);
        Icons.Draw(c, Icon.Close, new Vector2(close.X + 14, close.Center.Y), 14, Theme.Text);
        FocusChrome.KeyChip(c, close.X + 28, close.Center.Y, "Esc", Theme.Text, new Color(1, 1, 1, 0.14f));
        if (ui.Clicked(close)) { PinBottom = false; ui.Unfocus(); }
        right = close.X - 10;
        float importW = FocusChrome.WordWidth(c, Icon.Import, "Import") + 24, newW = FocusChrome.WordWidth(c, Icon.Add, "New") + 24;
        var import = new Rect(right - importW, head.Y, importW, headH);
        c.RoundFill(import, 10, new Color(1, 1, 1, 0.08f));
        if (FocusChrome.WordButton(ui, import, Icon.Import, "Import", "library import")) NotYet("importing");
        var make = new Rect(import.X - 8 - newW, head.Y, newW, headH);
        c.RoundFill(make, 10, new Color(1, 1, 1, 0.08f));
        if (FocusChrome.WordButton(ui, make, Icon.Add, "New", "library new")) NotYet("new assets");
        var list = new Rect(make.X - 12 - headH, head.Y, headH, headH);
        var grid = new Rect(list.X - 4 - headH, head.Y, headH, headH);
        if (FocusChrome.IconButton(ui, grid, Icon.ViewGrid, "library grid", lit: !LibraryList)) LibraryList = false;
        if (FocusChrome.IconButton(ui, list, Icon.ViewList, "library list", lit: LibraryList)) LibraryList = true;
        var searchR = new Rect(head.X + 118, head.Y, grid.X - 10 - (head.X + 118), headH);
        c.RoundFill(searchR, 10, new Color(1, 1, 1, 0.08f));
        Icons.Draw(c, Icon.Search, new Vector2(searchR.X + 16, searchR.Center.Y), 14, Theme.Dim);
        if (ui.TextField(new Rect(searchR.X + 28, searchR.Y, searchR.W - 30, searchR.H), "library search", libQuery, out var typed, libSearchHint)) libQuery = typed ?? "";
        else if (typed != null) libQuery = typed;
        string query = ui.Focused == "library search" ? ui.Draft : libQuery;

        // the body: categories and folders, the tiles, the asset's pane; the footer under them
        float top = head.Bottom + 14, bottom = r.Bottom - 40;
        var cats = new Rect(r.X + pad, top, 172, bottom - top);
        LibraryCategories(cats);
        c.Fill(new Rect(cats.Right + 10, top, 1, bottom - top), new Color(1, 1, 1, 0.10f));
        float paneW = MathF.Min(300, MathF.Round(r.W * 0.32f));
        bool pane = LibraryAsset != null && k.Workspace?.Files.Get(LibraryAsset) != null;
        if (!pane) LibraryAsset = null;
        var middle = new Rect(cats.Right + 24, top, (pane ? r.Right - pad - paneW - 24 : r.Right - pad) - (cats.Right + 24), bottom - top);
        FilterLibrary(query);
        LibraryTiles(middle, input);
        if (pane && LibraryAsset != null)   // a click on its tile just now closes it
        {
            var p = new Rect(r.Right - pad - paneW, top, paneW, bottom - top);
            c.Fill(new Rect(p.X - 12, top, 1, bottom - top), new Color(1, 1, 1, 0.10f));
            LibraryPane(p);
        }
        c.Text(r.X + pad + 6, r.Bottom - 30, "Click to edit  ·  Drag into the world to place  ·  Basic objects and new scenes: + in the scene panel", Theme.Dim);
        c.Clip(was);

        // a press on a prefab's tile that moves becomes placing it
        if (libPressed != null && input.Held && Vector2.Distance(input.Pointer, libPressAt) > 6)
        {
            if (libPressed.E.Type == "prefab" && k.ActiveScene != null) StartPlacing(libPressed);
            libPressed = null;
        }
        if (!input.Held) libPressed = null;
    }

    void LibraryCategories(Rect r)
    {
        var c = ui.Canvas;
        const float rowH = 28;
        float y = r.Y;
        for (int i = 0; i < LibCategories.Length; i++)
        {
            var row = new Rect(r.X, y, r.W, rowH - 2);
            if (LibRow(row, Icon.None, LibCategories[i].label, libCounts[i], LibCategoryIds[i], LibraryCategory == i))
            {
                LibraryCategory = i; LibraryFolder = null;
            }
            y += rowH;
        }
        if (libFolders.Count == 0) return;
        y += 8;
        c.Text(r.X + 10, y, "FOLDERS", Theme.Dim, TextSize.Small);
        y += 20;
        // the project's folders under the categories: they scroll when there are more than fit
        var area = new Rect(r.X, y, r.W, Math.Max(0, r.Bottom - y));
        float top = ui.BeginScroll(area, "library folders");
        float fy = top;
        foreach (var (name, id, n) in libFolders)
        {
            var row = new Rect(r.X, fy, r.W, rowH - 2);
            if (row.Bottom > area.Y && row.Y < area.Bottom
                && LibRow(row, Icon.Folder, name, null, id, LibraryCategory < 0 && LibraryFolder == name)) { LibraryCategory = -1; LibraryFolder = name; }
            fy += rowH;
        }
        ui.EndScroll(area, "library folders", libFolders.Count * rowH);
    }

    bool LibRow(Rect row, Icon icon, string label, string count, string id, bool chosen)
    {
        var c = ui.Canvas;
        ui.Place(id, row);
        bool hover = row.Contains(ui.Input.Pointer);
        if (chosen) c.RoundFill(row, 8, Theme.Accent);
        else if (hover) c.RoundFill(row, 8, FocusChrome.HoverFill);
        var ink = chosen ? Theme.OnAccent : Theme.Text;
        float x = row.X + 10;
        if (icon != Icon.None) { Icons.Draw(c, icon, new Vector2(x + 7, row.Center.Y), 14, ink); x += 22; }
        c.Text(x, ui.TextY(row), label, ink);
        if (count != null) c.Text(row.Right - 10 - c.Measure(count, TextSize.Small), ui.TextY(row, TextSize.Small), count, chosen ? ink : Theme.Dim, TextSize.Small);
        return ui.Clicked(row);
    }

    const float LibTileW = 130, LibTileH = 140, LibPicture = 84, LibListRow = 36;   // EditorSpec 4.11: 84 px pictures, 6 columns (4 with the pane)

    void LibraryTiles(Rect r, in ShellInput input)
    {
        var c = ui.Canvas;
        // "**Prefabs** · 48 · most used first": the category bold
        int dot = libShownTitle.IndexOf(" · ", StringComparison.Ordinal);
        if (dot < 0) c.Text(r.X, r.Y, libShownTitle, Theme.Text, TextSize.Bold);
        else
        {
            float tx = r.X + c.Text(r.X, r.Y, libShownTitle.AsSpan(0, dot), Theme.Text, TextSize.Bold);
            c.Text(tx, r.Y, libShownTitle.AsSpan(dot), Theme.Text);
        }
        var area = new Rect(r.X - 4, r.Y + 24, r.W + 4, r.H - 24);
        if (libShown.Count == 0)
        {
            c.Text(area.X + 4, area.Y + 12, libQuery.Length > 0 || ui.Focused == "library search" ? "Nothing matches" : "Nothing here yet", Theme.Dim);
            return;
        }
        int cols = LibraryList ? 1 : Math.Clamp((int)(area.W / LibTileW), 1, 6);
        float cellW = LibraryList ? area.W - 8 : MathF.Floor(area.W / cols), cellH = LibraryList ? LibListRow : LibTileH;
        if (libReveal) RevealTile(area, cols, cellH);
        float top = ui.BeginScroll(area, "library tiles");
        for (int i = 0; i < libShown.Count; i++)
        {
            var a = libShown[i];
            int col = i % cols, row = i / cols;
            var cell = new Rect(area.X + 4 + col * cellW, top + 6 + row * cellH, cellW - 8, cellH - 6);
            if (cell.Bottom < area.Y || cell.Y > area.Bottom) continue;
            ui.Place(a.Id, cell);
            bool chosen = a.E.Path == LibraryAsset, hover = cell.Contains(input.Pointer) && c.Clipped.Contains(input.Pointer);
            if (chosen)
            {
                c.RoundFill(cell, 12, new Color(1, 1, 1, 0.07f));
                RoundOutline(c, cell, 12, Theme.Accent, 2);
            }
            else if (hover) c.RoundFill(cell, 12, new Color(1, 1, 1, 0.05f));
            if (LibraryList)
            {
                var pic = new Rect(cell.X + 6, cell.Y + 3, cell.H - 6, cell.H - 6);
                AssetPicture(c, pic, a, 7);
                c.Text(pic.Right + 10, ui.TextY(cell), a.Name, Theme.Text);
                c.Text(cell.Right - 10 - c.Measure(a.Note, TextSize.Small), ui.TextY(cell, TextSize.Small), a.Note, Theme.Dim, TextSize.Small);
            }
            else
            {
                var pic = new Rect(cell.X + MathF.Round((cell.W - LibPicture) / 2), cell.Y + 10, LibPicture, LibPicture);
                AssetPicture(c, pic, a, 14);
                if (a.Short == null || a.ShortFor != cell.W) { a.Short = Fit(c, a.Name, cell.W - 10); a.ShortFor = cell.W; }
                c.Text(cell.X + MathF.Round((cell.W - c.Measure(a.Short)) / 2), pic.Bottom + 6, a.Short, Theme.Text);
                c.Text(cell.X + MathF.Round((cell.W - c.Measure(a.Note, TextSize.Small)) / 2), pic.Bottom + 25, a.Note, Theme.Dim, TextSize.Small);
            }
            if (input.Pressed && hover) { libPressed = a; libPressAt = input.Pointer; }
            if (ui.Clicked(cell)) OpenAsset(a.E.Path);
        }
        int rows = (libShown.Count + cols - 1) / cols;
        ui.EndScroll(area, "library tiles", rows * cellH + 12);
    }

    /// <summary>Set when an asset is shown from elsewhere (an inspector's asset field): its tile is scrolled into view
    /// once, the next time the tiles are laid out.</summary>
    bool libReveal;

    void RevealTile(Rect area, int cols, float cellH)
    {
        libReveal = false;
        int i = libShown.FindIndex(a => a.E.Path == LibraryAsset);
        if (i < 0) return;
        float y = 6 + i / cols * cellH, now = ui.ScrollOf("library tiles");
        if (y < now || y + cellH > now + area.H) ui.ScrollTo("library tiles", y - MathF.Round((area.H - cellH) / 2));
    }

    void AssetPicture(UiCanvas c, Rect pic, LibAsset a, float radius)
    {
        if (a.E.Type is "prefab" or "model" or "material" or "texture" && c.HasPicture(a.E.Path))
        {
            // the picture inside a rounded tile of its own backdrop, so its corners are round (radius 14 at 84)
            c.RoundFill(pic, radius, UiOverlay.PictureBackdrop);
            float inset = MathF.Ceiling(radius * 0.3f);
            c.Picture(pic.Inset(inset), a.E.Path, Color.white);
            return;
        }
        c.RoundFill(pic, radius, a.Tint);
        Icons.Draw(c, a.Icon, pic.Center, MathF.Round(pic.W * 0.34f), Color.white);
    }

    static void RoundOutline(UiCanvas c, Rect r, float radius, Color color, float thickness)
    {
        // a ring: the rounded rectangle's edges, its corners as short arcs
        c.Fill(new Rect(r.X + radius, r.Y, r.W - 2 * radius, thickness), color);
        c.Fill(new Rect(r.X + radius, r.Bottom - thickness, r.W - 2 * radius, thickness), color);
        c.Fill(new Rect(r.X, r.Y + radius, thickness, r.H - 2 * radius), color);
        c.Fill(new Rect(r.Right - thickness, r.Y + radius, thickness, r.H - 2 * radius), color);
        for (int corner = 0; corner < 4; corner++)
        {
            var centre = new Vector2(corner is 0 or 3 ? r.X + radius : r.Right - radius, corner < 2 ? r.Y + radius : r.Bottom - radius);
            float from = corner switch { 0 => 180, 1 => 270, 2 => 0, _ => 90 } * MathF.PI / 180;
            var prev = centre + new Vector2(MathF.Cos(from), MathF.Sin(from)) * (radius - thickness / 2);
            for (int s = 1; s <= 4; s++)
            {
                float a = from + s * MathF.PI / 8;
                var next = centre + new Vector2(MathF.Cos(a), MathF.Sin(a)) * (radius - thickness / 2);
                c.Line(prev, next, color, thickness);
                prev = next;
            }
        }
    }

    /// <summary>Opens an asset in the library's pane (clicking it again closes the pane).</summary>
    void OpenAsset(string path)
    {
        LibraryAsset = LibraryAsset == path ? null : path;
        paneFor = null;
    }

    /// <summary>The asset's pane: its name, kind and place, what uses it (chips that select them), then its fields.
    /// The fields read the file as it is on disk; changing them here waits for the kernel's way to set a file's
    /// fields (see notes/editor.md, Questions).</summary>
    void LibraryPane(Rect r)
    {
        var c = ui.Canvas;
        if (paneFor != LibraryAsset || paneStamp != libStamp) BuildPane();
        var was = c.ClipWithin(r);
        c.Text(r.X, r.Y - 2, paneTitle, Theme.Text, TextSize.Large);
        var e = k.Workspace.Files.Get(LibraryAsset);
        if (e.Type is "scene" or "prefab")
        {
            string word = e.Type == "scene" ? "Open" : "Place";
            float bw = FocusChrome.WordWidth(c, Icon.None, word) + 22;
            var b = new Rect(r.Right - bw, r.Y - 4, bw, 28);
            c.RoundFill(b, 9, new Color(1, 1, 1, 0.08f));
            if (FocusChrome.WordButton(ui, b, Icon.None, word, "library pane action"))
            {
                if (e.Type == "scene") { PinBottom = false; OpenSceneFile(e.Path); }
                else AddObject(null, null, e.Path);
            }
        }
        float y = r.Y + 28;
        c.Text(r.X, y, paneWhere, Theme.Dim, TextSize.Small);
        y += 24;
        if (paneUsedBy != null)
        {
            c.Text(r.X, y, paneUsedBy, Theme.Text, TextSize.Small);
            y += 20;
            float x = r.X;
            foreach (var (id, label, widget) in paneChips)
            {
                float cw = c.Measure(label, TextSize.Small) + 34;
                if (x + cw > r.Right) { x = r.X; y += 30; }
                var chip = new Rect(x, y, cw, 26);
                ui.Place(widget, chip);
                bool hover = chip.Contains(ui.Input.Pointer);
                c.RoundFill(chip, 8, new Color(1, 1, 1, hover ? 0.16f : 0.09f));
                Icons.Draw(c, Icon.Object, new Vector2(chip.X + 13, chip.Center.Y), 12, Theme.Text);
                c.Text(chip.X + 24, ui.TextY(chip, TextSize.Small), label, Theme.Text, TextSize.Small);
                if (ui.Clicked(chip) && k.ActiveScene != null && k.Scene.Get(id) != null) Commands.Send("select " + Ref(id));
                x += cw + 6;
            }
            y += paneChips.Count > 0 ? 36 : 6;
        }
        c.Fill(new Rect(r.X, y, r.W, 1), new Color(1, 1, 1, 0.10f));
        y += 12;
        float noteTop = r.Bottom - (paneNote != null ? 40 : 0);
        // the lines scroll (a profile has seventy)
        var linesArea = new Rect(r.X, y, r.W, Math.Max(0, noteTop - y));
        float top = y;
        var outer = c.Clipped;
        y = ui.BeginScroll(linesArea, "library pane lines");
        foreach (var (label, value, heading, id, set) in paneLines)
        {
            if (y + 30 < linesArea.Y || y > linesArea.Bottom) { y += heading ? 26 : 30; continue; }
            if (heading)
            {
                c.Text(r.X, y + 2, label, Theme.Text);
                y += 26;
                continue;
            }
            var was2 = c.ClipWithin(new Rect(r.X, y, r.W * 0.5f - 6, 26));
            c.Text(r.X + 12, y + 5, label, Theme.Text);
            c.Clip(was2);
            var box = new Rect(r.X + r.W * 0.5f, y + 1, r.W * 0.5f, 24);
            if (id != null && paneRoom.TryGetValue(id, out var room))
            {
                // the pane is narrow: its size as a word, and the button
                float bw = FocusChrome.WordWidth(c, Icon.ViewList, "Open large") + 20;
                var button = new Rect(box.Right - bw, box.Y, bw, box.H);
                c.Text(r.X + 12 + c.Measure(label) + 8, ui.TextY(box, TextSize.Small), room.Text, Theme.Dim, TextSize.Small);
                c.RoundFill(button, 8, new Color(1, 1, 1, 0.08f));
                if (FocusChrome.WordButton(ui, button, Icon.ViewList, "Open large", room.LargeId)) OpenLarge(room);
                y += 30;
                continue;
            }
            if (id != null)
            {
                // editable: `file set` through History (undo puts it back); Live off while running, the run's only
                string shown = RunFileValue(set) ?? value;
                if (ui.TextField(box, id, shown, out var typed) && typed != null && typed != shown) SendFileEdit(set, typed);
                y += 30;
                continue;
            }
            c.RoundFill(box, 6, new Color(1, 1, 1, 0.07f));
            var was3 = c.ClipWithin(new Rect(box.X + 6, box.Y, box.W - 12, box.H));
            c.Text(box.X + 8, ui.TextY(box, TextSize.Small), value, Theme.Text, TextSize.Small);
            c.Clip(was3);
            y += 30;
        }
        ui.EndScroll(linesArea, "library pane lines", y - (top - ui.ScrollOf("library pane lines")));
        c.Clip(outer);
        if (paneNote != null)
        {
            var note = new Rect(r.X, r.Bottom - 32, r.W, 32);
            c.RoundFill(note, 9, new Color(1, 1, 1, 0.07f));
            c.Text(note.X + 12, ui.TextY(note, TextSize.Small), paneNote, Theme.Dim, TextSize.Small);
        }
        c.Clip(was);
    }

    /// <summary>A pane line's value: a word or number as it is, an asset by its name, a list by its size, the rest
    /// JSON.</summary>
    static string PaneValue(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => v.GetString() is { } t && t.Contains('/') && t.Contains('.') ? AssetName(t) : v.GetString(),
        JsonValueKind.Array => v.GetArrayLength() is 3 && v[0].ValueKind == JsonValueKind.Number ? v.GetRawText() : RoomSummary(Value.ParseJson(v.GetRawText())),
        _ => v.GetRawText(),
    };

    static string Quoted(string path) => path.Contains(' ') ? Lines.Text(path) : path;

    void BuildPane()
    {
        paneFor = LibraryAsset; paneStamp = libStamp;
        paneChips.Clear(); paneLines.Clear(); paneRoom.Clear();
        paneUsedBy = null; paneNote = null;
        var e = k.Workspace.Files.Get(LibraryAsset);
        var a = libAll.FirstOrDefault(x => x.E == e);
        paneTitle = a?.Name ?? Path.GetFileName(e.Path);
        int slash = e.Path.LastIndexOf('/');
        paneWhere = KindTitle(e.Type) + " · " + (slash < 0 ? Bare(e.Path) : e.Path[..slash] + "/" + Bare(e.Path[(slash + 1)..]));
        string text = null;
        // a converted Unity asset (Bards' profiles: "kettle": "asset", its fields under "fields") is data too
        bool unityAsset = e.Path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase);
        try { if (e.Type is "prefab" or "material" or "data" || unityAsset) text = System.IO.File.ReadAllText(k.Workspace.Abs(e.Path)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CommandError) { paneLines.Add(("Can't read it", ex.Message, false, null, null)); }
        switch (e.Type)
        {
            case "prefab":
            {
                // what uses it: its copies in the open scene
                if (k.ActiveScene != null)
                {
                    foreach (var o in k.Scene.DepthFirst())
                        if (string.Equals(Stem(o.Name), paneTitle, StringComparison.OrdinalIgnoreCase)) paneChips.Add((o.Id, o.Name, "uses " + o.Name));
                    paneUsedBy = paneChips.Count == 0 ? $"Not used in {FocusChrome.SceneTitle(k.ActiveScene)}" : $"Used by {paneChips.Count} in {FocusChrome.SceneTitle(k.ActiveScene)}";
                    if (paneChips.Count > 6) paneChips.RemoveRange(6, paneChips.Count - 6);
                }
                if (text == null) break;
                try
                {
                    var data = SceneFormat.Read(text, e.Path);
                    foreach (var o in data.DepthFirst())
                    {
                        foreach (var comp in o.Components)
                        {
                            if (comp.Type == "Transform") continue;
                            paneLines.Add((o.Name + " · " + comp.Type, null, true, null, null));
                            string at = data.PathOf(o.Id) + "." + comp.Type + ".";
                            foreach (var f in comp.Fields)
                                paneLines.Add((Words(f.Key, true), Lines.Plain(f.Value), false, "pane " + at + f.Key, $"file set {Quoted(e.Path)} {at}{f.Key} "));
                        }
                    }
                }
                catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException or CommandError) { paneLines.Add(("Can't read it", ex.Message, false, null, null)); }
                break;
            }
            case "material" or "data":
            case not null when unityAsset && text != null && text.TrimStart().StartsWith('{'):
                if (text == null) break;
                try
                {
                    using var doc = JsonDocument.Parse(text);
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) break;
                    // a converted asset: its type as the heading and its fields (at "fields.NAME")
                    string at = "";
                    if (root.TryGetProperty("fields", out var fields) && fields.ValueKind == JsonValueKind.Object)
                    {
                        if (root.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String)
                        {
                            paneWhere = Words(type.GetString(), true) + " · " + (slash < 0 ? e.Path : e.Path[..slash]);
                            paneLines.Add((Words(type.GetString(), true), null, true, null, null));
                        }
                        root = fields; at = "fields.";
                    }
                    foreach (var p in root.EnumerateObject())
                    {
                        if (p.Name.StartsWith('$') || p.Name == "kettle") continue;
                        // another asset is shown, not typed into (picking an asset in the pane: not yet); a list or a
                        // nested class opens large
                        bool typed = p.Value.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False
                                     || p.Value.ValueKind == JsonValueKind.String && PaneValue(p.Value) == p.Value.GetString()
                                     || p.Value.ValueKind == JsonValueKind.Array && p.Value.GetArrayLength() == 3 && p.Value[0].ValueKind == JsonValueKind.Number;
                        string set = $"file set {Quoted(e.Path)} {at}{p.Name} ";
                        dataPrefixes.Add(set);   // Live off while running: `now file` (StudioNow)
                        // a list (not a vector) or a nested class: its size here, Open large to edit it
                        if (!typed && p.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
                        {
                            var v = Value.ParseJson(p.Value.GetRawText());
                            if (NeedsRoom(v, null) && !(v.Kind == ValueKind.Array && v.TryVector3(out _)))
                            {
                                string lid = "open large pane " + p.Name;
                                paneRoom[lid] = new FieldModel
                                {
                                    Value = v, Label = Words(p.Name, true), Text = RoomSummary(v), Large = true, LargeId = lid,
                                    Id = "pane " + p.Name, Address = e.Path + " " + at + p.Name, Where = paneTitle, SetPrefix = set,
                                };
                                paneLines.Add((Words(p.Name, true), RoomSummary(v), false, lid, set));
                                continue;
                            }
                        }
                        paneLines.Add((Words(p.Name, true), PaneValue(p.Value), false, typed ? "pane " + p.Name : null, typed ? set : null));
                    }
                }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException) { paneLines.Add(("Can't read it", ex.Message, false, null, null)); }
                break;
            case "scene":
                paneUsedBy = null;
                paneLines.Add((e.Path == k.ActiveScene ? "Open now" : "Open to edit it", null, true, null, null));
                break;
            default:
                paneLines.Add(("File", e.Path, false, null, null));
                if (e.Labels.Count > 0) paneLines.Add(("Labels", string.Join(", ", e.Labels), false, null, null));
                break;
        }
    }

    // ---- placing: a prefab dragged out of the library ----

    void StartPlacing(LibAsset a)
    {
        placing = a;
        placingBar = a.Name;
        placingAt = new(float.NaN);
        placingReadout = null;
        ui.Unfocus();
    }

    /// <summary>The library steps aside: a ghost of the asset follows the pointer over the ground with where it will
    /// land; releasing drops it there (in World, if the scene has one), Esc cancels and brings the library back.</summary>
    void PlacingFrame(in ShellInput input)
    {
        var c = ui.Canvas;
        float m = FocusChrome.Margin;
        // the bar at the top: what's being placed and how to finish
        float barW = c.Measure("Placing ") + c.Measure(placingBar) + c.Measure(" from the library  ·  release to drop ") + FocusChrome.ChipW(c, "Esc") + c.Measure(" cancels") + 54;
        var bar = new Rect(MathF.Round((screenW - barW) / 2), m, barW, 36);
        ui.Panel(bar, 14);
        float x = bar.X + 14, ty = ui.TextY(bar);
        Icons.Draw(c, Icon.Library, new Vector2(x + 7, bar.Center.Y), 14, Theme.Text); x += 22;
        c.Text(x, ty, "Placing ", Theme.Dim); x += c.Measure("Placing ");
        c.Text(x, ty, placingBar, Theme.Text); x += c.Measure(placingBar);
        c.Text(x, ty, " from the library  ·  release to drop ", Theme.Dim); x += c.Measure(" from the library  ·  release to drop ");
        x += FocusChrome.KeyChip(c, x, bar.Center.Y, "Esc", Theme.Text, new Color(1, 1, 1, 0.14f));
        c.Text(x, ty, " cancels", Theme.Dim);

        // where it lands: the ground under the pointer, rounded to a tenth
        var ground = Camera.Ground(input.Pointer);
        bool on = ground is { } g0 && Vector3.Distance(g0, Camera.Eye) < 400;
        var at = on ? new Vector3(MathF.Round(ground.Value.X, 1) + 0f, MathF.Round(ground.Value.Y, 1) + 0f, MathF.Round(ground.Value.Z, 1) + 0f) : default;
        if (on != placingOnGround || at != placingAt || placingReadout == null)
        {
            placingOnGround = on; placingAt = at;
            placingReadout = on ? string.Create(CultureInfo.InvariantCulture, $"{placing.Name} · {at.X:0.#}, {at.Y:0.#}, {at.Z:0.#}") : placing.Name + " · not over the ground";
        }
        if (on)
        {
            // a dashed ring on the ground around where it lands
            const int n = 28;
            for (int i = 0; i < n; i += 2)
            {
                float a0 = i * MathF.Tau / n, a1 = (i + 1) * MathF.Tau / n;
                var p0 = Camera.ScreenOf(at + new Vector3(MathF.Cos(a0), 0, MathF.Sin(a0)) * 0.6f);
                var p1 = Camera.ScreenOf(at + new Vector3(MathF.Cos(a1), 0, MathF.Sin(a1)) * 0.6f);
                if (p0 is { } s0 && p1 is { } s1) c.Line(s0, s1, Theme.Accent, 2);
            }
        }
        // the ghost: the asset's tile, held by its lower edge
        var ghost = new Rect(input.Pointer.X - 36, input.Pointer.Y - 78, 72, 72);
        AssetPicture(c, ghost, placing, 12);
        RoundOutline(c, ghost, 12, Theme.Accent, 2);
        float rw = c.Measure(placingReadout, TextSize.Small) + 20;
        var readout = new Rect(input.Pointer.X + 18, input.Pointer.Y + 8, rw, 26);
        c.RoundFill(readout, 8, Theme.Panel with { a = 0.92f });
        c.Text(readout.X + 10, ui.TextY(readout, TextSize.Small), placingReadout, Theme.Text, TextSize.Small);

        if (input.Key(ShellKeys.Escape)) { placing = null; return; }
        if (!input.Released) return;
        // released: drop it where it is (or, off the ground, back to the library)
        var asset = placing;
        placing = null;
        if (!on || k.ActiveScene == null) return;
        var world = k.Scene.Roots.FirstOrDefault(id => k.Scene.Get(id).Name == "World");
        var local = at;
        if (!world.IsNone && Matrix4x4.Invert(Placement.World(k.Scene, world), out var toWorld)) local = Round(Vector3.Transform(at, toWorld));
        if (!Commands.Send($"place {Lines.Quote(asset.E.Path)}{(world.IsNone ? "" : " in " + Ref(world))} at {Lines.V(local)}")) return;
        PinBottom = false;
        bottomSlide.T = 0;
        string answer = Commands.LastAnswer;
        int hash = answer.IndexOf('#');
        if (hash >= 0)
        {
            int end = answer.IndexOf(' ', hash);
            Commands.Send("select " + (end < 0 ? answer[hash..] : answer[hash..end]));
        }
    }
}
