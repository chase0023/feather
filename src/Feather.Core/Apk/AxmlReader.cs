using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Feather.Core.Apk;

public sealed class AxmlAttribute
{
    public string Namespace { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string? RawValue { get; init; }
    public string? StringValue { get; init; }
    public int? IntValue { get; init; }
    public bool? BoolValue { get; init; }
    public int DataType { get; init; }
    public int ResourceId { get; init; }
}

public sealed class AxmlElement
{
    public string Namespace { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public List<AxmlAttribute> Attributes { get; } = new();
    public List<AxmlElement> Children { get; } = new();

    public AxmlAttribute? Attribute(string name, string? androidNamespace = null) =>
        Attributes.FirstOrDefault(a =>
            string.Equals(a.Name, name, StringComparison.Ordinal) &&
            (androidNamespace is null ||
             string.Equals(a.Namespace, androidNamespace, StringComparison.Ordinal)));
}

/// <summary>Decoded Android binary XML (AXML).</summary>
public sealed class AxmlDocument
{
    public AxmlElement Root { get; init; } = new();
}

/// <summary>Reads the compiled AndroidManifest.xml stored inside an APK.</summary>
public static class AxmlReader
{
    public const string AndroidNamespace = "http://schemas.android.com/apk/res/android";

    private const string UnreadableMessage = "The APK contains an unreadable AndroidManifest.xml.";
    private const string UnreadableHint =
        "The manifest is not valid Android binary XML. It may be truncated, or it was written by a packer Feather does not understand.";

    /// <summary>
    /// Android resource IDs for the attributes Feather reads, used when a manifest hides the attribute name.
    /// </summary>
    private static readonly Dictionary<int, string> AttributeNamesByResourceId = new()
    {
        [0x0101021b] = "versionCode",
        [0x0101021c] = "versionName",
        [0x0101020c] = "minSdkVersion",
        [0x01010270] = "targetSdkVersion",
        [0x01010572] = "compileSdkVersion",
        [0x01010001] = "label",
        [0x01010003] = "name",
    };

    public static AxmlDocument Parse(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length < 8)
        {
            throw new FeatherException(UnreadableMessage, UnreadableHint);
        }

        return new Parser(data).Parse();
    }

    /// <summary>Single-use decoder for one manifest buffer.</summary>
    private sealed class Parser
    {
        private const ushort ResStringPoolType = 0x0001;
        private const ushort ResXmlType = 0x0003;
        private const ushort ResXmlStartNamespaceType = 0x0100;
        private const ushort ResXmlEndNamespaceType = 0x0101;
        private const ushort ResXmlStartElementType = 0x0102;
        private const ushort ResXmlEndElementType = 0x0103;
        private const ushort ResXmlCdataType = 0x0104;
        private const ushort ResXmlResourceMapType = 0x0180;

        private const int NodeHeaderSize = 16;
        private const int StringPoolHeaderSize = 28;
        private const int MinAttributeSize = 20;
        private const int AttributeExtSize = 20;
        private const int MaxDepth = 128;
        private const int MaxElements = 20000;

        private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);

        private readonly byte[] _data;
        private readonly List<string?> _strings = new();
        private readonly List<(string Prefix, string Uri)> _namespaces = new();
        private int[] _resourceIds = Array.Empty<int>();

        internal Parser(byte[] data) => _data = data;

