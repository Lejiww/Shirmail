// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Desktop.Services;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>Files written from mail: where previews go, who may read them, the mark of the Web, the size limit.</summary>
public sealed class FileDialogsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "shirmail-files-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public void Previews_never_go_to_the_shared_temporary_folder_outside_windows()
    {
        var home = Path.GetFullPath(Path.Combine(_folder, "home"));
        var runtime = Path.GetFullPath(Path.Combine(_folder, "run"));
        var cache = Path.GetFullPath(Path.Combine(_folder, "cache"));

        Assert.Equal(Path.Combine(runtime, "shirmail", "preview"), AvaloniaFileDialogs.PreviewRootFor(false, "/tmp/", runtime, cache, home));
        Assert.Equal(Path.Combine(cache, "shirmail", "preview"), AvaloniaFileDialogs.PreviewRootFor(false, "/tmp/", null, cache, home));
        Assert.Equal(Path.Combine(cache, "shirmail", "preview"), AvaloniaFileDialogs.PreviewRootFor(false, "/tmp/", "relative/run", cache, home));
        Assert.StartsWith(home, AvaloniaFileDialogs.PreviewRootFor(false, "/tmp/", null, null, home), StringComparison.Ordinal);
        Assert.Equal(Path.Combine("C:\\Users\\a\\Temp", "Shirmail", "preview"), AvaloniaFileDialogs.PreviewRootFor(true, "C:\\Users\\a\\Temp", runtime, cache, home));
    }

    [Fact]
    public void A_private_folder_is_created_for_its_owner_only_and_a_link_is_refused()
    {
        var folder = Path.Combine(_folder, "shirmail", "preview");
        var created = PrivateDirectory.Ensure(folder);
        Assert.True(Directory.Exists(created));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(created));
            File.SetUnixFileMode(created, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            PrivateDirectory.Ensure(folder);
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(created));
        }

        var link = Path.Combine(_folder, "link");
        try
        {
            Directory.CreateSymbolicLink(link, created);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return; // Windows without the right to create links: nothing more to check here.
        }

        Assert.Throws<IOException>(() => PrivateDirectory.Ensure(link));
    }

    [Fact]
    public void A_saved_file_is_marked_as_coming_from_the_internet_even_while_it_is_being_written()
    {
        Directory.CreateDirectory(_folder);
        var path = Path.Combine(_folder, "invoice.pdf");
        using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            AvaloniaFileDialogs.MarkAsDownloaded(path);
            stream.Write([1, 2, 3]);
        }

        Assert.Equal(3, new FileInfo(path).Length);
        if (OperatingSystem.IsWindows())
        {
            Assert.Contains("ZoneId=3", File.ReadAllText(path + ":Zone.Identifier"), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Reading_a_file_stops_at_the_limit_even_when_its_length_is_unknown()
    {
        using var small = new UnseekableStream(new byte[1000]);
        Assert.Equal(1000, (await PickedFiles.ReadWithinAsync(small, 1000, CancellationToken.None))!.Length);

        using var large = new UnseekableStream(new byte[300_000]);
        Assert.Null(await PickedFiles.ReadWithinAsync(large, 100_000, CancellationToken.None));
        Assert.True(large.Position <= 100_000 + 81_920, $"read {large.Position} bytes past a limit of 100000");
    }

    /// <summary>A stream that does not tell its length (a portal, a pipe).</summary>
    private sealed class UnseekableStream(byte[] content) : MemoryStream(content)
    {
        public override bool CanSeek => false;
    }
}
