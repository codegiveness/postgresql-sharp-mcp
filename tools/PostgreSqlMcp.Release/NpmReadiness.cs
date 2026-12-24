// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.Net;
using System.Text.Json;

internal static class NpmReadiness
{
    private const string Registry = "https://registry.npmjs.org/";

    /// <summary>
    /// Checks every platform package of one version and reports each on <paramref name="output"/>. True means the
    /// main package can be approved: it needs all of them at exactly its own version to install.
    /// </summary>
    public static async Task<bool> PlatformPackagesReadyAsync(HttpClient http, string mainPackage, string version, TextWriter output)
    {
        bool ready = true;
        foreach (NpmPlatform platform in NpmPlatform.All)
        {
            string package = platform.PackageName(mainPackage);
            string? problem = await FindProblemAsync(http, package, version);
            ready &= problem is null;
            await output.WriteLineAsync($"{(problem is null ? "ready    " : "NOT READY")} {package}@{version}{(problem is null ? "" : ": " + problem)}");
        }
        return ready;
    }

    // npm can list a version minutes before its tarball is downloadable, so the metadata alone proves nothing.
    private static async Task<string?> FindProblemAsync(HttpClient http, string package, string version)
    {
        string tarball;
        using (HttpResponseMessage metadata = await http.GetAsync(new Uri($"{Registry}{package}/{version}")))
        {
            if (metadata.StatusCode == HttpStatusCode.NotFound) return "this version is not published";
            metadata.EnsureSuccessStatusCode();
            using var document = JsonDocument.Parse(await metadata.Content.ReadAsStringAsync());
            tarball = document.RootElement.GetProperty("dist").GetProperty("tarball").GetString()!;
        }
        using HttpResponseMessage download = await http.GetAsync(new Uri(tarball), HttpCompletionOption.ResponseHeadersRead);
        if (download.StatusCode == HttpStatusCode.NotFound) return "published, but its download is not available yet";
        download.EnsureSuccessStatusCode();
        return null;
    }
}
