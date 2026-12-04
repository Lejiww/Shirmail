// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using System.Text;
using Shirmail.Application.Mail;

namespace Shirmail.Core.Tests.Application;

/// <summary>The Message-ID of a copy to append is read from its header section only.</summary>
public sealed class OperationProcessorTests
{
    [Theory]
    [InlineData("From: a@b.example\r\nMessage-ID: <x1@b.example>\r\nSubject: Hi\r\n\r\nBody", "<x1@b.example>")]
    [InlineData("message-id:\r\n <folded@b.example>\r\n\r\nBody", "<folded@b.example>")]
    [InlineData("Subject: Hi\r\n\r\nMessage-ID: <in-body@b.example>", null)]
    [InlineData("", null)]
    public void The_message_id_comes_from_the_headers(string mime, string? expected) =>
        Assert.Equal(expected, OperationProcessor.MessageIdOf(Encoding.ASCII.GetBytes(mime)));
}
