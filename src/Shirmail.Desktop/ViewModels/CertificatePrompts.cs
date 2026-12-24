// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Shirmail.Application.Accounts;
using Shirmail.Desktop.Localization;
using Shirmail.Domain.Accounts;

namespace Shirmail.Desktop.ViewModels;

/// <summary>
/// A certificate the server presented and Shirmail refused. The user may decide to trust exactly
/// this certificate after reading its details; nothing is trusted implicitly.
/// </summary>
public sealed partial class CertificatePromptViewModel : ObservableObject
{
    public CertificatePromptViewModel(ServerRole role, ServerCertificateInfo certificate, Localizer localizer)
    {
        Role = role;
        Certificate = certificate;
        Title = localizer[role == ServerRole.Incoming ? "account.cert.title.incoming" : "account.cert.title.outgoing"];
        Details = localizer.Format(
            "account.cert.details",
            ("subject", certificate.Subject),
            ("issuer", certificate.Issuer),
            ("from", certificate.NotBefore.ToString("d", localizer.Culture)),
            ("to", certificate.NotAfter.ToString("d", localizer.Culture)));
        Fingerprint = string.Join(':', Enumerable.Range(0, certificate.Sha256Fingerprint.Length / 2).Select(i => certificate.Sha256Fingerprint.Substring(i * 2, 2)));
    }

    public ServerRole Role { get; }

    public ServerCertificateInfo Certificate { get; }

    public string Title { get; }

    public string Details { get; }

    public string Fingerprint { get; }

    [ObservableProperty]
    public partial bool IsTrusted { get; set; }
}

/// <summary>The certificates refused during the last test of the servers of an account, one at most for each server.</summary>
public sealed class CertificatePrompts(Localizer localizer) : ObservableCollection<CertificatePromptViewModel>
{
    /// <summary>A certificate was refused, forgotten, trusted or no longer trusted.</summary>
    public event EventHandler? Changed;

    public bool AnyTrusted => this.Any(p => p.IsTrusted);

    /// <summary><paramref name="server"/> with the certificate the user trusts for it, if any.</summary>
    public ServerEndpoint Trusted(ServerRole role, ServerEndpoint server)
    {
        ArgumentNullException.ThrowIfNull(server);
        return this.FirstOrDefault(p => p.Role == role && p.IsTrusted) is { } prompt
            ? server.WithPinnedCertificate(prompt.Certificate.Sha256Fingerprint)
            : server;
    }

    /// <summary>Another server is typed: what was decided for the former one does not hold for it.</summary>
    public void Forget(ServerRole role)
    {
        if (this.FirstOrDefault(p => p.Role == role) is { } prompt)
        {
            Remove(prompt);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Asks about what the servers were refused for in <paramref name="report"/>.</summary>
    public void Show(ConnectionTestReport? report)
    {
        if (report is null)
        {
            return;
        }

        Show(ServerRole.Incoming, report.Incoming);
        Show(ServerRole.Outgoing, report.Outgoing);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Show(ServerRole role, ProbeResult? result)
    {
        var existing = this.FirstOrDefault(p => p.Role == role);
        if (result?.RejectedCertificate is { Sha256Fingerprint.Length: > 0 } certificate)
        {
            if (existing?.Certificate.Sha256Fingerprint != certificate.Sha256Fingerprint)
            {
                if (existing is not null)
                {
                    Remove(existing);
                }

                var prompt = new CertificatePromptViewModel(role, certificate, localizer);
                prompt.PropertyChanged += OnDecided;
                Add(prompt);
            }
        }
        else if (existing is { IsTrusted: false } && result is not null && result.Outcome != ProbeOutcome.CertificateRejected)
        {
            Remove(existing);
        }
    }

    private void OnDecided(object? sender, PropertyChangedEventArgs e) => Changed?.Invoke(this, EventArgs.Empty);
}
