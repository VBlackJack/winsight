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
using Winsight.Mcp.Serialization;
using Xunit;

namespace Winsight.Mcp.Tests;

public sealed class JsonEncodingTests
{
    private const string UnicodeEscape = "\\u";

    [Theory]
    [InlineData("Caf\u00e9 cr\u00e8me")]
    [InlineData("l'ecran")]
    [InlineData("a < b > c")]
    [InlineData("you & me")]
    [InlineData("say \"hello\"")]
    public void Ordinary_text_is_written_without_unicode_escapes(string text)
    {
        foreach (JsonSerializerOptions options in new[] { JsonOptions.Default, JsonOptions.Indented })
        {
            string json = JsonSerializer.Serialize(OperationResult.Failure(text), options);

            json.Should().NotContain(UnicodeEscape);
            ReadError(json).Should().Be(text);
        }
    }

    [Fact]
    public void Control_characters_stay_valid_json()
    {
        const string Text = "a\u0001b\u001fc\r\n\td\0e\u007ff\u2028g";

        string json = JsonSerializer.Serialize(OperationResult.Failure(Text), JsonOptions.Default);

        ReadError(json).Should().Be(Text);
        json.Should().NotContain("\n").And.NotContain("\u0001");
    }

    [Fact]
    public void A_lone_surrogate_still_gives_valid_json()
    {
        string text = "x" + '\ud83d' + "y";

        string json = JsonSerializer.Serialize(OperationResult.Failure(text), JsonOptions.Default);

        ReadError(json).Should().Be("x\ufffdy");
    }

    private static string? ReadError(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty("error").GetString();
    }
}
