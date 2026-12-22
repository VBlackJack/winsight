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

using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

public sealed class WaitAnyLocatorTests
{
    [Theory]
    [InlineData("element_exists")]
    [InlineData("element_not_exists")]
    [InlineData("value_contains")]
    public void An_empty_locator_is_rejected(string kind)
    {
        WaitAnyTool.ValidateBranch(new WaitAnyBranch(kind, Locator: new ElementLocator(), ExpectedText: "x"))
            .Should().Contain("locator");
    }
}
