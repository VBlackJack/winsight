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
using Winsight.Core.Modules.UiAutomation;
using Winsight.Mcp.Tools;

namespace Winsight.Mcp.Tests;

/// <summary>The seams <see cref="GuardrailScope"/> does not restore.</summary>
internal sealed class GuardSeams : IDisposable
{
    private readonly Func<long, IReadOnlyList<int>> _hostedInWindow = ToolAccessPolicy.HostedInWindow;
    private readonly Action<int> _wait = ToolAccessPolicy.Wait;
    private readonly Func<int, WebViewOwner> _webViewOwner = ToolAccessPolicy.ReadWebViewOwner;
    private readonly Func<int, IReadOnlyList<int>?> _descendants = ToolAccessPolicy.ListDescendants;
    private readonly Func<Winsight.Core.Modules.UserActivity.SessionLockRefusal?> _sessionLock =
        ToolAccessPolicy.ReadSessionLock;
    private readonly Func<Winsight.Core.Modules.UserActivity.YieldRefusal?> _yield = ToolAccessPolicy.ReadYield;
    private readonly Func<WindowManager, int, long, OperationResult> _minimize = ManageWindowTool.MinimizeWindow;

    public void Dispose()
    {
        ToolAccessPolicy.HostedInWindow = _hostedInWindow;
        ToolAccessPolicy.Wait = _wait;
        ToolAccessPolicy.ReadWebViewOwner = _webViewOwner;
        ToolAccessPolicy.ListDescendants = _descendants;
        ToolAccessPolicy.ReadSessionLock = _sessionLock;
        ToolAccessPolicy.ReadYield = _yield;
        ManageWindowTool.MinimizeWindow = _minimize;
    }
}
