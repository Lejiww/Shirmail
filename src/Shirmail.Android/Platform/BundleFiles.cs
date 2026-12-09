// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Android.Content.Res;

namespace Shirmail.Android.Platform;

/// <summary>
/// The files shipped with Shirmail (languages, editor and reader pages, OAuth client registrations) live in
/// the package's assets, which are not files. They are copied once per version into the application's
/// private folder, where the shared code reads them as on a desktop.
/// </summary>
internal static class BundleFiles
{
    private const string Root = "bundle";

    public static string Extract(AssetManager assets, string destination, string version)
    {
        ArgumentNullException.ThrowIfNull(assets);
        var stamp = Path.Combine(destination, ".version");
        if (File.Exists(stamp) && File.ReadAllText(stamp) == version)
        {
            return destination;
        }

        if (Directory.Exists(destination))
        {
            Directory.Delete(destination, recursive: true);
        }

        Copy(assets, Root, destination);
        File.WriteAllText(stamp, version);
        return destination;
    }

    private static void Copy(AssetManager assets, string source, string destination)
    {
        var children = assets.List(source) ?? [];
        if (children.Length == 0)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            using var input = assets.Open(source);
            using var output = File.Create(destination);
            input.CopyTo(output);
            return;
        }

        Directory.CreateDirectory(destination);
        foreach (var child in children)
        {
            Copy(assets, $"{source}/{child}", Path.Combine(destination, child));
        }
    }
}
