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

namespace Winsight.Core.Modules.UserActivity;

/// <summary>
/// The yield-to-user decision after a wait made with an injection window already
/// open. Time alone would call any input in that window Winsight's own, but nothing
/// is sent during the wait: an input tick that moved is someone else's.
/// </summary>
internal static class UserActivityAfterWait
{
    internal static YieldRefusal? Evaluate(
        int? yieldToUserMs,
        uint inputTickBeforeWait,
        uint lastInputTick,
        uint now,
        Func<long?> readHumanIdleMs,
        Action<uint> recordHuman,
        bool yieldOverridden)
    {
        Func<long?> read = readHumanIdleMs;
        if (yieldToUserMs is not null && lastInputTick != inputTickBeforeWait)
        {
            // Kept on record: the closing window would otherwise claim it too.
            recordHuman(lastInputTick);
            read = () => InputAttributor.AgeMs(now, lastInputTick);
        }
        return UserActivityPolicy.EvaluateYield(yieldToUserMs, read, yieldOverridden, Console.Error.WriteLine);
    }
}
