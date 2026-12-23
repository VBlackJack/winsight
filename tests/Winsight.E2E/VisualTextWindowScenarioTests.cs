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
using Winsight.Core.Modules.Capture;
using Winsight.Core.Modules.Ocr;
using Winsight.Core.Modules.UiAutomation;
using Xunit;

namespace Winsight.E2E;

/// <summary>An OCR read names the window it captured, so its lines can become targets of that window.</summary>
[Trait("Category", "E2E")]
public class VisualTextWindowScenarioTests
{
    private const string ProbeTitle = "Pointer Probe";

    [Fact]
    public void Read_text_visually_reports_the_window_it_captured()
    {
        using WpfLabSession lab = PointerProbeScenarioTests.StartWithProbe();

        OperationResult read = new VisualTextReader(new WindowCapture()).Read(lab.ProcessId, ProbeTitle);

        read.Success.Should().BeTrue(read.Error);
        WindowIdentity? window = ((VisualTextResult)read.Data!).Window;
        window.Should().NotBeNull();
        window!.ProcessId.Should().Be(lab.ProcessId);
        WindowGeometry.TryResolveWindow(lab.ProcessId, ProbeTitle, out WindowIdentity expected, out string? error)
            .Should().BeTrue(error);
        window.Should().Be(expected);
    }
}
