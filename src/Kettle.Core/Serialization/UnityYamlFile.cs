using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Kettle.Serialization
{
    /// <summary>One <c>--- !u!classID &amp;fileID</c> document of a Unity YAML file.</summary>
    public sealed class UnityYamlDocument
    {
        /// <summary>Unity class ID from the <c>!u!</c> tag (1 GameObject, 4 Transform, 114 MonoBehaviour…); -1 when untagged (.meta).</summary>
        public int ClassId;
        /// <summary>Local file ID from the <c>&amp;</c> anchor (can be negative); 0 when absent.</summary>
        public long FileId;
        /// <summary>Header ends in <c>stripped</c> (a placeholder for an object of a prefab instance).</summary>
        public bool Stripped;
        /// <summary>The single top-level key (<c>GameObject</c>, <c>MonoBehaviour</c>…); null for headerless files (.meta).</summary>
        public string TypeName;
        /// <summary>The inner object: the value of <see cref="TypeName"/>, or the whole top mapping for headerless files.</summary>
        public YamlNode Root;
        /// <summary>The document's top-level mapping (e.g. <c>GameObject: {...}</c>).</summary>
        public YamlNode Body;
        /// <summary>Offset of the <c>---</c> header line (or of the body when headerless).</summary>
        public int Start;
        /// <summary>Offset just past the document (start of the next header, or end of file).</summary>
        public int End;

        public override string ToString() => $"!u!{ClassId} &{FileId} {TypeName}{(Stripped ? " stripped" : "")}";
    }

    /// <summary>A parsed Unity Force-Text YAML file (.unity, .prefab, .asset, .mat, .meta…).</summary>
    public sealed class UnityYamlFile
    {
        public readonly string Text;
        public readonly string Path;
        public readonly bool HasBom;
        /// <summary>"\r\n" or "\n", whichever the file uses.</summary>
        public readonly string NewLine;
        public readonly List<UnityYamlDocument> Documents = new List<UnityYamlDocument>();
        public readonly Dictionary<long, UnityYamlDocument> ByFileId = new Dictionary<long, UnityYamlDocument>();

        internal UnityYamlFile(string text, string path, bool hasBom)
        {
            Text = text;
            Path = path;
            HasBom = hasBom;
            int nl = text.IndexOf('\n');
            NewLine = nl > 0 && text[nl - 1] == '\r' ? "\r\n" : "\n";
        }

        public UnityYamlDocument this[long fileId] => ByFileId.TryGetValue(fileId, out var d) ? d : null;

        public bool TryGetDocument(long fileId, out UnityYamlDocument doc) => ByFileId.TryGetValue(fileId, out doc);

        /// <summary>The first document (the whole file for a .meta / single-object asset).</summary>
        public UnityYamlDocument First => Documents.Count > 0 ? Documents[0] : null;

        /// <summary>Reads a Unity YAML file, or a Kettle JSON file (a converted project) into the same document model.</summary>
        public static UnityYamlFile Load(string path) => Kettle.Formats.KettleFiles.Load(path);

        /// <summary>The file's bytes (BOM restored), for files that were not edited.</summary>
        public byte[] ToBytes() => UnityYaml.Encode(Text, HasBom);
    }
}
