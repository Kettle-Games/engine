using System;
using System.IO;
using System.Linq;
using System.Text;

namespace Kettle.XrMock
{
    /// <summary>
    /// Writes a minimal x64 PE DLL whose exports are jump stubs: export i is <c>jmp qword ptr [slot i]</c>, and the
    /// slots live in a writable section exported as <c>kettle_slots</c>. After loading the DLL, managed code writes
    /// function pointers (from [UnmanagedCallersOnly] methods) into the slots, so native code that loads the DLL by
    /// name (here: SDL loading an "OpenXR loader") calls straight into C#. No compiler or linker needed; no imports,
    /// no entry point, position-independent code (a relocation section with one empty block lets it load anywhere).
    /// </summary>
    public static class TrampolineDll
    {
        public const string SlotsExport = "kettle_slots";
        const int FileAlign = 0x200, SectAlign = 0x1000, HeaderSize = 0x200;

        static int AlignUp(int v, int a) => (v + a - 1) / a * a;

        /// <summary>Returns the DLL's bytes; slot i belongs to <paramref name="names"/>[i].</summary>
        public static byte[] Build(string dllName, string[] names)
        {
            int n = names.Length;
            // ---- section contents
            var text = new byte[n * 8];
            int textRva = SectAlign;
            int dataRva = textRva + AlignUp(text.Length, SectAlign);
            int dataSize = n * 8;
            int edataRva = dataRva + AlignUp(dataSize, SectAlign);

            // export directory: [dir 40][EAT (n+1)*4][names (n+1)*4][ordinals (n+1)*2][dll name][export names]
            var exportNames = names.Concat(new[] { SlotsExport }).ToArray();
            int total = n + 1;
            var sorted = Enumerable.Range(0, total).OrderBy(i => exportNames[i], StringComparer.Ordinal).ToArray();
            int eatOff = 40, namesOff = eatOff + total * 4, ordOff = namesOff + total * 4, strOff = ordOff + total * 2;
            var strings = new MemoryStream();
            int dllNameRva = edataRva + strOff + (int)strings.Length;
            strings.Write(Encoding.ASCII.GetBytes(dllName + "\0"));
            var nameRvas = new int[total];
            for (int i = 0; i < total; i++)
            {
                nameRvas[i] = edataRva + strOff + (int)strings.Length;
                strings.Write(Encoding.ASCII.GetBytes(exportNames[i] + "\0"));
            }
            var edata = new byte[strOff + strings.Length];
            using (var w = new BinaryWriter(new MemoryStream(edata)))
            {
                w.Write(0); w.Write(0); w.Write((short)0); w.Write((short)0);
                w.Write(dllNameRva); w.Write(1); w.Write(total); w.Write(total);
                w.Write(edataRva + eatOff); w.Write(edataRva + namesOff); w.Write(edataRva + ordOff);
                for (int i = 0; i < n; i++) w.Write(textRva + i * 8);
                w.Write(dataRva);
                foreach (int i in sorted) w.Write(nameRvas[i]);
                foreach (int i in sorted) w.Write((short)i);
                w.Write(strings.ToArray());
            }
            for (int i = 0; i < n; i++)
            {
                int at = i * 8, rip = textRva + at + 6, slot = dataRva + i * 8;
                text[at] = 0xFF; text[at + 1] = 0x25;
                BitConverter.GetBytes(slot - rip).CopyTo(text, at + 2);
                text[at + 6] = 0xCC; text[at + 7] = 0xCC;
            }
            int relocRva = edataRva + AlignUp(edata.Length, SectAlign);
            var reloc = new byte[12];
            BitConverter.GetBytes(textRva).CopyTo(reloc, 0);
            BitConverter.GetBytes(12).CopyTo(reloc, 4);   // one block, two IMAGE_REL_BASED_ABSOLUTE (padding) entries
            int imageSize = relocRva + SectAlign;

            var sections = new[]
            {
                (Name: ".text", Rva: textRva, Data: text, Flags: 0x60000020u),
                (Name: ".data", Rva: dataRva, Data: new byte[dataSize], Flags: 0xC0000040u),
                (Name: ".edata", Rva: edataRva, Data: edata, Flags: 0x40000040u),
                (Name: ".reloc", Rva: relocRva, Data: reloc, Flags: 0x42000040u),
            };

            var file = new MemoryStream();
            var o = new BinaryWriter(file);
            // DOS header
            o.Write((ushort)0x5A4D); o.Write(new byte[0x3A]); o.Write(0x40);
            // PE signature + COFF header
            o.Write(0x00004550);
            o.Write((ushort)0x8664); o.Write((ushort)sections.Length); o.Write(0); o.Write(0); o.Write(0);
            o.Write((ushort)240); o.Write((ushort)(0x0002 | 0x0020 | 0x2000));
            // optional header (PE32+)
            o.Write((ushort)0x20B); o.Write((byte)14); o.Write((byte)0);
            o.Write(AlignUp(text.Length, FileAlign)); o.Write(AlignUp(dataSize, FileAlign) + AlignUp(edata.Length, FileAlign) + FileAlign); o.Write(0);
            o.Write(0); o.Write(textRva);
            o.Write(0x180000000UL);
            o.Write(SectAlign); o.Write(FileAlign);
            o.Write((ushort)6); o.Write((ushort)0); o.Write((ushort)0); o.Write((ushort)0); o.Write((ushort)6); o.Write((ushort)0);
            o.Write(0); o.Write(imageSize); o.Write(HeaderSize); o.Write(0);
            o.Write((ushort)2); o.Write((ushort)(0x0020 | 0x0040 | 0x0100));
            o.Write(0x100000UL); o.Write(0x1000UL); o.Write(0x100000UL); o.Write(0x1000UL);
            o.Write(0); o.Write(16);
            for (int d = 0; d < 16; d++)
            {
                if (d == 0) { o.Write(edataRva); o.Write(edata.Length); }
                else if (d == 5) { o.Write(relocRva); o.Write(reloc.Length); }
                else { o.Write(0); o.Write(0); }
            }
            // section headers
            int raw = HeaderSize;
            var rawAt = new int[sections.Length];
            for (int i = 0; i < sections.Length; i++)
            {
                var s = sections[i];
                var nm = new byte[8]; Encoding.ASCII.GetBytes(s.Name).CopyTo(nm, 0);
                int rawSize = AlignUp(s.Data.Length, FileAlign);
                o.Write(nm); o.Write(s.Data.Length); o.Write(s.Rva); o.Write(rawSize); o.Write(raw);
                o.Write(0); o.Write(0); o.Write((ushort)0); o.Write((ushort)0); o.Write(s.Flags);
                rawAt[i] = raw; raw += rawSize;
            }
            if (file.Length > HeaderSize) throw new Exception("PE headers too large");
            for (int i = 0; i < sections.Length; i++)
            {
                file.Position = rawAt[i];
                o.Write(sections[i].Data);
            }
            file.SetLength(raw);
            return file.ToArray();
        }
    }
}
