using System;
using System.Collections.Generic;
using System.Text;

namespace LenovoLegionToolkit.Lib.GameLibrary;

/// <summary>
/// Reads Valve's KeyValues text format (Steam's <c>libraryfolders.vdf</c> and <c>appmanifest_*.acf</c>): quoted keys,
/// each followed by a quoted value or a <c>{ … }</c> block. Keys compare ignoring case. A file that is cut off or
/// malformed gives what could be read before the problem; it never throws.
/// </summary>
public static class Vdf
{
    /// <summary>A block: each key maps to a string or to another block.</summary>
    public sealed class Node : Dictionary<string, object>
    {
        public Node() : base(StringComparer.OrdinalIgnoreCase) { }

        public string? Text(string key) => TryGetValue(key, out var value) ? value as string : null;

        public Node? Block(string key) => TryGetValue(key, out var value) ? value as Node : null;
    }

    public static Node Parse(string text)
    {
        var position = 0;
        var root = new Node();
        try
        {
            ReadBlock(text, ref position, root, topLevel: true);
        }
        catch (FormatException)
        {
            // Keep what was read.
        }

        return root;
    }

    private static void ReadBlock(string text, ref int position, Node node, bool topLevel)
    {
        while (true)
        {
            var token = NextToken(text, ref position, out var quoted);
            if (token is null)
            {
                if (topLevel)
                    return;
                throw new FormatException("Block not closed.");
            }

            if (!quoted && token == "}")
            {
                if (topLevel)
                    throw new FormatException("Unexpected '}'.");
                return;
            }

            if (!quoted)
                throw new FormatException($"Expected a key, found '{token}'.");

            var value = NextToken(text, ref position, out var valueQuoted) ?? throw new FormatException("Key without value.");
            if (!valueQuoted && value == "{")
            {
                var child = new Node();
                node[token] = child;
                ReadBlock(text, ref position, child, topLevel: false);
            }
            else if (valueQuoted)
            {
                node[token] = value;
            }
            else
            {
                throw new FormatException($"Unexpected '{value}'.");
            }
        }
    }

    /// <summary>The next quoted string, '{' or '}'; null at the end. Skips white space and // comments.</summary>
    private static string? NextToken(string text, ref int position, out bool quoted)
    {
        quoted = false;
        while (position < text.Length)
        {
            var c = text[position];
            if (char.IsWhiteSpace(c))
            {
                position++;
                continue;
            }

            if (c == '/' && position + 1 < text.Length && text[position + 1] == '/')
            {
                while (position < text.Length && text[position] != '\n')
                    position++;
                continue;
            }

            if (c is '{' or '}')
            {
                position++;
                return c.ToString();
            }

            if (c == '"')
            {
                quoted = true;
                position++;
                var builder = new StringBuilder();
                while (position < text.Length && text[position] != '"')
                {
                    if (text[position] == '\\' && position + 1 < text.Length)
                    {
                        position++;
                        builder.Append(text[position] switch { 'n' => '\n', 't' => '\t', var other => other });
                    }
                    else
                    {
                        builder.Append(text[position]);
                    }

                    position++;
                }

                if (position >= text.Length)
                    throw new FormatException("String not closed.");

                position++;
                return builder.ToString();
            }

            throw new FormatException($"Unexpected '{c}'.");
        }

        return null;
    }
}
