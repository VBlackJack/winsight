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

using System.Text.RegularExpressions;
using FluentAssertions;
using Winsight.Core.Modules.UserActivity;
using Xunit;

namespace Winsight.Core.Tests;

/// <summary>
/// Every physical dispatch must go through <see cref="SyntheticInput"/>: one that
/// does not is later taken for a person's input.
/// </summary>
public sealed partial class SyntheticInputTests
{
    private const string SolutionFile = "Winsight.slnx";
    private const string HelperCall = "SyntheticInput.Send";

    [Fact]
    public void The_bracket_is_recorded_around_the_dispatch()
    {
        uint tick = 100;
        List<(uint Start, uint End)> brackets = new();

        int result = SyntheticInput.Send(
            () =>
            {
                tick += 7;
                return 42;
            },
            () => tick,
            (start, end) => brackets.Add((start, end)));

        result.Should().Be(42);
        brackets.Should().Equal((100u, 107u));
    }

    [Fact]
    public void The_bracket_is_recorded_when_the_dispatch_throws()
    {
        List<(uint Start, uint End)> brackets = new();
        Action dispatch = () => throw new InvalidOperationException("rejected");

        Action send = () => SyntheticInput.Send(dispatch, () => 5, (start, end) => brackets.Add((start, end)));

        send.Should().Throw<InvalidOperationException>();
        brackets.Should().Equal((5u, 5u));
    }

    [Fact]
    public void A_nested_dispatch_ends_with_the_outer_bracket()
    {
        uint tick = 0;
        List<(uint Start, uint End)> brackets = new();
        void Record(uint start, uint end) => brackets.Add((start, end));

        SyntheticInput.Send(
            () =>
            {
                tick = 1;
                SyntheticInput.Send(() => { tick = 2; }, () => tick, Record);
                tick = 3;
            },
            () => tick,
            Record);

        brackets.Should().Equal((1u, 2u), (0u, 3u));
    }

    [Fact]
    public void Physical_dispatch_in_Core_happens_only_inside_the_helper()
    {
        List<string> bare = new();
        HashSet<string> filesWithDispatch = new(StringComparer.Ordinal);
        string core = Path.Combine(RepositoryRoot(), "src", "Winsight.Core");

        foreach (string file in Directory.EnumerateFiles(core, "*.cs", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(core, file);
            if (relative.StartsWith("obj", StringComparison.Ordinal) || relative.StartsWith("bin", StringComparison.Ordinal))
            {
                continue;
            }
            string code = CommentsAndStrings().Replace(File.ReadAllText(file), string.Empty);
            List<(int From, int To)> wrapped = HelperSpans(code);
            foreach (Match match in PhysicalDispatch().Matches(code))
            {
                filesWithDispatch.Add(Path.GetFileName(file));
                if (!wrapped.Any(span => match.Index > span.From && match.Index < span.To))
                {
                    bare.Add($"{relative}: {match.Value}");
                }
            }
        }

        string[] dispatching =
        {
            "KeyChordDispatcher.cs",
            "PointerDiagnostics.cs",
            "PointerDispatch.cs",
            "ActionInvoker.cs",
        };
        filesWithDispatch.Should().Contain(dispatching);
        bare.Should().BeEmpty();
    }

    [Fact]
    public void No_bracket_in_Core_spans_an_animated_move_or_a_whole_string()
    {
        string core = Path.Combine(RepositoryRoot(), "src", "Winsight.Core", "Modules", "UiAutomation");

        foreach (string file in new[] { "UiaSceneDriver.cs", "ActionInvoker.cs", "PointerDispatch.cs" })
        {
            string code = CommentsAndStrings().Replace(File.ReadAllText(Path.Combine(core, file)), string.Empty);

            LongDispatch().Matches(code).Should().BeEmpty($"{file} must send one input per bracket");
        }
    }

    // Mouse.Click and Mouse.DoubleClick can sleep inside to avoid a double click.
    [GeneratedRegex(@"\bMouse\.(MoveTo|Click|DoubleClick)\s*\(|\bKeyboard\.Type\s*\(\s*text\s*\)")]
    private static partial Regex LongDispatch();

    // The argument list of each helper call, found by matching parentheses.
    private static List<(int From, int To)> HelperSpans(string code)
    {
        List<(int From, int To)> spans = new();
        for (int at = code.IndexOf(HelperCall, StringComparison.Ordinal);
             at >= 0;
             at = code.IndexOf(HelperCall, at + 1, StringComparison.Ordinal))
        {
            int open = code.IndexOf('(', at);
            int depth = 0;
            for (int i = open; i >= 0 && i < code.Length; i++)
            {
                depth += code[i] == '(' ? 1 : code[i] == ')' ? -1 : 0;
                if (depth == 0)
                {
                    spans.Add((open, i));
                    break;
                }
            }
        }
        return spans;
    }

    // SendInput declarations are not calls, hence the lookbehind.
    [GeneratedRegex(@"(?<!extern uint )\bSendInput\s*\(|\b(Mouse|Keyboard)\.[A-Z]\w*\s*\(")]
    private static partial Regex PhysicalDispatch();

    [GeneratedRegex("//[^\\n]*|\"(?:\\\\.|[^\"\\\\\\n])*\"")]
    private static partial Regex CommentsAndStrings();

    private static string RepositoryRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, SolutionFile)))
            {
                return directory.FullName;
            }
        }
        throw new DirectoryNotFoundException($"{SolutionFile} was not found above {AppContext.BaseDirectory}.");
    }
}
