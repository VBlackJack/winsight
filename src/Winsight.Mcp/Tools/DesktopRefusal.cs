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

using Winsight.Core.Models;
using Winsight.Core.Modules.Diagnostics;
using Winsight.Core.Modules.UserActivity;

namespace Winsight.Mcp.Tools;

/// <summary>
/// A desktop lease refuses by throwing, after the first gate of a tool passed: this
/// gives such a refusal the shape that gate answers, with its code.
/// </summary>
internal static class DesktopRefusal
{
    private const string DesktopBusyCode = "desktop_busy";

    /// <summary>The refusal the exception carries, or null when it is not one.</summary>
    public static OperationResult? From(Exception exception)
    {
        if (AgentFailure.OwnerRefusalCode(exception.Message) is not null)
        {
            return AgentFailure.TargetRefused(exception.Message);
        }
        string code = FailureClassifier.Classify(exception).Code;
        return code is UserActivityPolicy.SessionLockedCode or UserActivityPolicy.UserActiveCode or DesktopBusyCode
            ? OperationResult.FailureWith(exception.Message, new { code, retryable = true })
            : null;
    }
}
