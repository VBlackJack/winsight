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

using System.ComponentModel;
using System.Runtime.Versioning;
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.Processes;
using Winsight.Core.Modules.WebView2;
using Xunit;

namespace Winsight.Core.Tests;

[SupportedOSPlatform("windows")]
public sealed class WebView2DetectorTests
{
    private const string WebView = "msedgewebview2.exe";
    private const int AccessDenied = 5;

    [Fact]
    public void Detect_walks_the_descendants_once_even_when_parent_ids_form_a_cycle()
    {
        List<ProcessTableEntry> table =
        [
            new(100, 300, "host.exe"),
            new(200, 100, "broker.exe"),
            new(300, 200, WebView),
            new(310, 300, "MSEdgeWebView2.exe"),
            new(400, 1, WebView),
        ];
        List<int> read = [];
        WebView2Detector detector = new(
            (out IReadOnlyList<ProcessTableEntry> entries, out int error) =>
            {
                entries = table;
                error = 0;
                return true;
            },
            id =>
            {
                read.Add(id);
                return id == 300 ? "webview --remote-debugging-port=9222" : null;
            },
            () => new Dictionary<int, HashSet<int>> { [9222] = [300] });

        IReadOnlyList<WebView2Endpoint> endpoints = detector.Detect(100);

        endpoints.Should().Equal(
            new WebView2Endpoint(100, 300, 9222, true, "webview --remote-debugging-port=9222"),
            new WebView2Endpoint(100, 310, null, false, string.Empty));
        read.Should().Equal(300, 310);
    }

    [Fact]
    public void A_failed_snapshot_is_an_error_and_not_an_empty_answer()
    {
        WebView2Detector detector = new(
            (out IReadOnlyList<ProcessTableEntry> entries, out int error) =>
            {
                entries = [];
                error = AccessDenied;
                return false;
            },
            _ => null,
            () => []);

        Action act = () => detector.Detect(100);

        act.Should().Throw<Win32Exception>().Which.NativeErrorCode.Should().Be(AccessDenied);
    }
}
