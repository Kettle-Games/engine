using System.Globalization;
using System.Numerics;
using Kettle.Kernel;
using Kettle.UI;

namespace Kettle.Shells.Studio;

using Rect = Kettle.UI.Rect;

/// <summary>Open large: a field that needs room (a list, a table of a nested class's rows, a nested class) shows a
/// short summary in its card and an Open large button, which opens it in the library's wide window in the middle of
/// the screen. There each item is a row with its own field (a table's items one column per member), with a remove
/// button on each and Add under them. Every commit is one <c>set</c> of the whole value, so one undo step.</summary>
public sealed partial class StudioShell
{
    /// <summary>The field open large (its address), or null.</summary>
    public string LargeAddress => large?.Address;
    FieldModel large;
    string largeTitle, largeWhere;
    // what the window shows, made when the value changes: each row's widget ids and texts, a table's columns
    Value largeFor;
    string[] largeRowIds, largeRowTexts, largeRemoveIds, largeIndex, largeColumns;
    string[,] largeCellIds, largeCellTexts;

    /// <summary>A field shown open large: a list (not a vector) or a nested class (not an object reference).</summary>
    static bool NeedsRoom(Value v, string[] partIds) => v.Kind == ValueKind.Array && partIds == null || v.Kind == ValueKind.Object && !v.IsRef;

    static string RoomSummary(Value v) => v.Kind == ValueKind.Object
        ? (v.Count == 1 ? "1 field" : $"{v.Count} fields")
        : v.Count == 0 ? "Empty" : v.Count == 1 ? "1 item" : $"{v.Count} items";

    /// <summary>The card's line for a field that needs room: its summary and the Open large button.</summary>
    void RoomField(Rect r, FieldModel f)
    {
        var c = ui.Canvas;
        float bw = FocusChrome.WordWidth(c, Icon.ViewList, "Open large") + 20;
        var button = new Rect(r.Right - bw, r.Y, bw, r.H);
        var text = new Rect(r.X, r.Y, button.X - 8 - r.X, r.H);
        Theme.DrawControl(c, text, Theme.Button);
        var was = c.ClipWithin(text);
        c.Text(text.X + 8, ui.TextY(text), f.Text, f.Mixed ? Theme.Dim : Theme.Text);
        c.Clip(was);
        c.RoundFill(button, 8, new Color(1, 1, 1, 0.08f));
        if (FocusChrome.WordButton(ui, button, Icon.ViewList, "Open large", f.LargeId)) OpenLarge(f);
    }

    /// <summary>Opens a field in the library's window.</summary>
    void OpenLarge(FieldModel f)
    {
        large = f;
        largeFor = null;
        largeTitle = f.Label;
        var sel = Selected();
        largeWhere = f.SetPrefix != null ? f.Where : (sel.IsNone ? "" : k.Scene.Get(sel).Name + " · ") + f.Where;
        ui.Unfocus();
        PinBottom = true; BottomTab = 0; ConsoleOpen = false;
    }

    void CloseLarge(bool library)
    {
        // an asset's field goes back to its pane in the library; an object's closes the library
        if (library && large?.SetPrefix == null) PinBottom = false;
        large = null; largeFor = null;
        ui.Unfocus();
    }

    /// <summary>The field's newest model: the inspector's own once it has remade it after a change.</summary>
    void FreshLarge()
    {
        if (large.SetPrefix != null)
        {
            // an asset's field: the pane's, read again from the file after a change
            if (LibraryAsset != null && (paneFor != LibraryAsset || paneStamp != libStamp)) BuildPane();
            if (paneRoom.TryGetValue(large.LargeId, out var fresh)) large = fresh;
            return;
        }
        var sel = Selected();
        if (sel.IsNone || large.Addresses != null) return;
        var m = Model(sel);
        foreach (var card in m.Cards)
            foreach (var f in card.Fields)
                if (f.Address == large.Address) { large = f; return; }
    }