        internal AxmlDocument Parse()
        {
            if (U16(0) != ResXmlType)
            {
                throw Malformed();
            }

            int end = _data.Length;
            uint declaredSize = U32(4);
            if (declaredSize >= 8 && declaredSize <= (uint)end)
            {
                end = (int)declaredSize;
            }

            int offset = U16(2);
            if (offset < 8 || offset > end)
            {
                offset = 8;
            }

            var stack = new List<AxmlElement>(16);
            AxmlElement? root = null;
            var elementCount = 0;

            while (offset + 8 <= end)
            {
                ushort type = U16(offset);
                uint size = U32(offset + 4);
                if (size < 8 || size > (uint)(end - offset))
                {
                    throw Malformed();
                }

                int chunkSize = (int)size;

                switch (type)
                {
                    case ResStringPoolType:
                        ReadStringPool(offset, chunkSize);
                        break;

                    case ResXmlResourceMapType:
                        ReadResourceMap(offset, chunkSize);
                        break;

                    case ResXmlStartNamespaceType:
                        ReadNamespace(offset, chunkSize, push: true);
                        break;

                    case ResXmlEndNamespaceType:
                        ReadNamespace(offset, chunkSize, push: false);
                        break;

                    case ResXmlStartElementType:
                    {
                        if (++elementCount > MaxElements)
                        {
                            throw Malformed();
                        }

                        AxmlElement element = ReadStartElement(offset, chunkSize);
                        if (stack.Count == 0)
                        {
                            root ??= element;
                        }
                        else
                        {
                            stack[^1].Children.Add(element);
                        }

                        stack.Add(element);
                        if (stack.Count > MaxDepth)
                        {
                            throw Malformed();
                        }

                        break;
                    }

                    case ResXmlEndElementType:
                        if (chunkSize < NodeHeaderSize)
                        {
                            throw Malformed();
                        }

                        if (stack.Count > 0)
                        {
                            stack.RemoveAt(stack.Count - 1);
                        }

                        break;

                    case ResXmlCdataType:
                        // The public tree has no text node, so character data is validated and skipped.
                        if (chunkSize < NodeHeaderSize)
                        {
                            throw Malformed();
                        }

                        break;

                    default:
                        // Unknown chunk types are skipped so newer manifests still decode.
                        break;
                }

                offset += chunkSize;
            }

            if (root is null)
            {
                throw Malformed();
            }

            return new AxmlDocument { Root = root };
        }

        private void ReadStringPool(int start, int chunkSize)
        {
            if (chunkSize < StringPoolHeaderSize)
            {
                throw Malformed();
            }

            int headerSize = U16(start + 2);
            if (headerSize < StringPoolHeaderSize || headerSize > chunkSize)
            {
                headerSize = StringPoolHeaderSize;
            }

            long stringCount = U32(start + 8);
            long styleCount = U32(start + 12);
            uint flags = U32(start + 16);
            long stringsStart = U32(start + 20);
            long stylesStart = U32(start + 24);

            if (stringCount > chunkSize ||
                styleCount > chunkSize ||
                headerSize + (stringCount + styleCount) * 4L > chunkSize ||
                stringsStart > chunkSize)
            {
                throw Malformed();
            }

            bool utf8 = (flags & 0x00000100u) != 0;
            int stringsBase = start + (int)stringsStart;
            int stringsEnd = start + chunkSize;
            if (stylesStart > stringsStart && stylesStart <= chunkSize)
            {
                stringsEnd = start + (int)stylesStart;
            }

            _strings.Clear();
            if (stringCount > 0)
            {
                _strings.Capacity = Math.Max(_strings.Capacity, (int)stringCount);
            }

            for (var i = 0; i < (int)stringCount; i++)
            {
                long offset = U32(start + headerSize + i * 4);
                long position = stringsBase + offset;
                string? value = null;
                if (offset < chunkSize && position < stringsEnd)
                {
                    value = DecodeString((int)position, stringsEnd, utf8);
                }

                _strings.Add(value);
            }
        }

        private void ReadResourceMap(int start, int chunkSize)
        {
            int headerSize = U16(start + 2);
            if (headerSize < 8 || headerSize > chunkSize)
            {
                headerSize = 8;
            }

            int count = (chunkSize - headerSize) / 4;
            if (count <= 0)
            {
                _resourceIds = Array.Empty<int>();
                return;
            }

            var ids = new int[count];
            for (var i = 0; i < count; i++)
            {
                ids[i] = unchecked((int)U32(start + headerSize + i * 4));
            }

            _resourceIds = ids;
        }

