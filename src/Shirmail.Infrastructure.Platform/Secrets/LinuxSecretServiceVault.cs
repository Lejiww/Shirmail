// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.ComponentModel;
using System.Diagnostics;
using Shirmail.Application.Accounts;

namespace Shirmail.Infrastructure.Platform.Secrets;

/// <summary>
/// Linux Secret Service (GNOME Keyring, KWallet…) through the standard <c>secret-tool</c> utility
/// of libsecret. The secret is passed on standard input, never on the command line. Its output and errors
/// are read at the same time (a full pipe never blocks it), and it is stopped when the caller gives up.
/// </summary>
internal sealed class LinuxSecretServiceVault : ISecretVault
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly string _tool;

    public LinuxSecretServiceVault(string tool = "secret-tool") => _tool = tool;

    public async Task StoreAsync(SecretKey key, string secret, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(secret);
        var (exit, _) = await RunAsync(["store", "--label=Shirmail", "application", "shirmail", "key", key.StoreName], secret, cancellationToken).ConfigureAwait(false);
        if (exit != 0)
        {
            throw new SecretVaultUnavailableException($"secret-tool store failed (exit code {exit}).");
        }
    }

    public async Task<string?> GetAsync(SecretKey key, CancellationToken cancellationToken)
    {
        var (exit, output) = await RunAsync(["lookup", "application", "shirmail", "key", key.StoreName], null, cancellationToken).ConfigureAwait(false);
        return exit switch
        {
            0 => output,
            1 when output.Length == 0 => null,
            _ => throw new SecretVaultUnavailableException($"secret-tool lookup failed (exit code {exit})."),
        };
    }

    public async Task DeleteAsync(SecretKey key, CancellationToken cancellationToken)
    {
        var (exit, _) = await RunAsync(["clear", "application", "shirmail", "key", key.StoreName], null, cancellationToken).ConfigureAwait(false);
        if (exit is not 0 and not 1)
        {
            throw new SecretVaultUnavailableException($"secret-tool clear failed (exit code {exit}).");
        }
    }

    private async Task<(int ExitCode, string Output)> RunAsync(IReadOnlyList<string> arguments, string? input, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(_tool)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        Process process;
        try
        {
            process = Process.Start(start) ?? throw new SecretVaultUnavailableException("secret-tool could not be started.");
        }
        catch (Win32Exception ex)
        {
            throw new SecretVaultUnavailableException("secret-tool (libsecret) is not installed.", ex);
        }

        using (process)
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            timeout.CancelAfter(Timeout);
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                if (input is not null)
                {
                    await process.StandardInput.WriteAsync(input.AsMemory(), timeout.Token).ConfigureAwait(false);
                }

                process.StandardInput.Close();
                await Task.WhenAll(output, errors).ConfigureAwait(false);
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                return (process.ExitCode, await output.ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException)
            {
                Stop(process);
                await Task.WhenAll(output, errors).ContinueWith(_ => { }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                throw new SecretVaultUnavailableException("secret-tool did not answer (keyring locked?).", ex);
            }
        }
    }

    private static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // Already gone.
        }
    }
}
