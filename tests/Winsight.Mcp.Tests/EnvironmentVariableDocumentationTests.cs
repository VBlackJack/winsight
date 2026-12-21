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
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>
/// Every WINSIGHT_ environment variable the sources name has a table row in both READMEs:
/// a setting nobody can discover is a setting nobody uses, or uses by accident.
/// </summary>
public sealed partial class EnvironmentVariableDocumentationTests
{
    private const string SolutionFile = "Winsight.slnx";
    private const string SourceFolder = "src";

    // A variable is named by a string literal that holds the name alone.
    [GeneratedRegex("\"(WINSIGHT_[A-Z0-9_]+)\"")]
    private static partial Regex VariableLiteral();

    [Theory]
    [InlineData("README.md")]
    [InlineData("README.fr.md")]
    public void Every_environment_variable_of_the_sources_has_a_table_row(string readme)
    {
        List<string> rows = File.ReadAllLines(Path.Combine(RepositoryRoot(), readme))
            .Where(line => line.StartsWith('|'))
            .ToList();

        List<string> missing = SourceVariables()
            .Where(name => !rows.Any(row => row.Contains("`" + name + "`", StringComparison.Ordinal)))
            .Select(name => $"{name} has no table row in {readme}")
            .ToList();

        missing.Should().BeEmpty();
    }

    [Fact]
    public void The_scan_reaches_both_server_projects()
    {
        SourceVariables().Should().Contain(["WINSIGHT_TOOL_PROFILE", "WINSIGHT_YIELD_TO_USER_MS", "WINSIGHT_VISION_MODEL"]);
    }

    private static IEnumerable<string> SourceVariables() =>
        Directory.EnumerateFiles(Path.Combine(RepositoryRoot(), SourceFolder), "*.cs", SearchOption.AllDirectories)
            .SelectMany(file => VariableLiteral().Matches(File.ReadAllText(file)))
            .Select(match => match.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);

    private static string RepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, SolutionFile)))
        {
            directory = directory.Parent;
        }
        return directory?.FullName
            ?? throw new InvalidOperationException($"{SolutionFile} not found above {AppContext.BaseDirectory}.");
    }
}