        private void ReadNamespace(int start, int chunkSize, bool push)
        {
            if (chunkSize < NodeHeaderSize + 8)
            {
                throw Malformed();
            }

            int ext = start + NodeHeaderSize;
            string prefix = GetString(U32(ext)) ?? string.Empty;
            string uri = GetString(U32(ext + 4)) ?? string.Empty;

            if (push)
            {
                if (uri.Length > 0)
                {
                    _namespaces.Add((prefix, uri));
                }

                return;
            }

            for (int i = _namespaces.Count - 1; i >= 0; i--)
            {
                if (string.Equals(_namespaces[i].Prefix, prefix, StringComparison.Ordinal) &&
                    string.Equals(_namespaces[i].Uri, uri, StringComparison.Ordinal))
                {
                    _namespaces.RemoveAt(i);
                    return;
                }
            }
        }

        private AxmlElement ReadStartElement(int start, int chunkSize)
        {
            if (chunkSize < NodeHeaderSize + AttributeExtSize)
            {
                throw Malformed();
            }

            int ext = start + NodeHeaderSize;
            uint namespaceIndex = U32(ext);
            uint nameIndex = U32(ext + 4);
            int attributeStart = U16(ext + 8);
            int attributeSize = U16(ext + 10);
            int attributeCount = U16(ext + 12);

            var element = new AxmlElement
            {
                Namespace = ResolveNamespace(namespaceIndex),
                Name = GetString(nameIndex) ?? string.Empty,
            };

            if (attributeCount == 0)
            {
                return element;
            }

            if (attributeSize < MinAttributeSize || attributeStart < AttributeExtSize)
            {
                throw Malformed();
            }

            long attributesBase = (long)ext + attributeStart;
            if (attributesBase + (long)attributeCount * attributeSize > start + chunkSize)
            {
                throw Malformed();
            }

            element.Attributes.Capacity = attributeCount;
            for (var i = 0; i < attributeCount; i++)
            {
                element.Attributes.Add(ReadAttribute((int)attributesBase + i * attributeSize));
            }

            return element;
        }

        private AxmlAttribute ReadAttribute(int offset)
        {
            uint namespaceIndex = U32(offset);
            uint nameIndex = U32(offset + 4);
            uint rawIndex = U32(offset + 8);
            int dataType = U8(offset + 15);
            uint data = U32(offset + 16);

            int resourceId = GetResourceId(nameIndex);
            if (resourceId == 0 && nameIndex >= (uint)_strings.Count && (nameIndex >> 24) == 0x01u)
            {
                // Some packers store the resource ID where the attribute name's string index belongs.
                resourceId = unchecked((int)nameIndex);
            }

            string name = GetString(nameIndex) ?? string.Empty;
            if (name.Length == 0 && resourceId != 0)
            {
                name = AttributeNamesByResourceId.TryGetValue(resourceId, out var known)
                    ? known
                    : "0x" + resourceId.ToString("X8", CultureInfo.InvariantCulture);
            }

            string namespaceUri = ResolveNamespace(namespaceIndex);
            if (namespaceUri.Length == 0 && ((uint)resourceId >> 24) == 0x01u)
            {
                namespaceUri = AndroidNamespace;
            }

            string? rawValue = GetString(rawIndex);
            string? stringValue = null;
            int? intValue = null;
            bool? boolValue = null;

            switch (dataType)
            {
                case 0x03: // TYPE_STRING
                    stringValue = GetString(data);
                    rawValue ??= stringValue;
                    break;

                case 0x10: // TYPE_INT_DEC
                    intValue = unchecked((int)data);
                    stringValue = intValue.Value.ToString(CultureInfo.InvariantCulture);
                    break;

                case 0x11: // TYPE_INT_HEX
                    intValue = unchecked((int)data);
                    stringValue = "0x" + data.ToString("x", CultureInfo.InvariantCulture);
                    break;

                case 0x12: // TYPE_INT_BOOLEAN
                    boolValue = data != 0;
                    intValue = boolValue.Value ? 1 : 0;
                    stringValue = boolValue.Value ? "true" : "false";
                    break;

                case 0x01: // TYPE_REFERENCE
                    // A resource reference has no literal string; the ID lives in the resource map.
                    break;

                case 0x04: // TYPE_FLOAT
                    stringValue = BitConverter.Int32BitsToSingle(unchecked((int)data))
                        .ToString(CultureInfo.InvariantCulture);
                    break;
            }

            return new AxmlAttribute
            {
                Namespace = namespaceUri,
                Name = name,
                RawValue = rawValue,
                StringValue = stringValue,
                IntValue = intValue,
                BoolValue = boolValue,
                DataType = dataType,
                ResourceId = resourceId,
            };
        }

