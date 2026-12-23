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

namespace Winsight.Core.Modules.Lifecycle;

/// <summary>
/// One entry of the shell application folder. A classic entry has a
/// <see cref="TargetPath"/> (a program, a document or an address); a packaged one
/// has a <see cref="PackageFamily"/> and no target.
/// </summary>
public sealed record InstalledApplication(
    string Name,
    string AppId,
    string? TargetPath = null,
    string? Arguments = null,
    string? PackageFamily = null)
{
    private const string ExecutableExtension = ".exe";

    /// <summary>The program this entry starts, or null when its target is not one.</summary>
    public string? Executable =>
        TargetPath is { } target &&
        target.EndsWith(ExecutableExtension, StringComparison.OrdinalIgnoreCase) &&
        Path.IsPathFullyQualified(target)
            ? target
            : null;

    /// <summary>True for an entry that only package activation can start.</summary>
    public bool IsPackaged => TargetPath is null && PackageFamily is not null;
}

/// <summary>The entry a request names, or the failure that says why none was picked.</summary>
public sealed record ApplicationResolution(InstalledApplication? Match, OperationResult? Failure);

internal interface IApplicationCatalog
{
    IReadOnlyList<InstalledApplication> List();

    /// <summary>The file name of the program a packaged entry runs, or null when it cannot be read.</summary>
    string? PackagedExecutableName(InstalledApplication application);
}

/// <summary>Picks an installed application by id, display name or executable name. Never on a partial match.</summary>
internal static class ApplicationMatcher
{
    public const string NotFoundCode = "app_not_found";
    public const string AmbiguousCode = "app_ambiguous";
    public const int MaxCandidates = 10;

    public static ApplicationResolution Resolve(
        IReadOnlyList<InstalledApplication> applications,
        string request,
        Func<InstalledApplication, bool> listable)
    {
        List<InstalledApplication> matches = FirstTier(applications, request);
        List<InstalledApplication> targets = matches.DistinctBy(Identity, StringComparer.OrdinalIgnoreCase).ToList();
        if (targets.Count == 1)
        {
            return new ApplicationResolution(targets[0], null);
        }

        if (targets.Count > 1)
        {
            return Refused(
                AmbiguousCode,
                $"Several installed applications match \"{request}\".",
                targets,
                applications.Count,
                listable);
        }

        return Refused(
            NotFoundCode,
            $"No installed application is named \"{request}\".",
            applications.Where(a => Contains(a.Name, request) || Contains(a.AppId, request)),
            applications.Count,
            listable);
    }

    private static List<InstalledApplication> FirstTier(IReadOnlyList<InstalledApplication> applications, string request)
    {
        Func<InstalledApplication, bool>[] tiers =
        [
            a => Same(a.AppId, request),
            a => Same(a.Name, request),
            a => a.Executable is { } executable &&
                 (Same(Path.GetFileName(executable), request) ||
                  Same(Path.GetFileNameWithoutExtension(executable), request)),
        ];
        return tiers
            .Select(tier => applications.Where(tier).ToList())
            .FirstOrDefault(found => found.Count > 0) ?? [];
    }

    // Two entries that start the same thing are one application.
    private static string Identity(InstalledApplication application) =>
        application.TargetPath is { } target ? $"{target}\n{application.Arguments}" : application.AppId;

    private static ApplicationResolution Refused(
        string code,
        string reason,
        IEnumerable<InstalledApplication> candidates,
        int installedCount,
        Func<InstalledApplication, bool> listable) =>
        new(null, OperationResult.FailureWith(
            $"{reason} Nothing was started. Call launch_app again with app set to the exact appId of one of " +
            "data.candidates.",
            new
            {
                code,
                candidates = candidates
                    .Where(listable)
                    .Take(MaxCandidates)
                    .Select(a => new { name = a.Name, appId = a.AppId })
                    .ToList(),
                installedCount,
            }));

    private static bool Same(string value, string request) =>
        string.Equals(value, request, StringComparison.OrdinalIgnoreCase);

    private static bool Contains(string value, string request) =>
        value.Contains(request, StringComparison.OrdinalIgnoreCase);
}
