using System.Text;

namespace Watchtower.Gsi.Steam;

/// <summary>A block of Valve KeyValues ("VDF"): string values and nested blocks, keys case-insensitive.</summary>
public sealed class VdfNode
{
    public Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, VdfNode> Children { get; } = new(StringComparer.OrdinalIgnoreCase);

    public string? Value(string key) => Values.TryGetValue(key, out var value) ? value : null;

    public VdfNode? Child(string key) => Children.TryGetValue(key, out var child) ? child : null;
}

/// <summary>
/// Minimal, read-only parser for Valve's text KeyValues format (libraryfolders.vdf, appmanifest_*.acf,
/// video.txt): quoted or bare tokens, nested blocks, // comments, [$CONDITIONAL] markers and \\ \" \n \t escapes.
/// </summary>
public static class VdfParser
{
    public static VdfNode Parse(string text)
    {
        var tokenizer = new Tokenizer(text);
        var root = new VdfNode();
        ParseBlock(tokenizer, root, isRoot: true);
        return root;
    }

    private static void ParseBlock(Tokenizer tokenizer, VdfNode node, bool isRoot)
    {
        while (true)
        {
            var key = tokenizer.Next();
            if (key.Kind == TokenKind.End)
            {
                if (!isRoot)
                {
                    throw new FormatException("Unexpected end of VDF inside a block");
                }

                return;
            }

            if (key.Kind == TokenKind.Close)
            {
                if (isRoot)
                {
                    throw new FormatException("Unbalanced '}' in VDF");
                }

                return;
            }

            if (key.Kind != TokenKind.String)
            {
                throw new FormatException("Expected a key in VDF");
            }

            var next = tokenizer.Next();
            switch (next.Kind)
            {
                case TokenKind.Open:
                    var child = new VdfNode();
                    ParseBlock(tokenizer, child, isRoot: false);
                    node.Children[key.Text] = child;
                    break;
                case TokenKind.String:
                    node.Values[key.Text] = next.Text;
                    break;
                default:
                    throw new FormatException($"Expected a value or block after key '{key.Text}'");
            }
        }
    }

    private enum TokenKind
    {
        String,
        Open,
        Close,
        End,
    }

    private readonly record struct Token(TokenKind Kind, string Text);

    private sealed class Tokenizer(string text)
    {
        private int _pos;

        public Token Next()
        {
            while (true)
            {
                SkipWhitespaceAndComments();
                if (_pos >= text.Length)
                {
                    return new Token(TokenKind.End, string.Empty);
                }

                var c = text[_pos];
                switch (c)
                {
                    case '{':
                        _pos++;
                        return new Token(TokenKind.Open, "{");
                    case '}':
                        _pos++;
                        return new Token(TokenKind.Close, "}");
                    case '[':
                        // Platform conditional such as [$WIN32]: ignore it.
                        var end = text.IndexOf(']', _pos);
                        _pos = end < 0 ? text.Length : end + 1;
                        continue;
                    case '"':
                        return new Token(TokenKind.String, ReadQuoted());
                    default:
                        return new Token(TokenKind.String, ReadBare());
                }
            }
        }

        private void SkipWhitespaceAndComments()
        {
            while (_pos < text.Length)
            {
                if (char.IsWhiteSpace(text[_pos]))
                {
                    _pos++;
                }
                else if (text[_pos] == '/' && _pos + 1 < text.Length && text[_pos + 1] == '/')
                {
                    var newline = text.IndexOf('\n', _pos);
                    _pos = newline < 0 ? text.Length : newline + 1;
                }
                else
                {
                    return;
                }
            }
        }

        private string ReadQuoted()
        {
            _pos++; // opening quote
            var builder = new StringBuilder();
            while (_pos < text.Length)
            {
                var c = text[_pos++];
                if (c == '"')
                {
                    return builder.ToString();
                }

                if (c == '\\' && _pos < text.Length)
                {
                    var escaped = text[_pos++];
                    builder.Append(escaped switch
                    {
                        'n' => '\n',
                        't' => '\t',
                        _ => escaped, // \\ and \" (and anything else) map to the character itself
                    });
                    continue;
                }

                builder.Append(c);
            }

            throw new FormatException("Unterminated quoted string in VDF");
        }

        private string ReadBare()
        {
            var start = _pos;
            while (_pos < text.Length && !char.IsWhiteSpace(text[_pos]) && text[_pos] is not ('{' or '}' or '"'))
            {
                _pos++;
            }

            return text[start.._pos];
        }
    }
}
