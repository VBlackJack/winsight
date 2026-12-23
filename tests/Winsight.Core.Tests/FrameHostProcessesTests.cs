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
using Winsight.Core.Modules.Processes;
using Xunit;

namespace Winsight.Core.Tests;

public sealed class FrameHostProcessesTests
{
    private const int Frame = 10;
    private const int App = 20;
    private const string CoreWindow = "Windows.UI.Core.CoreWindow";

    [Fact]
    public void Only_the_core_windows_of_other_processes_in_its_frames_are_hosted()
    {
        FrameWindow[] top = [new(1, Frame, "ApplicationFrameWindow"), new(2, 99, "Other")];
        Dictionary<IntPtr, FrameWindow[]> children = new()
        {
            [1] = [new(3, App, CoreWindow), new(4, Frame, CoreWindow), new(5, 30, "Edit"), new(6, App, CoreWindow)],
            [2] = [new(7, 40, CoreWindow)],
        };

        FrameHostProcesses.Hosted(Frame, () => top, handle => children[handle]).Should().Equal(App);
    }

    [Fact]
    public void A_frame_does_not_show_the_core_windows_of_its_own_process()
    {
        FrameWindow[] children = [new(3, Frame, CoreWindow), new(4, App, CoreWindow), new(5, 30, "Edit")];

        FrameHostProcesses.HostedIn(1, _ => Frame, _ => children).Should().Equal(App);
    }
}
