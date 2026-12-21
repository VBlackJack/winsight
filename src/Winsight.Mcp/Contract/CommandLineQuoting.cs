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

using System.Text;

namespace Winsight.Mcp.Contract;

/// <summary>
/// Builds one Windows command line from separate arguments, so that the C
/// runtime of the launched process reads back exactly the same arguments.
/// </summary>
internal static class CommandLineQuoting
{
    private const char Quote = '"';
    private const char Backslash = '\\';

    private static readonly char[] NeedsQuoting = [' ', '\t', '\n', '\v', Quote];

    public static string Join(IEnumerable<string> arguments) => string.Join(' ', arguments.Select(QuoteArgument));

    private static string QuoteArgument(string argument)
    {
        if (argument.Length > 0 && argument.IndexOfAny(NeedsQuoting) < 0)
        {
            return argument;
        }

        StringBuilder quoted = new();
        quoted.Append(Quote);
        int backslashes = 0;
        foreach (char current in argument)
        {
            if (current == Backslash)
            {
                backslashes++;
                continue;
            }

            // Backslashes are literal except before a quote, where each needs its own escape.
            quoted.Append(Backslash, current == Quote ? (backslashes * 2) + 1 : backslashes);
            quoted.Append(current);
            backslashes = 0;
        }

        quoted.Append(Backslash, backslashes * 2);
        quoted.Append(Quote);
        return quoted.ToString();
    }
}