    void MakeLargeRows()
    {
        var v = large.Value;
        largeFor = v;
        int n = v.Count;
        largeIndex = new string[n]; largeRemoveIds = new string[n]; largeRowIds = new string[n]; largeRowTexts = new string[n];
        largeColumns = null; largeCellIds = null; largeCellTexts = null;
        for (int i = 0; i < n; i++)
        {
            largeIndex[i] = v.Kind == ValueKind.Object ? Words(v.KeyAt(i), true) : i.ToString(CultureInfo.InvariantCulture);
            largeRemoveIds[i] = "large remove " + i;
            largeRowIds[i] = "large " + i;
            largeRowTexts[i] = ItemText(v[i]);
        }
        // a list of a nested class's rows: a table, one column per member
        if (v.Kind == ValueKind.Array && n > 0 && v[0].Kind == ValueKind.Object && !v[0].IsRef)
        {
            var first = v[0];
            bool same = true;
            for (int i = 1; i < n && same; i++)
            {
                if (v[i].Kind != ValueKind.Object || v[i].Count != first.Count) { same = false; break; }
                for (int j = 0; j < first.Count; j++) if (v[i].KeyAt(j) != first.KeyAt(j)) { same = false; break; }
            }
            if (same && first.Count > 0)
            {
                largeColumns = new string[first.Count];
                for (int j = 0; j < first.Count; j++) largeColumns[j] = Words(first.KeyAt(j), true);
                largeCellIds = new string[n, first.Count]; largeCellTexts = new string[n, first.Count];
                for (int i = 0; i < n; i++)
                    for (int j = 0; j < first.Count; j++) { largeCellIds[i, j] = $"large {i}.{first.KeyAt(j)}"; largeCellTexts[i, j] = ItemText(v[i][j]); }
            }
        }
    }

    /// <summary>A string naming a file ("Assets/Settings/Atmosphere/Noon.asset"): shown by the asset's name.</summary>
    static bool LooksLikePath(string s) => s.IndexOf('/') > 0 && s.LastIndexOf('.') > s.LastIndexOf('/');

    /// <summary>An item as its field shows it: an asset by its name, a number plainly, a vector as "x, y, z", a string bare, the rest JSON.</summary>
    static string ItemText(Value v)
    {
        if (v.Kind == ValueKind.String) return LooksLikePath(v.AsString) ? AssetName(v.AsString) : v.AsString;
        if (v.Kind == ValueKind.Number) return Lines.N((float)v.AsNumber);
        if (v.Kind == ValueKind.Bool) return v.AsBool ? "true" : "false";
        if (v.Kind == ValueKind.Array && v.TryVector3(out var p)) return $"{Lines.N(p.X)}, {Lines.N(p.Y)}, {Lines.N(p.Z)}";
        if (v.IsRef) return "-> " + (v.RefPath ?? v.RefId.ToString());
        return v.ToJson();
    }

