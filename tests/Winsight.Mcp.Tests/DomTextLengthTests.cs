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
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>A DOM scene says when it cut a text, as a UIA scene does.</summary>
public sealed class DomTextLengthTests
{
    [Theory]
    [InlineData("\"nameLength\":3000,\"valueLength\":2000,", 3000, 2000)]
    [InlineData("\"nameLength\":null,\"valueLength\":null,", null, null)]
    public void The_full_length_of_a_cut_text_is_carried(string lengths, int? name, int? value)
    {
        JsonElement item = GuardrailScope.Parse(
            "{\"ref\":\"e1\",\"role\":\"textbox\",\"name\":\"n\",\"value\":\"v\"," + lengths +
            "\"enabled\":true,\"visible\":true,\"focused\":false,\"x\":0,\"y\":0,\"width\":1,\"height\":1,\"actions\":[]}");

        SceneElement element = DomSceneTool.ToElement(item, processId: 1, nonce: "nonce");

        element.NameLength.Should().Be(name);
        element.ValueLength.Should().Be(value);
    }
}
