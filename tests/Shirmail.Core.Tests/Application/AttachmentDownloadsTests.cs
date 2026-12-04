// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Shirmail.Application.Mail;

namespace Shirmail.Core.Tests.Application;

/// <summary>Files that can run code when opened are told apart from documents.</summary>
public sealed class AttachmentDownloadsTests
{
    [Theory]
    [InlineData("invoice.exe")]
    [InlineData("link.url")]
    [InlineData("share.scf")]
    [InlineData("help.chm")]
    [InlineData("setup.msix")]
    [InlineData("app.appx")]
    [InlineData("bundle.appxbundle")]
    [InlineData("panel.settingcontent-ms")]
    [InlineData("addin.xll")]
    [InlineData("addin.xlam")]
    [InlineData("template.dotm")]
    [InlineData("deck.ppam")]
    [InlineData("module.psm1")]
    [InlineData("component.wsc")]
    [InlineData("driver.inf")]
    [InlineData("disk.vhdx")]
    [InlineData("run.command")]
    [InlineData("launcher.desktop")]
    [InlineData("SCRIPT.PS1")]
    [InlineData("invoice.pdf.exe")]
    [InlineData("invoice.exe.")]
    [InlineData("invoice.exe  ")]
    public void Files_that_can_run_code_are_flagged(string name) => Assert.True(AttachmentDownloads.IsPotentiallyExecutable(name));

    [Theory]
    [InlineData("photo.jpg")]
    [InlineData("report.pdf")]
    [InlineData("contract.docx")]
    [InlineData("data.xlsx")]
    [InlineData("archive.zip")]
    [InlineData("noextension")]
    [InlineData("")]
    public void Documents_are_not_flagged(string name) => Assert.False(AttachmentDownloads.IsPotentiallyExecutable(name));
}