        private string ResolveNamespace(uint index)
        {
            string? value = GetString(index);
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            for (int i = _namespaces.Count - 1; i >= 0; i--)
            {
                if (string.Equals(_namespaces[i].Prefix, value, StringComparison.Ordinal))
                {
                    return _namespaces[i].Uri;
                }
            }

            return value;
        }

        private string? GetString(uint index)
        {
            if (index >= (uint)_strings.Count)
            {
                return null;
            }

            return _strings[(int)index];
        }

        private int GetResourceId(uint index)
        {
            if (index >= (uint)_resourceIds.Length)
            {
                return 0;
            }

            return _resourceIds[(int)index];
        }

        private string? DecodeString(int offset, int end, bool utf8)
        {
            int position = offset;
            if (utf8)
            {
                int byteLength = ReadUtf8Length(ref position, end);
                if (byteLength < 0)
                {
                    return null;
                }

                // The UTF-16 length that follows is not needed to decode the UTF-8 bytes.
                if (ReadUtf8Length(ref position, end) < 0)
                {
                    return null;
                }

                if ((long)position + byteLength > end)
                {
                    return null;
                }

                return Utf8.GetString(_data, position, byteLength);
            }

            int charLength = ReadUtf16Length(ref position, end);
            if (charLength < 0)
            {
                return null;
            }

            long byteLength16 = (long)charLength * 2;
            if (position + byteLength16 > end)
            {
                return null;
            }

            return Encoding.Unicode.GetString(_data, position, (int)byteLength16);
        }

        private int ReadUtf8Length(ref int position, int end)
        {
            if (position < 0 || position >= end)
            {
                return -1;
            }

            int first = _data[position++];
            if ((first & 0x80) == 0)
            {
                return first;
            }

            if (position >= end)
            {
                return -1;
            }

            return ((first & 0x7F) << 8) | _data[position++];
        }

        private int ReadUtf16Length(ref int position, int end)
        {
            if (position < 0 || (long)position + 2 > end)
            {
                return -1;
            }

            int first = _data[position] | (_data[position + 1] << 8);
            position += 2;
            if ((first & 0x8000) == 0)
            {
                return first;
            }

            if ((long)position + 2 > end)
            {
                return -1;
            }

            int second = _data[position] | (_data[position + 1] << 8);
            position += 2;
            return ((first & 0x7FFF) << 16) | second;
        }

        private ushort U16(int offset)
        {
            if (offset < 0 || (long)offset + 2 > _data.Length)
            {
                throw Malformed();
            }

            return BinaryPrimitives.ReadUInt16LittleEndian(_data.AsSpan(offset, 2));
        }

        private uint U32(int offset)
        {
            if (offset < 0 || (long)offset + 4 > _data.Length)
            {
                throw Malformed();
            }

            return BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(offset, 4));
        }

        private byte U8(int offset)
        {
            if (offset < 0 || offset >= _data.Length)
            {
                throw Malformed();
            }

            return _data[offset];
        }

        private static FeatherException Malformed() => new(UnreadableMessage, UnreadableHint);
    }
}