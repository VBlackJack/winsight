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

using System.Xml.Linq;
using FluentAssertions;
using Winsight.Core.Modules.Lifecycle;
using Xunit;

namespace Winsight.Core.Tests;

public sealed class PackageManifestTests
{
    private static readonly XDocument Manifest = XDocument.Parse(
        """
        <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10">
          <Applications>
            <Application Id="App" Executable="Tools\Paint.exe" />
            <Application Id="Hosted" />
          </Applications>
        </Package>
        """);

    [Theory]
    [InlineData("app", "Paint.exe")]
    [InlineData("Hosted", null)]
    [InlineData("Other", null)]
    public void The_executable_of_the_named_application_is_read(string applicationId, string? expected) =>
        PackageManifest.Parse(Manifest, applicationId).Should().Be(expected);
}
