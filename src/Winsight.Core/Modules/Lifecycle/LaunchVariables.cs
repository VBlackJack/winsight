// Copyright 2026 Julien Bombled
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//     http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

namespace Winsight.Core.Modules.Lifecycle;

/// <summary>The environment variables a launch may add or remove. Their values never leave this process.</summary>
public static class LaunchVariables
{
    public const int MaxEntries = 64;
    public const int MaxCharacters = 32_768;

    /// <summary>Why these variables are refused, or null. The text never holds a value.</summary>
    public static string? Validate(IReadOnlyDictionary<string, string?> variables)
    {
        if (variables.Count > MaxEntries)
        {
            return $"environment holds {variables.Count} entries; at most {MaxEntries} are accepted.";
        }

        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        long characters = 0;
        foreach ((string name, string? value) in variables)
        {
            if (string.IsNullOrEmpty(name))
            {
                return "environment holds an empty variable name.";
            }
            int forbidden = name.AsSpan().IndexOfAny('=', '\0');
            if (forbidden >= 0)
            {
                // What follows may be a value written into the name: only the start is quoted.
                return $"environment variable name starting with \"{name[..forbidden]}\" holds '=' or NUL.";
            }
            if (value is not null && value.Contains('\0'))
            {
                return $"environment variable \"{name}\" has a value holding NUL.";
            }
            if (!names.Add(name))
            {
                return $"environment variable \"{name}\" is given twice with different letter case.";
            }
            characters += name.Length + (value?.Length ?? 0);
        }

        return characters > MaxCharacters
            ? $"environment holds {characters} characters; at most {MaxCharacters} are accepted."
            : null;
    }

    /// <summary>The variable names, sorted, or null when there is none.</summary>
    public static IReadOnlyList<string>? Names(IReadOnlyDictionary<string, string?>? variables) =>
        variables is { Count: > 0 }
            ? variables.Keys.Order(StringComparer.OrdinalIgnoreCase).ToList()
            : null;

    /// <summary>Merge over the inherited variables; a null value removes one.</summary>
    internal static void Apply(
        IDictionary<string, string?> inherited, IReadOnlyDictionary<string, string?> variables)
    {
        foreach ((string name, string? value) in variables)
        {
            if (value is null)
            {
                inherited.Remove(name);
            }
            else
            {
                inherited[name] = value;
            }
        }
    }
}
