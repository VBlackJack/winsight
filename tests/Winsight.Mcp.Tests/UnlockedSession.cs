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

using Winsight.Core.Modules.UserActivity;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>For the tests that go through the real guard of a mutating tool.</summary>
internal static class UnlockedSession
{
    /// <summary>Skip when Windows is locked: the tool would refuse, which is right and proves nothing here.</summary>
    public static void Require() =>
        Assert.SkipWhen(
            UserActivityMonitor.ReadSessionLocked() == true,
            "The Windows session is locked: mutating tools refuse with session_locked.");
}
