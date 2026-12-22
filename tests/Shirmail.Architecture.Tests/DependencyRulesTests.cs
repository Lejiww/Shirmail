// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Reflection;
using System.Text.RegularExpressions;

namespace Shirmail.Architecture.Tests;

/// <summary>Enforces the dependency graph (Desktop → Application → Domain, Infrastructure → Application, Domain pure) on compiled assemblies.</summary>
public sealed class DependencyRulesTests
{
    private static readonly string[] UiOrInfrastructure =
        ["Avalonia", "MailKit", "MimeKit", "Microsoft.Data.Sqlite", "SQLitePCLRaw", "Shirmail.Infrastructure", "Shirmail.Desktop", "Shirmail"];

    private static Assembly Load(string name) => Assembly.Load(name);

    private static string[] References(string assembly) =>
        [.. Load(assembly).GetReferencedAssemblies().Select(a => a.Name!)];

    [Fact]
    public void Domain_depends_only_on_the_base_library()
    {
        var forbidden = References("Shirmail.Domain")
            .Where(r => !r.StartsWith("System", StringComparison.Ordinal) && r != "netstandard" && r != "mscorlib");
        Assert.Empty(forbidden);
    }

    [Fact]
    public void Application_depends_on_domain_and_abstractions_only()
    {
        var forbidden = References("Shirmail.Application")
            .Where(r => UiOrInfrastructure.Any(f => r == f || r.StartsWith(f + ".", StringComparison.Ordinal)))
            .Where(r => r != "Shirmail.Domain");
        Assert.Empty(forbidden);
    }

    [Fact]
    public void Desktop_does_not_reference_infrastructure_or_protocol_libraries()
    {
        var forbidden = References("Shirmail.Desktop")
            .Where(r => r.StartsWith("Shirmail.Infrastructure", StringComparison.Ordinal)
                        || r.StartsWith("MailKit", StringComparison.Ordinal)
                        || r.StartsWith("MimeKit", StringComparison.Ordinal)
                        || r.StartsWith("Microsoft.Data.Sqlite", StringComparison.Ordinal));
        Assert.Empty(forbidden);
    }

    [Theory]
    [InlineData("Shirmail.Infrastructure.Mail")]
    [InlineData("Shirmail.Infrastructure.Platform")]
    [InlineData("Shirmail.Infrastructure.Calendar")]
    [InlineData("Shirmail.Infrastructure.Scripting")]
    [InlineData("Shirmail.Infrastructure.Storage")]
    public void Infrastructure_never_references_the_ui(string assembly)
    {
        var forbidden = References(assembly)
            .Where(r => r.StartsWith("Avalonia", StringComparison.Ordinal) || r.StartsWith("Shirmail.Desktop", StringComparison.Ordinal));
        Assert.Empty(forbidden);
    }

    /// <summary>
    /// A view of ours given to the platform can come back after its first object was released: Android then builds it
    /// again from its handle, and fails (with an error shown to the user) when the class cannot be built that way.
    /// </summary>
    [Fact]
    public void Android_views_can_be_built_again_from_their_handle()
    {
        var root = FindRepositoryRoot();
        var views = Directory.EnumerateFiles(Path.Combine(root, "src", "Shirmail.Android"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"class (\w+)[^\r\n{]*:\s*[\w.:]*(?:Layout|View|ViewGroup)\b(?![\w<])")
                .Select(m => (Name: m.Groups[1].Value, Code: File.ReadAllText(f))))
            .ToList();
        Assert.Contains(views, v => v.Name == "TouchFrame");
        Assert.All(views, v => Assert.Matches($@"public {v.Name}\(IntPtr \w+, JniHandleOwnership \w+\)", v.Code));
    }

    [Fact]
    public void Font_awesome_is_only_referenced_by_the_icon_factory()
    {
        var root = FindRepositoryRoot();
        var offenders = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".axaml", StringComparison.Ordinal))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => !f.EndsWith("IconFactory.cs", StringComparison.Ordinal))
            .Where(f => File.ReadAllText(f).Contains("Font Awesome", StringComparison.OrdinalIgnoreCase))
            .Select(f => Path.GetRelativePath(root, f));
        Assert.Empty(offenders);
    }

    [Fact]
    public void Every_source_file_carries_the_license_header()
    {
        var root = FindRepositoryRoot();
        var missing = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => !File.ReadLines(f).Take(3).Any(l => l.Contains("SPDX-License-Identifier: AGPL-3.0-or-later", StringComparison.Ordinal)))
            .Select(f => Path.GetRelativePath(root, f));
        Assert.Empty(missing);
    }

    internal static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Shirmail.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
