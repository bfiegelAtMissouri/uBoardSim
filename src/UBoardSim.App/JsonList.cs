// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using System.Text.Json;

namespace UBoardSim.App;

/// <summary>Changes one item of a list in a settings file that people edit too: the rest of the text stays as it is, comments
/// and trailing commas included.</summary>
public static class JsonList
{
    private static readonly JsonReaderOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>
    /// Puts <paramref name="item"/> (JSON text) in the list, in place of the item whose <paramref name="key"/> is
    /// <paramref name="value"/>, or else first. The list is the file's own, or <paramref name="property"/>'s. Returns the new
    /// text, or null when the text has no such list or is not JSON.
    /// </summary>
    public static string? Set(string text, string? property, string key, string value, string item)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text.TrimStart('\uFEFF'));
        try
        {
            var reader = new Utf8JsonReader(bytes, Lenient);
            if (!FindList(ref reader, property))
            {
                return null;
            }
            int start = (int)reader.BytesConsumed, first = start, end = start;
            bool empty = true;
            while (reader.Read() && JsonTokenType.EndArray != reader.TokenType)
            {
                empty = false;
                int from = (int)reader.TokenStartIndex;
                bool ours = JsonTokenType.StartObject == reader.TokenType && Has(ref reader, key, value);
                reader.Skip();
                if (ours)
                {
                    (first, end) = (from, (int)reader.BytesConsumed);
                }
            }
            while (reader.Read())
            {
                // The rest has to be JSON too.
            }
            string before = Encoding.UTF8.GetString(bytes, 0, first), after = Encoding.UTF8.GetString(bytes, end, bytes.Length - end);
            return first < end ? before + item + after : before + "\n" + item + (empty ? "" : ",") + after;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Moves to the start of the list.</summary>
    private static bool FindList(ref Utf8JsonReader reader, string? property)
    {
        if (!reader.Read())
        {
            return false;
        }
        if (null == property)
        {
            return JsonTokenType.StartArray == reader.TokenType;
        }
        if (JsonTokenType.StartObject != reader.TokenType)
        {
            return false;
        }
        while (reader.Read() && JsonTokenType.PropertyName == reader.TokenType)
        {
            bool found = reader.ValueTextEquals(property);
            reader.Read();
            if (found)
            {
                return JsonTokenType.StartArray == reader.TokenType;
            }
            reader.Skip();
        }
        return false;
    }

    /// <summary>Whether the object the reader is at has a property with a text value. The reader stays.</summary>
    private static bool Has(ref Utf8JsonReader at, string key, string value)
    {
        var reader = at;
        while (reader.Read() && JsonTokenType.PropertyName == reader.TokenType)
        {
            bool named = reader.ValueTextEquals(key);
            reader.Read();
            if (named && JsonTokenType.String == reader.TokenType && reader.ValueTextEquals(value))
            {
                return true;
            }
            reader.Skip();
        }
        return false;
    }
}
