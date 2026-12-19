using Kettle.Kernel;
using Kettle.UI;

namespace Kettle.Shells.Studio;

using Rect = Kettle.UI.Rect;

/// <summary>Several selected (docs/EditorLook.md round 4): the inspector's header says "3 objects · 2 Pine, 1 Rock"
/// with a chip per object (a click narrows to it); it shows only the components they all have; a value that differs
/// shows —, and typing one sets it on all of them as one undo step. A component on only some is named at the bottom
/// with "select only those".</summary>
public sealed partial class StudioShell
{
    sealed class MultiModel
    {
        public int Seen, Hash;
        public object Scene;
        public string Title, Kinds;
        public ObjectId First;
        public readonly List<(ObjectId id, string name, string widget)> Chips = new();
        public readonly List<CardModel> Cards = new();
        public readonly List<(string text, string widget, string select)> Some = new();
    }

    MultiModel multi;

    static int SelectionHash(IReadOnlyList<ObjectId> sel)
    {
        var h = new HashCode();
        for (int i = 0; i < sel.Count; i++) h.Add(sel[i]);
        return h.ToHashCode();
    }

    MultiModel Multi()
    {
        var sel = k.Selection.Selected;
        int seen = k.History.Timeline.Count, hash = SelectionHash(sel);
        if (multi != null && multi.Seen == seen && multi.Hash == hash && ReferenceEquals(multi.Scene, k.Scene)) return multi;
        var m = new MultiModel { Seen = seen, Hash = hash, Scene = k.Scene };
        var objs = new List<ObjectData>();
        foreach (var id in sel) if (k.Scene.Get(id) is { } o) objs.Add(o);
        m.First = objs.Count > 0 ? objs[0].Id : ObjectId.None;
        m.Title = $"{objs.Count} objects";
        // "2 Pine, 1 Rock": by name, without the copies' numbers, the most first
        var kinds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var o in objs) kinds[Stem(o.Name)] = kinds.GetValueOrDefault(Stem(o.Name)) + 1;
        m.Kinds = string.Join(", ", kinds.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).Select(kv => $"{kv.Value} {kv.Key}"));
        foreach (var o in objs) m.Chips.Add((o.Id, o.Name, "only " + k.Scene.PathOf(o.Id)));
        if (objs.Count == 0) return multi = m;

        // the components they all have (the first of each type), in the first one's order
        var refs = objs.Select(o => Ref(o.Id)).ToArray();
        var types = new List<string>();
        foreach (var comp in objs[0].Components) if (!types.Contains(comp.Type)) types.Add(comp.Type);
        foreach (var type in types)
        {
            if (!objs.All(o => o.GetComponent(type) != null)) continue;
            var comps = objs.Select(o => o.GetComponent(type)).ToArray();
            var first = comps[0];
            var card = new CardModel
            {
                Comp = first, Address = $"{refs[0]}.{type}", FoldId = "card " + type, Title = type, Nice = Words(type, true),
                On = comps.All(cp => cp.Get(LiveScene.EnabledKey) is not { Kind: ValueKind.Bool, AsBool: false }),
            };
            if (type != "Transform")
            {
                card.EnabledId = "enabled " + type;
                card.OffAll = refs.Select(r => $"set {r}.{type}.{LiveScene.EnabledKey} false").ToArray();
                card.OnAll = refs.Select(r => $"clear {r}.{type}.{LiveScene.EnabledKey}").ToArray();
            }
            var fields = CardFields(first);
            card.Summary = Summary(first, fields);
            foreach (var f in fields)
            {
                var fm = MakeField(first, type, card.Address, f);
                fm.Addresses = refs.Select(r => $"{r}.{type}.{f.name}").ToArray();
                var values = comps.Select(cp => cp.Get(f.name) ?? f.fallback ?? Value.Null).ToArray();
                fm.Mixed = values.Any(v => !Value.Same(v, values[0]));
                if (fm.PartIds != null)
                {
                    fm.Vectors = values.Select(v => v.TryVector3(out var vv) ? vv : fm.Vector).ToArray();
                    for (int axis = 0; axis < 3; axis++)
                        if (fm.Vectors.Any(v => Part(v, axis) != Part(fm.Vectors[0], axis))) fm.PartText[axis] = "\u2014";
                    if (fm.One && fm.Mixed)
                    {
                        // one number only while it's one number on every one of them
                        bool stillOne = f.name == "localScale" ? fm.Vectors.All(v => v.X == v.Y && v.Y == v.Z) : fm.Vectors.All(v => v.X == 0 && v.Z == 0);
                        if (stillOne) fm.OneText = "\u2014"; else fm.One = false;
                    }
                }
                else if (fm.Mixed && fm.Value.Kind != ValueKind.Bool) fm.Text = "\u2014";
                card.Fields.Add(fm);
            }
            PairFields(card.Fields, card.Lines);
            m.Cards.Add(card);
        }
        // the components only some of them have
        var some = new List<string>();
        foreach (var o in objs)
            foreach (var comp in o.Components)
                if (!some.Contains(comp.Type) && !objs.All(x => x.GetComponent(comp.Type) != null)) some.Add(comp.Type);
        foreach (var type in some)
        {
            var having = objs.Where(o => o.GetComponent(type) != null).ToList();
            m.Some.Add(($"{Words(type, true)} · on {having.Count} of {objs.Count}", "select only " + type, "select " + string.Join(" ", having.Select(o => Ref(o.Id)))));
        }
        return multi = m;
    }

    static float Part(System.Numerics.Vector3 v, int axis) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;

    void MultiInspector(Rect r)
    {
        var c = ui.Canvas;
        var m = Multi();
        float x = r.X + 14, w = r.W - 28, y = r.Y + 10;
        c.Text(x, y, m.Title, Theme.Text, TextSize.Large);
        y += c.LineHeight(TextSize.Large) + 1;
        var clip = c.ClipWithin(new Rect(x, y, w, 18));
        c.Text(x, y, m.Kinds, Theme.Dim, TextSize.Small);
        c.Clip(clip);
        y += c.LineHeight(TextSize.Small) + 8;
        // a chip per object: a click narrows the selection to it
        float cx = x;
        int shownChips = 0;
        foreach (var (id, name, widget) in m.Chips)
        {
            float cw = MathF.Min(w, c.Measure(name, TextSize.Small) + 18);
            if (cx + cw > x + w) { cx = x; y += 28; }
            if (shownChips >= 12) break;
            var chip = new Rect(cx, y, cw, 24);
            ui.Place(widget, chip);
            bool hover = chip.Contains(ui.Input.Pointer);
            if (hover) ui.Over(chip);
            c.RoundFill(chip, 8, hover ? new Color(1, 1, 1, 0.18f) : Theme.Accent with { a = 0.55f });
            var cut = c.ClipWithin(chip);
            c.Text(chip.X + 9, ui.TextY(chip, TextSize.Small), name, Theme.Text, TextSize.Small);
            c.Clip(cut);
            if (ui.Clicked(chip)) Commands.Send("select " + Ref(id));
            cx += cw + 5;
            shownChips++;
        }
        y += 24 + 10;
        Rule(r, y);
        var list = new Rect(r.X, y + 1, r.W, Math.Max(0, r.Bottom - 8 - y - 1));
        float top = ui.BeginScroll(list, "inspector");
        var was = c.ClipWithin(list);
        float cy = Cards(r, list, top + 4, m.First, m.Cards);
        if (m.Cards.Count == 0) { c.Text(x, cy + 4, "They have nothing in common.", Theme.Dim); cy += 28; }
        if (m.Some.Count > 0)
        {
            cy += 6;
            c.Text(x, cy, "ON ONLY SOME", Theme.Dim, TextSize.Small);
            cy += 20;
            foreach (var (text, widget, select) in m.Some)
            {
                var row = new Rect(x, cy, w, 24);
                var cut = c.ClipWithin(row);
                c.Text(x, ui.TextY(row, TextSize.Small), text, Theme.Text, TextSize.Small);
                c.Clip(cut);
                const string only = "select only those";
                float lw = c.Measure(only, TextSize.Small);
                var link = new Rect(row.Right - lw - 4, row.Y, lw + 4, row.H);
                ui.Place(widget, link);
                bool hover = link.Contains(ui.Input.Pointer);
                c.Text(link.X + 2, ui.TextY(row, TextSize.Small), only, hover ? Theme.Text : Theme.Accent, TextSize.Small);
                if (ui.Clicked(link)) Commands.Send(select);
                cy += 26;
            }
        }
        c.Clip(was);
        ui.EndScroll(list, "inspector", cy - top + 8);
        if (hoveredField is { } hf) FieldCard(hf.comp, hf.field, hf.tooltip, hf.fallback, hoveredAt, r);
        hoveredField = null;
    }
}
