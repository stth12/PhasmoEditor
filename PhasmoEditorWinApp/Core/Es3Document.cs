using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace PhasmoEditor.Core
{
    public enum Es3NodeKind { Object, Array, String, Number, Boolean, Null }
    public enum Es3KeyKind { StringKey, NumericKey, ObjectKey }

    public sealed class Es3ParseException : FormatException
    {
        public int Offset { get; }
        public Es3ParseException(string message, int offset)
            : base("ES3 syntax: " + message + " (offset " + offset + ").") { Offset = offset; }
    }

    public sealed class Es3Key
    {
        public Es3KeyKind Kind { get; }
        public Es3Node Node { get; }
        internal Es3Key(Es3Node node)
        {
            Node = node;
            Kind = node.Kind == Es3NodeKind.String ? Es3KeyKind.StringKey :
                node.Kind == Es3NodeKind.Number ? Es3KeyKind.NumericKey : Es3KeyKind.ObjectKey;
        }
    }

    public sealed class Es3Property
    {
        public Es3Key Key { get; }
        public Es3Node Value { get; }
        internal Es3Property(Es3Node key, Es3Node value) { Key = new Es3Key(key); Value = value; }
    }

    public sealed class Es3Node
    {
        private readonly string source;
        public int StartOffset { get; }
        public int Length { get; }
        public int EndOffset => StartOffset + Length;
        public Es3NodeKind Kind { get; }
        public string RawText => source.Substring(StartOffset, Length);
        public string? StringValue { get; }
        public IReadOnlyList<Es3Property> Properties { get; }
        public IReadOnlyList<Es3Node> Items { get; }
        internal Es3Node(string source, int start, int end, Es3NodeKind kind, string? value,
            List<Es3Property>? properties, List<Es3Node>? items)
        {
            this.source = source; StartOffset = start; Length = end - start; Kind = kind;
            StringValue = value;
            Properties = (properties ?? new List<Es3Property>()).AsReadOnly();
            Items = (items ?? new List<Es3Node>()).AsReadOnly();
        }
        public Es3Node RequiredProperty(string name)
        {
            if (Kind != Es3NodeKind.Object) throw new FormatException("Unsupported save structure: expected an object for " + name + ".");
            var matches = Properties.Where(p => p.Key.Kind == Es3KeyKind.StringKey && p.Key.Node.StringValue == name).ToList();
            if (matches.Count == 0) throw new FormatException("Required save field is missing: " + name + ".");
            if (matches.Count != 1) throw new FormatException("Ambiguous save field (duplicate keys): " + name + ". No changes were saved.");
            return matches[0].Value;
        }
    }

    public sealed class Es3Document
    {
        public const int MaxTextLength = 16 * 1024 * 1024;
        public const int MaxDepth = 128;
        public const int MaxNodes = 500000;
        public string OriginalText { get; }
        public Es3Node Root { get; }
        private Es3Document(string text, Es3Node root) { OriginalText = text; Root = root; }
        public static Es3Document Parse(string text)
        {
            if (text == null) throw new ArgumentNullException(nameof(text));
            if (text.Length > MaxTextLength) throw new Es3ParseException("Document exceeds size limit", 0);
            return new Es3Document(text, new Es3Parser(text).Parse());
        }
    }

    // Recursive descent over the original text; token spans include no surrounding whitespace.
    internal sealed class Es3Parser
    {
        private readonly string text;
        private int offset, nodes;
        private char Current => offset < text.Length ? text[offset] : '\0';
        public Es3Parser(string text) { this.text = text; }
        private void Fail(string message) { throw new Es3ParseException(message, offset); }
        private static bool Digit(char c) => c >= '0' && c <= '9';
        private void WhiteSpace()
        {
            while (offset < text.Length && (Current == ' ' || Current == '\t' || Current == '\r' || Current == '\n')) offset++;
        }
        private bool Take(char c) { if (offset >= text.Length || Current != c) return false; offset++; return true; }
        private void Expect(char c) { if (!Take(c)) Fail("Expected '" + c + "'"); }
        public Es3Node Parse()
        {
            if (Current == '\uFEFF') offset++;
            WhiteSpace();
            Es3Node root = Value(0);
            WhiteSpace();
            if (offset != text.Length) Fail("Unexpected trailing content");
            return root;
        }
        private Es3Node Value(int depth)
        {
            if (depth > Es3Document.MaxDepth) Fail("Nesting limit exceeded");
            if (++nodes > Es3Document.MaxNodes) Fail("Node limit exceeded");
            int start = offset;
            Es3NodeKind kind;
            string? value = null;
            List<Es3Property>? properties = null;
            List<Es3Node>? items = null;
            if (Take('{'))
            {
                kind = Es3NodeKind.Object;
                properties = new List<Es3Property>();
                WhiteSpace();
                if (!Take('}'))
                {
                    do
                    {
                        WhiteSpace();
                        if (Current != '"' && Current != '{' && Current != '-' && !Digit(Current)) Fail("Expected string, numeric or object key");
                        Es3Node key = Value(depth + 1);
                        WhiteSpace(); Expect(':'); WhiteSpace();
                        properties.Add(new Es3Property(key, Value(depth + 1)));
                        WhiteSpace();
                        if (Take('}')) break;
                        Expect(',');
                    } while (true);
                }
            }
            else if (Take('['))
            {
                kind = Es3NodeKind.Array;
                items = new List<Es3Node>(); WhiteSpace();
                if (!Take(']'))
                {
                    do
                    {
                        WhiteSpace(); items.Add(Value(depth + 1)); WhiteSpace();
                        if (Take(']')) break;
                        Expect(',');
                    } while (true);
                }
            }
            else if (Current == '"') { kind = Es3NodeKind.String; value = ReadString(); }
            else if (Current == '-' || Digit(Current)) { kind = Es3NodeKind.Number; Number(); }
            else if (Current == 't') { Literal("true"); kind = Es3NodeKind.Boolean; }
            else if (Current == 'f') { Literal("false"); kind = Es3NodeKind.Boolean; }
            else if (Current == 'n') { Literal("null"); kind = Es3NodeKind.Null; }
            else { Fail("Expected value"); throw new InvalidOperationException(); }
            return new Es3Node(text, start, offset, kind, value, properties, items);
        }
        private void Literal(string literal)
        {
            foreach (char c in literal) Expect(c);
        }
        private void Number()
        {
            Take('-');
            if (!Take('0'))
            {
                if (!Digit(Current)) Fail("Expected number");
                while (Digit(Current)) offset++;
            }
            if (Take('.'))
            {
                if (!Digit(Current)) Fail("Expected fractional digits");
                while (Digit(Current)) offset++;
            }
            if (Take('e') || Take('E'))
            {
                if (!Take('+')) Take('-');
                if (!Digit(Current)) Fail("Expected exponent digits");
                while (Digit(Current)) offset++;
            }
        }
        private string ReadString()
        {
            Expect('"');
            var result = new StringBuilder();
            while (offset < text.Length)
            {
                char c = text[offset++];
                if (c == '"') return result.ToString();
                if (c < 0x20) Fail("Unescaped control character");
                if (c == '\\')
                {
                    if (offset == text.Length) Fail("Truncated escape");
                    char escape = text[offset++];
                    switch (escape)
                    {
                        case '"': c = '"'; break;
                        case '\\': c = '\\'; break;
                        case '/': c = '/'; break;
                        case 'b': c = '\b'; break;
                        case 'f': c = '\f'; break;
                        case 'n': c = '\n'; break;
                        case 'r': c = '\r'; break;
                        case 't': c = '\t'; break;
                        case 'u':
                            int code = 0;
                            for (int i = 0; i < 4; i++)
                            {
                                if (offset == text.Length) Fail("Truncated Unicode escape");
                                char h = text[offset++];
                                int digit = h >= '0' && h <= '9' ? h - '0' : h >= 'a' && h <= 'f' ? h - 'a' + 10 : h >= 'A' && h <= 'F' ? h - 'A' + 10 : -1;
                                if (digit < 0) Fail("Invalid Unicode escape");
                                code = code * 16 + digit;
                            }
                            c = (char)code; break;
                        default: Fail("Unknown escape"); break;
                    }
                }
                result.Append(c);
            }
            throw new Es3ParseException("Unterminated string", offset);
        }
    }

    public sealed class Es3TextEditor
    {
        private sealed class Replacement
        {
            public required Es3Node Node;
            public required string Text;
            public required string[] Path;
        }
        private readonly Es3Document document;
        private readonly List<Replacement> replacements = new List<Replacement>();
        public Es3TextEditor(Es3Document document) { this.document = document ?? throw new ArgumentNullException(nameof(document)); }
        public void SetInteger(int value, params string[] path)
        {
            if (path == null || path.Length == 0) throw new ArgumentException("A field path is required.");
            Es3Node node = Resolve(document, path);
            if (node.Kind != Es3NodeKind.Number || !int.TryParse(node.RawText, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int oldValue))
                throw new FormatException("Unsupported numeric save field: " + string.Join("/", path) + ".");
            if (replacements.Any(r => r.Node.StartOffset < node.EndOffset && node.StartOffset < r.Node.EndOffset))
                throw new InvalidOperationException("Overlapping ES3 replacements.");
            if (oldValue == value) return;
            replacements.Add(new Replacement { Node = node, Text = value.ToString(CultureInfo.InvariantCulture), Path = (string[])path.Clone() });
        }
        private static Es3Node Resolve(Es3Document doc, string[] path)
        {
            Es3Node node = doc.Root;
            foreach (string part in path) node = node.RequiredProperty(part);
            return node;
        }
        public string Apply()
        {
            var ordered = replacements.OrderBy(r => r.Node.StartOffset).ToList();
            int end = 0;
            foreach (var r in ordered)
            {
                if (r.Node.StartOffset < end || r.Node.EndOffset > document.OriginalText.Length) throw new InvalidOperationException("Invalid ES3 replacement range.");
                end = r.Node.EndOffset;
            }
            var output = new StringBuilder(document.OriginalText);
            foreach (var r in ordered.AsEnumerable().Reverse())
            {
                output.Remove(r.Node.StartOffset, r.Node.Length);
                output.Insert(r.Node.StartOffset, r.Text);
            }
            string result = output.ToString();
            Es3Document parsed = Es3Document.Parse(result);
            int originalOffset = 0, resultOffset = 0;
            foreach (var r in ordered)
            {
                int count = r.Node.StartOffset - originalOffset;
                if (string.CompareOrdinal(document.OriginalText, originalOffset, result, resultOffset, count) != 0 || Resolve(parsed, r.Path).RawText != r.Text)
                    throw new InvalidOperationException("ES3 edit verification failed.");
                originalOffset = r.Node.EndOffset;
                resultOffset += count + r.Text.Length;
            }
            if (document.OriginalText.Length - originalOffset != result.Length - resultOffset ||
                string.CompareOrdinal(document.OriginalText, originalOffset, result, resultOffset, result.Length - resultOffset) != 0)
                throw new InvalidOperationException("Unchanged ES3 text verification failed.");
            return result;
        }
    }
}
