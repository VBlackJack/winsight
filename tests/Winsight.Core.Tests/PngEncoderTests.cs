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

using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;
using Winsight.Core.Modules.Capture;
using Xunit;

namespace Winsight.Core.Tests;

/// <summary>
/// Two first saves at the same time can fail inside System.Drawing, so every
/// save of the product goes through <see cref="PngEncoder"/>.
/// </summary>
public sealed partial class PngEncoderTests
{
    private const string SolutionFile = "Winsight.slnx";
    private const string EncoderFile = "PngEncoder.cs";

    /// <summary>The test classes save images in parallel, directly: make the first save alone here too.</summary>
    [ModuleInitializer]
    internal static void SaveOnceBeforeAnyTest() =>
        RuntimeHelpers.RunClassConstructor(typeof(PngEncoder).TypeHandle);

    [Fact]
    public void Only_the_encoder_names_the_png_format()
    {
        List<string> naming = new();
        string sources = Path.Combine(RepositoryRoot(), "src");
        foreach (string file in Directory.EnumerateFiles(sources, "*.cs", SearchOption.AllDirectories))
        {
            string[] folders = Path.GetRelativePath(sources, file).Split(Path.DirectorySeparatorChar);
            if (!folders.Contains("obj") && !folders.Contains("bin") && PngFormat().IsMatch(File.ReadAllText(file)))
            {
                naming.Add(folders[^1]);
            }
        }

        naming.Should().Equal(EncoderFile);
    }

    private static string RepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, SolutionFile)))
        {
            directory = directory.Parent;
        }
        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    [GeneratedRegex(@"\bImageFormat\s*\.\s*Png\b")]
    private static partial Regex PngFormat();
}
