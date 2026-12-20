using System.Globalization;

namespace Kettle.Kernel;

public sealed partial class CommandText
{
    /// <summary>The rest of <c>set Obj.Type.field[N][.member] value</c>: one item of a list (see <see cref="SetItem"/>).</summary>
    Answer SetItemLine(Scanner s, ObjectData o, ComponentData c, string field, Who who)
    {
        string digits = s.Until(']');
        if (!int.TryParse(digits.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int i)) throw new CommandError($"\"{digits}\" isn't an item number");
        s.Expect(']');
        string member = s.TryChar('.') ? s.Identifier() : null;
        var v = s.Value(k);
        s.End();
        k.Do(new SetItem(k.ActiveScene, o.Id, c.Id, field, i, member, v), who);
        return Answer.Yes($"set {o.Name}.{c.Type}.{field}[{i}]{(member == null ? "" : "." + member)} {v.ToJson()}" + LiveNotes());
    }
}
