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
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Server;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>
/// The smoke script counts the tools from the literal names in the sources, so every
/// tool attribute has to spell its name there.
/// </summary>
public sealed partial class ToolNameLiteralTests
{
    private const string SolutionFile = "Winsight.slnx";

    [Fact]
    public void Every_registered_tool_is_named_by_a_literal_in_its_attribute()
    {
        ServiceCollection services = new();
        services.AddMcpServer().WithToolsFromAssembly(typeof(Program).Assembly);
        using ServiceProvider provider = services.BuildServiceProvider();
        string[] registered = provider.GetRequiredService<IOptions<McpServerOptions>>().Value.ToolCollection!
            .Select(tool => tool.ProtocolTool.Name)
            .ToArray();

        string[] literals = Directory
            .EnumerateFiles(Path.Combine(RepositoryRoot(), "src", "Winsight.Mcp"), "*.cs", SearchOption.AllDirectories)
            .SelectMany(file => LiteralName().Matches(File.ReadAllText(file)))
            .Select(match => match.Groups["name"].Value)
            .Distinct()
            .ToArray();

        literals.Should().BeEquivalentTo(registered);
    }

    // The pattern of tools/smoke-mcp.ps1.
    [GeneratedRegex("McpServerTool\\(\\s*Name\\s*=\\s*\"(?<name>[a-z0-9_]+)\"")]
    private static partial Regex LiteralName();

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
