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
using Microsoft.Extensions.DependencyInjection;
using Winsight.Core.Modules.Capture;
using Winsight.Core.Modules.Orchestration;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>
/// The services of the running server, not the ones tests build by hand: an optional
/// check the container leaves null is a guard that is silently off.
/// </summary>
public sealed class ServerWiringTests
{
    [Fact]
    public void Every_registered_service_resolves_with_the_checks_it_needs()
    {
        ServiceCollection services = new();
        Program.RegisterServices(services);
        Type[] ours = services
            .Select(descriptor => descriptor.ServiceType)
            .Where(type => type.Namespace?.StartsWith(nameof(Winsight), StringComparison.Ordinal) == true)
            .ToArray();
        using ServiceProvider provider = services.BuildServiceProvider();

        foreach (Type type in ours)
        {
            provider.GetRequiredService(type).Should().NotBeNull(because: $"{type.Name} is registered");
        }

        UiaSceneDriver driver = provider.GetRequiredService<UiaSceneDriver>();
        driver.RaisedCheck.Should().NotBeNull();
        driver.RaisedCheck!.Method.Name.Should().Be(nameof(ToolAccessPolicy.RaisedWindowRefusal));
        provider.GetRequiredService<StepRunner>().Captures.Should()
            .BeSameAs(provider.GetRequiredService<CaptureStore>());

        SceneServices scene = provider.GetRequiredService<SceneServices>();
        scene.Driver.Should().BeSameAs(driver);
        scene.Memory.Should().BeSameAs(provider.GetRequiredService<SessionMemory>());
        scene.Profiles.Should().BeSameAs(provider.GetRequiredService<ApplicationProfiles>());
        scene.Invoker.Should().BeSameAs(provider.GetRequiredService<ActionInvoker>());
        provider.GetRequiredService<SceneStore>().Services.Should().BeSameAs(scene);
    }
}
