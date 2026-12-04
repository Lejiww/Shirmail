// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shirmail.Application.Mail;
using Shirmail.Desktop.Icons;
using Shirmail.Desktop.Localization;
using Shirmail.Desktop.Services;
using Shirmail.Domain.Accounts;
using Shirmail.Domain.Mail;

namespace Shirmail.Desktop.ViewModels;

public enum MessageDetailsTab
{
    Summary,
    Route,
    Headers,
}

/// <summary>One authentication check as shown: method, result, what it was about.</summary>
public sealed record AuthCheckRowViewModel(string Name, string Hint, string ResultText, string Detail, string? Comment, IconKind Icon, string BrushKey)
{
    public bool HasComment => !string.IsNullOrWhiteSpace(Comment);
}

/// <summary>A labelled value of the sender's identity (From, Reply-To, origin…).</summary>
public sealed record IdentityRowViewModel(string Label, string Value);

/// <summary>A server the message went through.</summary>
public sealed record RouteHopViewModel(string Step, string FromText, string ByText, string DateText, string DelayText, string EncryptionText, IconKind EncryptionIcon, string EncryptionBrushKey, string Raw)
{
    public bool HasDelay => DelayText.Length > 0;
}

/// <summary>
/// "Message details": the full headers of a message and what they say about where it really comes
/// from (SPF, DKIM, DMARC as checked by the receiving server, the route through the servers, the
/// sender identities). The headers are read from the server when the page opens.
/// </summary>
public sealed partial class MessageDetailsViewModel : ObservableObject, IOverlayPage, IDisposable
{
    void IOverlayPage.RequestClose() => Close();

    private readonly MessageHeaders _headers;
    private readonly AccountId _accountId;
    private readonly MessageKey _key;
    private readonly Localizer _localizer;
    private readonly DateTimeOffset _date;
    private IReadOnlyList<HeaderField> _fields = [];

    public MessageDetailsViewModel(MessageHeaders headers, AccountId accountId, MessageKey key, string subject, DateTimeOffset date, Localizer localizer)
    {
        _headers = headers;
        _accountId = accountId;
        _key = key;
        _localizer = localizer;
        _date = date;
        Subject = MessageText.StripInvisibleControls(subject);
    }

    /// <summary>Save dialogs (none: the report cannot be saved).</summary>
    public IFileDialogs? Files { get; init; }

    public TimeProvider Time { get; init; } = TimeProvider.System;

    public bool CanSave => Files is not null;

    /// <summary>Result of the last save, shown next to the button.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSaveStatus))]
    public partial string SaveStatusText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool SaveFailed { get; private set; }

    public bool HasSaveStatus => SaveStatusText.Length > 0;

    public event EventHandler? CloseRequested;

    /// <summary>Text the view puts on the clipboard.</summary>
    public event EventHandler<string>? CopyRequested;

