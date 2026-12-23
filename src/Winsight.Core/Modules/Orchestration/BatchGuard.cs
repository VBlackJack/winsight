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

namespace Winsight.Core.Modules.Orchestration;

/// <summary>
/// What the host of a batch decides about its steps. <paramref name="Authorize"/> is
/// asked before every step, with its process and whether the step acts on it, and
/// a refusal ends the batch. <paramref name="Raised"/> is asked once a step has
/// brought a window forward, before it sends anything.
/// </summary>
public sealed record BatchGuard(Func<int, bool, OperationResult?> Authorize, RaisedWindowCheck? Raised = null);
