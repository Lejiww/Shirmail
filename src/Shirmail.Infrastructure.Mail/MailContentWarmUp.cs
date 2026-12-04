// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

namespace Shirmail.Infrastructure.Mail;

/// <summary>
/// Runs the HTML parser, sanitizer and image loader once on a throwaway sample, on the thread pool, so that the
/// first message opens without JIT cost. Nothing is read from or sent to the network.
/// </summary>
public static class MailContentWarmUp
{
    private const string Sample = """
        <html><head><style>p{color:#333}.hidden{display:none}</style></head><body>
        <table><tr><td><p class="hidden">Warm-up</p><a href="https://example.org/">link</a>
        <img src="https://example.org/pixel.gif" width="1" height="1"><img src="cid:logo@example.org"></td></tr></table>
        </body></html>
        """;

    public static Task RunAsync(CancellationToken cancellationToken = default) => Task.Run(
        async () =>
        {
            var safe = HtmlMailSanitizer.Sanitize(Sample, new Dictionary<string, string>());
            _ = HtmlTextConverter.Convert(Sample);
            using var loader = new RemoteImageLoader(new NoFetcher());
            _ = await loader.PrepareAsync(safe.Html, "warm-up@example.org", Application.Mail.RemoteImagePolicy.None, cancellationToken).ConfigureAwait(false);
        },
        cancellationToken);

    /// <summary>Never asked for an image: the warm-up policy loads none.</summary>
    private sealed class NoFetcher : IRemoteImageFetcher
    {
        public Task<string?> FetchAsync(Uri address, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
    }
}
