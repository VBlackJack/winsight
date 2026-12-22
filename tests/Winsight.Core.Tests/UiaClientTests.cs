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

using System.IO;
using System.Text.RegularExpressions;
using FlaUI.UIA3;
using FluentAssertions;
using Winsight.Core.Modules.UiAutomation;
using Xunit;

namespace Winsight.Core.Tests;

/// <summary>
/// One client with the default focus setting is enough to make every later
/// background action of the process move the focus of a WPF window.
/// </summary>
public sealed partial class UiaClientTests
{
    private const string SolutionFile = "Winsight.slnx";
    private const string Factory = "UiaClient.cs";

    [Fact]
    public void A_client_does_not_focus_the_target_of_a_pattern_call()
    {
        using UIA3Automation automation = UiaClient.Create();

        automation.NativeAutomation2.AutoSetFocus.Should().Be(0);
    }

    [Fact]
    public void Only_the_factory_creates_a_client()
    {
        string source = Path.Combine(RepositoryRoot(), "src");
        string[] creating = Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .Where(file => ClientCreation().IsMatch(File.ReadAllText(file)))
            .Select(file => Path.GetFileName(file))
            .ToArray();

        // Finding the factory, three folders down, also proves that the scan is recursive.
        creating.Should().Equal(Factory);
    }

    [Theory]
    [InlineData("using UIA3Automation automation = new();")]
    [InlineData("private UIA3Automation Automation => _automation ??= new UIA3Automation();")]
    [InlineData("using UIA3Automation? automation = probe is null ? new UIA3Automation() : null;")]
    [InlineData("private UIA3Automation Automation => _automation ??= new();")]
    [InlineData("var automation = new UIA3Automation();")]
    [InlineData("_automation ??= new();")]
    public void The_scan_sees_the_usual_ways_of_creating_a_client(string line) =>
        ClientCreation().IsMatch(line).Should().BeTrue();

    [GeneratedRegex(@"\bUIA3Automation\??\s+\w+\s*(=|=>[^;]*=)\s*new\s*\(|\bnew\s+(FlaUI\.UIA3\.)?UIA3Automation\b|(?i:automation)\s*(\?\?)?=\s*new\s*\(")]
    private static partial Regex ClientCreation();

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
