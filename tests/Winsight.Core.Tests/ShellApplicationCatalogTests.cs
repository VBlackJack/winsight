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

using System.Runtime.InteropServices;
using FluentAssertions;
using Winsight.Core.Modules.Lifecycle;
using Xunit;

namespace Winsight.Core.Tests;

public sealed class ShellApplicationCatalogTests
{
    private const int Ok = 0;
    private const int False = 1;
    private const int UnspecifiedError = unchecked((int)0x80004005);

    [Theory]
    [InlineData(Ok, 1u, true)]
    [InlineData(False, 0u, false)]
    public void The_enumeration_goes_on_until_the_end_of_the_list(int result, uint fetched, bool expected) =>
        ShellApplicationCatalog.HasItem(result, fetched).Should().Be(expected);

    [Fact]
    public void An_enumeration_error_is_not_the_end_of_the_list()
    {
        Action read = () => ShellApplicationCatalog.HasItem(UnspecifiedError, 0);

        read.Should().Throw<COMException>();
    }
}
