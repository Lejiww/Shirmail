// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Mail;
using Shirmail.Domain.Mail;

namespace Shirmail.Core.Tests.Application;

public sealed class AttachmentOpeningTests
{
    private static AttachmentInfo File(string name, string type = "application/octet-stream") => new(name, type, 100, "2");

    [Theory]
    [InlineData("report.pdf", AttachmentOpenMode.Preview)]
    [InlineData("notes.TXT", AttachmentOpenMode.Preview)]
    [InlineData("photo.jpeg", AttachmentOpenMode.Preview)]
    [InlineData("page.html", AttachmentOpenMode.Preview)]
    [InlineData("data.csv", AttachmentOpenMode.Preview)]
    [InlineData("clip.mp4", AttachmentOpenMode.Preview)]
    [InlineData("contract.docx", AttachmentOpenMode.System)]
    [InlineData("archive.zip", AttachmentOpenMode.System)]
    [InlineData("setup.exe", AttachmentOpenMode.ConfirmThenSystem)]
    [InlineData("install.msi", AttachmentOpenMode.ConfirmThenSystem)]
    [InlineData("run.bat", AttachmentOpenMode.ConfirmThenSystem)]
    [InlineData("script.ps1", AttachmentOpenMode.ConfirmThenSystem)]
    [InlineData("payload.js", AttachmentOpenMode.ConfirmThenSystem)]
    [InlineData("shortcut.lnk", AttachmentOpenMode.ConfirmThenSystem)]
    [InlineData("budget.xlsm", AttachmentOpenMode.ConfirmThenSystem)]
    public void Each_kind_of_file_opens_its_own_way(string name, AttachmentOpenMode expected) =>
        Assert.Equal(expected, AttachmentOpening.ModeOf(File(name)));

    [Fact]
    public void A_program_disguised_by_its_declared_type_is_still_a_program() =>
        Assert.Equal(AttachmentOpenMode.ConfirmThenSystem, AttachmentOpening.ModeOf(File("invoice.pdf.exe", "application/pdf")));

    [Fact]
    public void Text_under_another_name_is_previewed_as_text()
    {
        Assert.Equal("data.csv.txt", AttachmentOpening.PreviewFileName(File("data.csv")));
        Assert.Equal("report.pdf", AttachmentOpening.PreviewFileName(File("report.pdf")));
        Assert.Null(AttachmentOpening.PreviewFileName(File("contract.docx")));
        Assert.Null(AttachmentOpening.PreviewFileName(File("setup.exe")));
    }

    [Fact]
    public void A_file_without_extension_is_previewed_from_its_declared_type()
    {
        Assert.Equal("scan.pdf", AttachmentOpening.PreviewFileName(File("scan", "application/pdf")));
        Assert.Equal("readme.txt", AttachmentOpening.PreviewFileName(File("readme", "text/plain")));
        Assert.Equal(AttachmentOpenMode.System, AttachmentOpening.ModeOf(File("blob")));
    }

    [Fact]
    public void A_pdf_opens_in_the_system_application_where_the_web_view_cannot_show_it()
    {
        Assert.Equal(AttachmentOpenMode.System, AttachmentOpening.ModeOf(File("report.pdf"), previewsPdf: false));
        Assert.Null(AttachmentOpening.PreviewFileName(File("scan", "application/pdf"), previewsPdf: false));
        Assert.Equal(AttachmentOpenMode.Preview, AttachmentOpening.ModeOf(File("photo.jpg"), previewsPdf: false));
    }
}