    /// <summary>What was typed for an item, read the way the item it replaces is: a number, a vector, a word, JSON.</summary>
    static bool ReadItem(string typed, Value like, out Value v, out string why)
    {
        typed = typed.Trim();
        why = null;
        v = null;
        if (like.Kind == ValueKind.String) { v = Value.Of(typed); return true; }
        if (like.Kind == ValueKind.Bool)
        {
            if (typed is "true" or "on" or "yes") { v = Value.True; return true; }
            if (typed is "false" or "off" or "no") { v = Value.False; return true; }
            why = $"\"{typed}\" isn't on or off"; return false;
        }
        if (like.Kind == ValueKind.Number)
        {
            if (double.TryParse(typed, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) { v = Value.Number(typed); return true; }
            why = $"\"{typed}\" isn't a number"; return false;
        }
        if (like.IsRef) { why = "an object reference is set by dragging it (not yet here)"; return false; }
        if (like.Kind == ValueKind.Array && like.TryVector3(out _) && !typed.StartsWith('['))
        {
            var parts = typed.Split(',');
            if (parts.Length == 3)
            {
                var n = new Value[3];
                for (int i = 0; i < 3; i++)
                {
                    if (!double.TryParse(parts[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out _)) { why = $"\"{typed}\" isn't three numbers"; return false; }
                    n[i] = Value.Number(parts[i].Trim());
                }
                v = Value.Array(n); return true;
            }
            why = $"\"{typed}\" isn't three numbers"; return false;
        }
        try { v = Value.ParseJson(typed); return true; }
        catch (Exception e) when (e is FormatException or System.Text.Json.JsonException or InvalidOperationException) { why = $"\"{typed}\" isn't JSON"; return false; }
    }

    /// <summary>The whole value with one item replaced, removed (with null) or added (at the end).</summary>
    void SetLarge(int at, Value item, bool add = false)
    {
        var v = large.Value;
        int n = v.Count;
        if (v.Kind == ValueKind.Object)
        {
            var members = new (string, Value)[n];
            for (int i = 0; i < n; i++) members[i] = (v.KeyAt(i), i == at ? item : v[i]);
            SetValue(large, Value.Object(members).ToJson());
            return;
        }
        var items = new List<Value>(n + 1);
        for (int i = 0; i < n; i++) if (i != at || item != null) items.Add(i == at ? item : v[i]);
        if (add) items.Add(item);
        SetValue(large, Value.Array(items).ToJson());
    }

    /// <summary>A fresh item for Add: a copy of the last (a new row of a table starts like the one above), else 0.</summary>
    static Value NewItem(Value list) => list.Count > 0 ? list[list.Count - 1] : Value.Of(0);

    /// <summary>The library's window showing the field open large.</summary>
    void LargeWindow(Rect r, in ShellInput input)
    {
        var c = ui.Canvas;
        FreshLarge();
        if (!ReferenceEquals(largeFor, large.Value)) MakeLargeRows();
        const float pad = 14, headH = 34;
        var head = new Rect(r.X + pad, r.Y + 12, r.W - 2 * pad, headH);
        Icons.Draw(c, Icon.ViewList, new Vector2(head.X + 12, head.Center.Y), 16, Theme.Text);
        c.Text(head.X + 26, ui.TextY(head, TextSize.Large), largeTitle, Theme.Text, TextSize.Large);
        float tx = head.X + 26 + c.Measure(largeTitle, TextSize.Large) + 12;
        c.Text(tx, ui.TextY(head), largeWhere + " · " + large.Text, Theme.Dim);
        var close = new Rect(head.Right - 64, head.Y + 3, 64, headH - 6);
        ui.Place("large close", close);
        if (close.Contains(input.Pointer)) c.RoundFill(close, 9, FocusChrome.HoverFill);
        Icons.Draw(c, Icon.Close, new Vector2(close.X + 14, close.Center.Y), 14, Theme.Text);
        FocusChrome.KeyChip(c, close.X + 28, close.Center.Y, "Esc", Theme.Text, new Color(1, 1, 1, 0.14f));
        if (ui.Clicked(close)) { CloseLarge(true); return; }

        var v = large.Value;
        bool obj = v.Kind == ValueKind.Object;
        float top = head.Bottom + 16, bottom = r.Bottom - 48, row = 34, indexW = obj ? 180 : 48, removeW = obj ? 0 : 30;
        var body = new Rect(r.X + pad + 6, top, r.W - 2 * pad - 12, bottom - top);
        float fieldX = body.X + indexW, fieldW = body.Right - removeW - 8 - fieldX;
        // a table's column names over its cells: on/off columns a switch wide, number columns narrow, the rest share
        if (largeColumns != null)
        {
            ColumnWidths(v[0], fieldX, fieldW);
            for (int j = 0; j < largeColumns.Length; j++) c.Text(largeColX[j] + 4, top, largeColumns[j], Theme.Dim, TextSize.Small);
            body = new Rect(body.X, top + 20, body.W, body.H - 20);
        }
        float y = ui.BeginScroll(body, "large rows");
        for (int i = 0; i < v.Count; i++, y += row)
        {
            var line = new Rect(body.X, y, body.W, row - 6);
            if (line.Bottom < body.Y || line.Y > body.Bottom) continue;
            c.Text(line.X, ui.TextY(line), largeIndex[i], Theme.Dim);
            if (largeColumns != null)
            {
                for (int j = 0; j < largeColumns.Length; j++)
                {
                    var cell = new Rect(largeColX[j], line.Y, largeColW[j], line.H);
                    if (ItemField(cell, largeCellIds[i, j], largeCellTexts[i, j], v[i][j], out var nv))
                    {
                        var members = new (string, Value)[v[i].Count];
                        for (int m = 0; m < members.Length; m++) members[m] = (v[i].KeyAt(m), m == j ? nv : v[i][m]);
                        SetLarge(i, Value.Object(members));
                    }
                }
            }
            else if (ItemField(new Rect(fieldX, line.Y, v[i].Kind == ValueKind.Number ? MathF.Min(fieldW, 160) : fieldW, line.H), largeRowIds[i], largeRowTexts[i], v[i], out var nv))
                SetLarge(i, nv);
            if (!obj && FocusChrome.IconButton(ui, new Rect(line.Right - removeW, line.Y + (line.H - 26) / 2, 26, 26), Icon.Close, largeRemoveIds[i]))
                SetLarge(i, null);
        }
        ui.EndScroll(body, "large rows", v.Count * row);
        c.ClipWithin(r);
        if (!obj)
        {
            float aw = FocusChrome.WordWidth(c, Icon.Add, "Add") + 24;
            var add = new Rect(body.X + indexW, r.Bottom - 42, aw, 30);
            c.RoundFill(add, 10, new Color(1, 1, 1, 0.08f));
            if (FocusChrome.WordButton(ui, add, Icon.Add, "Add", "large add")) SetLarge(-1, NewItem(v), add: true);
        }
        c.Text(r.Right - pad - c.Measure(LargeHint) - 6, r.Bottom - 34, LargeHint, Theme.Dim);
    }

    float[] largeColX = new float[8], largeColW = new float[8];

    /// <summary>A table's columns: a switch's width for on/off, 120 for a number, the rest shared by the others.</summary>
    void ColumnWidths(Value first, float x, float w)
    {
        int n = first.Count;
        if (largeColX.Length < n) { largeColX = new float[n]; largeColW = new float[n]; }
        float fixedW = 0; int wide = 0;
        for (int j = 0; j < n; j++)
        {
            var kind = first[j].Kind;
            if (kind == ValueKind.Bool) fixedW += 60; else if (kind == ValueKind.Number) fixedW += 120; else wide++;
        }
        float gaps = (n - 1) * 8, share = wide > 0 ? MathF.Max(80, (w - gaps - fixedW) / wide) : 0;
        for (int j = 0; j < n; j++)
        {
            var kind = first[j].Kind;
            largeColW[j] = kind == ValueKind.Bool ? 60 : kind == ValueKind.Number ? (wide == 0 ? (w - gaps - fixedW) / CountNumbers(first) + 120 : 120) : share;
            largeColX[j] = j == 0 ? x : largeColX[j - 1] + largeColW[j - 1] + 8;
        }
    }

    static int CountNumbers(Value row) { int n = 0; for (int j = 0; j < row.Count; j++) if (row[j].Kind == ValueKind.Number) n++; return Math.Max(1, n); }

    /// <summary>One item's editor: on/off is the cards' monochrome switch, the rest a field read like the item it
    /// replaces (a number must be a number). True when it was changed, with the new item.</summary>
    bool ItemField(Rect r, string id, string text, Value item, out Value now)
    {
        now = null;
        if (item.Kind == ValueKind.Bool)
        {
            if (!FocusChrome.Switch(ui, new Rect(r.X + 4, r.Center.Y - 7.5f, 26, 15), id, item.AsBool)) return false;
            now = Value.Of(!item.AsBool);
            return true;
        }
        if (!ui.TextField(r, id, text, out var t)) return false;
        if (ReadItem(t, item, out now, out var why))
        {
            // an asset typed by its name: the project's file with that name
            if (item.Kind == ValueKind.String && LooksLikePath(item.AsString)) now = Value.Of(AssetPath(t.Trim(), item.AsString));
            return true;
        }
        Commands.LastRefusal(why);
        return false;
    }

    const string LargeHint = "Enter sets it  ·  each change is one undo";
}