    public string Subject { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSummaryTab), nameof(IsRouteTab), nameof(IsHeadersTab))]
    public partial MessageDetailsTab Tab { get; set; }

    public bool IsSummaryTab => Tab == MessageDetailsTab.Summary;

    public bool IsRouteTab => Tab == MessageDetailsTab.Route;

    public bool IsHeadersTab => Tab == MessageDetailsTab.Headers;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoaded))]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoaded))]
    public partial bool HasError { get; set; }

    public bool IsLoaded => !IsLoading && !HasError && Report is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoaded))]
    public partial OriginReport? Report { get; private set; }

    [ObservableProperty]
    public partial string VerdictTitle { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string VerdictText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial IconKind VerdictIcon { get; private set; } = IconKind.Info;

    [ObservableProperty]
    public partial string VerdictBrushKey { get; private set; } = "Brush.Text.Secondary";

    [ObservableProperty]
    public partial string CheckedByText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string HeadersText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string HeadersCountText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string RouteSummaryText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasCopied { get; private set; }

    public ObservableCollection<AuthCheckRowViewModel> Checks { get; } = [];

    public ObservableCollection<string> Warnings { get; } = [];

    public ObservableCollection<IdentityRowViewModel> Identity { get; } = [];

    public ObservableCollection<RouteHopViewModel> Route { get; } = [];

    public bool HasWarnings => Warnings.Count > 0;

    public bool HasRoute => Route.Count > 0;

    public bool HasCheckedBy => CheckedByText.Length > 0;

    // Cancelled when the window closes: a reading of the server still running then is stopped, never shown.
    private readonly CancellationTokenSource _closing = new();

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        if (_closing.IsCancellationRequested)
        {
            return;
        }

        using var loading = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _closing.Token);
        var token = loading.Token;
        IsLoading = true;
        HasError = false;
        try
        {
            var result = await Task.Run(() => _headers.LoadAsync(_accountId, _key, token), token);
            if (token.IsCancellationRequested)
            {
                return;
            }

            if (result.Succeeded)
            {
                Show(result.Headers, result.Origin!);
            }
            else
            {
                HasError = true;
            }
        }
        catch (OperationCanceledException) when (_closing.IsCancellationRequested)
        {
            // Closed meanwhile.
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private Task RetryAsync() => LoadAsync(CancellationToken.None);

    [RelayCommand]
    private void ShowTab(MessageDetailsTab tab) => Tab = tab;

    [RelayCommand]
    private void CopyHeaders()
    {
        if (HeadersText.Length > 0)
        {
            CopyRequested?.Invoke(this, HeadersText);
            HasCopied = true;
        }
    }

    [RelayCommand]
    private void Close()
    {
        _closing.Cancel();
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        _closing.Cancel();
        _closing.Dispose();
    }

    /// <summary>The full report as JSON, with stable codes for external tools.</summary>
    [RelayCommand]
    private Task SaveJsonAsync() => SaveAsync(
        new SaveFileType(_localizer["details.save.json.type"], "*.json", "json"),
        (stream, ct) => MessageDetailsJson.WriteAsync(stream, ReportSubject(), Report!, _fields, ct));

    /// <summary>The complete report as text, in the interface language.</summary>
    [RelayCommand]
    private Task SaveTextAsync() => SaveAsync(
        new SaveFileType(_localizer["details.save.text.type"], "*.txt", "txt"),
        async (stream, ct) =>
        {
            var bytes = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true).GetPreamble()
                .Concat(System.Text.Encoding.UTF8.GetBytes(BuildText())).ToArray();
            await stream.WriteAsync(bytes, ct);
        });

    private async Task SaveAsync(SaveFileType type, Func<Stream, CancellationToken, Task> write)
    {
        if (Files is not { } files || Report is null)
        {
            return;
        }

        SaveStatusText = string.Empty;
        var name = _localizer.Format("details.save.fileName", ("date", _date.ToLocalTime().ToString("yyyy-MM-dd-HHmmss", CultureInfo.InvariantCulture))) + "." + type.Extension;
        try
        {
            var stream = await files.SaveFileAsync(_localizer["details.save.dialog"], name, type, CancellationToken.None);
            if (stream is null)
            {
                return;
            }

            await using (stream)
            {
                await write(stream, CancellationToken.None);
                await stream.FlushAsync(CancellationToken.None);
            }

            SaveFailed = false;
            SaveStatusText = _localizer["details.save.done"];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            SaveFailed = true;
            SaveStatusText = _localizer["details.save.failed"];
        }
    }

    private MessageDetailsSubject ReportSubject() => new(Subject, _date, Time.GetLocalNow(), _localizer["app.name"]);

    /// <summary>Everything the window shows, then every header as received, as plain text in the interface language.</summary>
    public string BuildText()
    {
        if (Report is not { } report)
        {
            return string.Empty;
        }

        var nl = Environment.NewLine;
        var text = new System.Text.StringBuilder();
        var title = _localizer["details.title"];
        text.Append(title).Append(nl).Append(new string('=', title.Length)).Append(nl);
        Line("details.report.subject", Subject);
        Line("details.report.date", _date.ToLocalTime().ToString("F", _localizer.Culture));
        text.Append(_localizer.Format("details.report.generated", ("date", Time.GetLocalNow().ToString("F", _localizer.Culture)), ("app", _localizer["app.name"]))).Append(nl);

        Section(_localizer["details.tab.summary"]);
        text.Append(VerdictTitle).Append(nl).Append(VerdictText).Append(nl);
        if (HasCheckedBy)
        {
            text.Append(CheckedByText).Append(nl);
        }

        if (Warnings.Count > 0)
        {
            Section(_localizer["details.warnings"]);
            foreach (var warning in Warnings)
            {
                text.Append(_localizer.Format("details.report.listItem", ("text", warning))).Append(nl);
            }
        }

        Section(_localizer["details.checks"]);
        foreach (var check in Checks)
        {
            text.Append(_localizer.Format("details.report.field", ("name", check.Name), ("value", check.ResultText))).Append(nl);
            text.Append("  ").Append(check.Hint).Append(nl);
            if (check.Detail.Length > 0)
            {
                text.Append("  ").Append(check.Detail).Append(nl);
            }

            if (check.HasComment)
            {
                text.Append("  ").Append(check.Comment).Append(nl);
            }
        }

        Section(_localizer["details.identity"]);
        foreach (var row in Identity)
        {
            Line(row.Label, row.Value, translate: false);
        }

        Section(_localizer.Format("details.report.sectionCount", ("name", _localizer["details.tab.route"]), ("count", RouteSummaryText)));
        if (Route.Count == 0)
        {
            text.Append(_localizer["details.route.empty"]).Append(nl);
        }

        foreach (var hop in Route)
        {
            text.Append(DisplayText.Dotted(_localizer, hop.Step, hop.DateText, hop.HasDelay ? hop.DelayText : null)).Append(nl);
            text.Append("  ").Append(hop.FromText).Append(nl);
            text.Append("  ").Append(hop.ByText).Append(nl);
            text.Append("  ").Append(hop.EncryptionText).Append(nl);
            foreach (var line in hop.Raw.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
            {
                text.Append("    ").Append(line.TrimStart()).Append(nl);
            }

            text.Append(nl);
        }

        Section(_localizer.Format("details.report.sectionCount", ("name", _localizer["details.tab.headers"]), ("count", HeadersCountText)));
        text.Append(HeadersText.Replace("\n", nl, StringComparison.Ordinal)).Append(nl);
        return text.ToString();

        void Section(string name)
        {
            var upper = name.ToUpper(_localizer.Culture);
            text.Append(nl).Append(upper).Append(nl).Append(new string('-', upper.Length)).Append(nl);
        }

        void Line(string label, string value, bool translate = true) =>
            text.Append(_localizer.Format("details.report.field", ("name", translate ? _localizer[label] : label), ("value", value))).Append(nl);
    }

    private void Show(IReadOnlyList<HeaderField> headers, OriginReport report)
    {
        _fields = headers;
        Report = report;
        HeadersText = MessageText.StripInvisibleControls(string.Join('\n', headers.Select(h => h.Raw.Replace("\r\n", "\n", StringComparison.Ordinal))));
        HeadersCountText = _localizer.Plural("details.headers.count", headers.Count);

        var domain = Clean(report.FromDomain) is { Length: > 0 } d ? d : _localizer["details.domain.unknown"];
        VerdictTitle = _localizer[$"details.verdict.{report.Verdict}.title"];
        VerdictText = _localizer.Format($"details.verdict.{report.Verdict}.text", ("domain", domain));
        (VerdictIcon, VerdictBrushKey) = Look(report.Verdict);
        CheckedByText = report.AuthServer is { } server ? _localizer.Format("details.checkedBy", ("server", Clean(server))) : string.Empty;
        OnPropertyChanged(nameof(HasCheckedBy));

        Checks.Clear();
        Checks.Add(Row(report.Dmarc));
        Checks.Add(Row(report.Spf));
        if (report.Dkim.Count == 0)
        {
            Checks.Add(Row(new AuthCheck(AuthMethod.Dkim, AuthVerdict.Missing, null, null)));
        }

        foreach (var dkim in report.Dkim)
        {
            Checks.Add(Row(dkim));
        }

        Warnings.Clear();
        foreach (var warning in report.Warnings)
        {
            Warnings.Add(_localizer[$"details.warning.{warning}"]);
        }

        OnPropertyChanged(nameof(HasWarnings));
        ShowIdentity(report);
        ShowRoute(report);
    }

    private void ShowIdentity(OriginReport report)
    {
        Identity.Clear();
        Add("details.field.from", report.From);
        Add("details.field.replyTo", report.ReplyTo);
        Add("details.field.returnPath", report.ReturnPath);
        Add("details.field.sender", report.Sender);
        if (report.OriginIp is { } ip)
        {
            Add("details.field.origin", report.OriginHost is { } host ? _localizer.Format("details.origin.value", ("ip", ip), ("host", Clean(host))) : ip);
        }

        Add("details.field.mailer", report.Mailer);
        Add("details.field.messageId", report.MessageId);
        if (report.TotalDelay is { } total)
        {
            Add("details.field.transit", Duration(total));
        }

        void Add(string label, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                Identity.Add(new IdentityRowViewModel(_localizer[label], Clean(value)));
            }
        }
    }

    private void ShowRoute(OriginReport report)
    {
        Route.Clear();
        var unknown = _localizer["details.hop.unknown"];
        for (var i = 0; i < report.Route.Count; i++)
        {
            var hop = report.Route[i];
            var fromName = Clean(hop.FromReverseName ?? hop.FromHost) is { Length: > 0 } n ? n : unknown;
            var fromText = hop.FromIp is { } ip
                ? _localizer.Format(hop.IsPublicIp ? "details.hop.fromIp" : "details.hop.fromPrivateIp", ("host", fromName), ("ip", ip))
                : _localizer.Format("details.hop.from", ("host", fromName));
            var byText = _localizer.Format("details.hop.by", ("host", Clean(hop.ByHost) is { Length: > 0 } b ? b : unknown));
            if (Clean(hop.Protocol) is { Length: > 0 } protocol)
            {
                byText = _localizer.Format("details.hop.byWith", ("host", Clean(hop.ByHost) is { Length: > 0 } h ? h : unknown), ("protocol", protocol));
            }

            var (encryption, icon, brush) = hop.Encrypted switch
            {
                true => (_localizer["details.hop.encrypted"], IconKind.Lock, "Brush.Success"),
                false => (_localizer["details.hop.plain"], IconKind.Warning, hop.IsPublicIp ? "Brush.Warning" : "Brush.Text.Secondary"),
                null => (_localizer["details.hop.unknownEncryption"], IconKind.Info, "Brush.Text.Secondary"),
            };
            Route.Add(new RouteHopViewModel(
                _localizer.Format("details.hop.step", ("n", i + 1)),
                fromText,
                byText,
                hop.Date is { } date ? date.ToLocalTime().ToString("G", _localizer.Culture) : string.Empty,
                hop.Delay is { } delay ? _localizer.Format("details.hop.delay", ("delay", Duration(delay))) : string.Empty,
                encryption,
                icon,
                brush,
                MessageText.StripInvisibleControls(hop.Raw)));
        }

        RouteSummaryText = _localizer.Plural("details.route.count", Route.Count);
        OnPropertyChanged(nameof(HasRoute));
    }

    private AuthCheckRowViewModel Row(AuthCheck check)
    {
        var method = check.Method.ToString();
        var (icon, brush) = check.Verdict switch
        {
            AuthVerdict.Pass => (IconKind.Success, "Brush.Success"),
            AuthVerdict.Fail or AuthVerdict.PermError => (IconKind.Error, "Brush.Error"),
            AuthVerdict.SoftFail or AuthVerdict.TempError or AuthVerdict.Policy => (IconKind.Warning, "Brush.Warning"),
            _ => (IconKind.Info, "Brush.Text.Secondary"),
        };
        var detail = string.Empty;
        if (Clean(check.Domain) is { Length: > 0 } domain)
        {
            detail = check.Selector is { } selector
                ? _localizer.Format("details.check.domainSelector", ("domain", domain), ("selector", Clean(selector)))
                : _localizer.Format("details.check.domain", ("domain", domain));
            detail = DisplayText.Dotted(_localizer, detail, _localizer[check.IsAligned ? "details.check.aligned" : "details.check.notAligned"]);
        }

        return new AuthCheckRowViewModel(
            _localizer[$"details.check.{method}.name"],
            _localizer[$"details.check.{method}.hint"],
            _localizer[$"details.result.{check.Verdict}"],
            detail,
            check.Comment is null ? null : Clean(check.Comment),
            icon,
            brush);
    }

    private static (IconKind Icon, string Brush) Look(OriginVerdict verdict) => verdict switch
    {
        OriginVerdict.Verified => (IconKind.Success, "Brush.Success"),
        OriginVerdict.Failed => (IconKind.Error, "Brush.Error"),
        _ => (IconKind.Warning, "Brush.Warning"),
    };

    private string Duration(TimeSpan span)
    {
        var seconds = (long)Math.Round(span.TotalSeconds);
        return seconds switch
        {
            < 60 => _localizer.Format("details.duration.seconds", ("s", seconds)),
            < 3600 => _localizer.Format("details.duration.minutes", ("m", seconds / 60), ("s", seconds % 60)),
            < 86400 => _localizer.Format("details.duration.hours", ("h", seconds / 3600), ("m", seconds % 3600 / 60)),
            _ => _localizer.Format("details.duration.days", ("d", seconds / 86400), ("h", seconds % 86400 / 3600)),
        };
    }

    /// <summary>Header text is untrusted: no direction overrides or invisible controls on screen.</summary>
    private static string Clean(string? text) => MessageText.StripInvisibleControls(text ?? string.Empty).Trim();
}
