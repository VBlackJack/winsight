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

using System.Text.Json;
using Winsight.Core.Modules.UserActivity;
using Winsight.Mcp.Tools;

namespace Winsight.Mcp.Tests;

/// <summary>
/// Process variables, seams and the stop file a guardrail test changes, all
/// restored on dispose. The assembly runs its tests one at a time.
/// </summary>
internal sealed class GuardrailScope : IDisposable
{
    private readonly Dictionary<string, string?> _variables = new(StringComparer.Ordinal);
    private readonly Func<int, ProcessNameReading> _readName = ToolAccessPolicy.ReadProcessName;
    private readonly Func<int, IReadOnlyList<int>> _hosted = ToolAccessPolicy.HostedByFrame;
    private readonly Func<int, bool> _isOwnHost = ToolAccessPolicy.IsOwnHost;
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "winsight-tests", Guid.NewGuid().ToString("N"));

    public GuardrailScope()
    {
        Stop = new StopSignal(Path.Combine(_directory, "stop"));
        StopSignal.Replace(Stop);
    }

    public StopSignal Stop { get; }

    public string Directory => _directory;

    public GuardrailScope Set(string variable, string? value)
    {
        _variables.TryAdd(variable, Environment.GetEnvironmentVariable(variable));
        Environment.SetEnvironmentVariable(variable, value);
        return this;
    }

    public static JsonElement Parse(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    public static string? Code(JsonElement result) =>
        result.TryGetProperty("data", out JsonElement data) && data.TryGetProperty("code", out JsonElement code)
            ? code.GetString()
            : null;

    public void Dispose()
    {
        foreach ((string name, string? value) in _variables)
        {
            Environment.SetEnvironmentVariable(name, value);
        }
        ToolAccessPolicy.ReadProcessName = _readName;
        ToolAccessPolicy.HostedByFrame = _hosted;
        ToolAccessPolicy.IsOwnHost = _isOwnHost;
        StopSignal.Replace(null);
        if (System.IO.Directory.Exists(_directory))
        {
            System.IO.Directory.Delete(_directory, recursive: true);
        }
    }
}
