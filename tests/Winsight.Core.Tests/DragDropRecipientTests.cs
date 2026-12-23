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

using System.Drawing;
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.UiAutomation;
using Xunit;

namespace Winsight.Core.Tests;

public sealed class DragDropRecipientTests
{
    private const int Owner = 77;

    [Fact]
    public void The_owner_of_the_window_under_the_drop_point_decides()
    {
        Point drop = new(3, 4);
        List<int> asked = [];

        OperationResult? refused = ActionInvoker.DropRefusal(drop, _ => Owner, id =>
        {
            asked.Add(id);
            return "policy_denied: no.";
        });
        OperationResult? allowed = ActionInvoker.DropRefusal(drop, _ => Owner, _ => null);

        refused!.Error.Should().Be("policy_denied: no.");
        asked.Should().Equal(Owner);
        allowed.Should().BeNull();
        ActionInvoker.DropRefusal(drop, _ => Owner, null).Should().BeNull();
    }
}
