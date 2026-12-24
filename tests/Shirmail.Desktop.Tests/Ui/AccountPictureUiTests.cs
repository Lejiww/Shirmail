// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Shirmail.Application.Preferences;
using Shirmail.Desktop.Controls;
using Shirmail.Desktop.ViewModels;
using Shirmail.Desktop.Views;
using Shirmail.Domain.Accounts;

namespace Shirmail.Desktop.Tests.Ui;

/// <summary>
/// The picture in front of an account's name: the account photo by default, else the icon of
/// its domain, else the letter; chosen in its settings, with an image of the computer cropped there.
/// </summary>
public sealed class AccountPictureUiTests
{
    /// <summary>A plain square image (PNG) of one colour, standing for a downloaded or picked image.</summary>
    internal static byte[] SquarePng(Color color, int size = 64)
    {
        using var target = new RenderTargetBitmap(new PixelSize(size, size));
        using (var context = target.CreateDrawingContext())
        {
            context.FillRectangle(new SolidColorBrush(color), new Rect(0, 0, size, size));
            context.DrawEllipse(Brushes.White, null, new Point(size / 2.0, size / 2.0), size / 4.0, size / 4.0);
        }

        using var stream = new MemoryStream();
        target.Save(stream, PngBitmapEncoderOptions.Default);
        return stream.ToArray();
    }

    private static (UiHarness Harness, ShellViewModel Shell, MainWindow Window) Open(AppTheme theme = AppTheme.Light, Action<UiHarness>? arrange = null)
    {
        var harness = new UiHarness(theme: theme);
        arrange?.Invoke(harness);
        UiHarness.Run(harness.AddAccountAsync);
        var shell = harness.CreateShell();
        var window = harness.ShowMainWindow(shell);
        UiHarness.Run(() => shell.InitializeAsync(CancellationToken.None));
        UiHarness.Run(() => shell.RefreshAccountPicturesAsync(force: false, CancellationToken.None));
        return (harness, shell, window);
    }

    [AvaloniaFact]
    public void Without_an_account_photo_the_icon_of_the_domain_stands_in_front_of_the_name()
    {
        var (harness, shell, window) = Open(arrange: h => h.PictureSource.DomainIcon = SquarePng(Colors.SteelBlue));
        using var _ = harness;

        var current = shell.CurrentAccount!;
        UiHarness.WaitUntil(() => current.Picture is not null, "domain icon in the navigation");
        Assert.True(current.PictureIsLogo);
        UiHarness.Pump();
        Assert.Contains(window.GetVisualDescendantsOf<AccountAvatar>(), a => a.IsVisible && a.Picture is not null && a.IsLogo);
        UiHarness.Capture(window, "navigation-account-domain-icon");
        window.Close();
    }

    [AvaloniaFact]
    public void The_account_photo_comes_first_and_the_letter_can_be_chosen_instead()
    {
        var (harness, shell, window) = Open(arrange: h =>
        {
            h.PictureSource.DomainIcon = SquarePng(Colors.SteelBlue);
            h.PictureSource.Gravatar = SquarePng(Colors.DarkOrange);
        });
        using var _ = harness;
        var current = shell.CurrentAccount!;
        UiHarness.WaitUntil(() => current.Picture is not null, "picture shown");
        Assert.True(current.PictureIsLogo);

        // Gravatar allowed in the settings: the photo replaces the icon of the domain.
        UiHarness.Run(() => shell.OpenAccountSettingsCommand.ExecuteAsync(current));
        var dialog = Assert.IsType<AccountSettingsViewModel>(shell.Overlay);
        Assert.Equal(AccountPictureKind.AccountPhoto, dialog.PictureKind);
        Assert.True(dialog.CanUseGravatar);
        Assert.True(dialog.HasPhotoHint);
        dialog.UseGravatar = true;
        UiHarness.Run(() => dialog.SaveCommand.ExecuteAsync(null));
        UiHarness.WaitUntil(() => shell.CurrentAccount is { Picture: not null, PictureIsLogo: false }, "account photo in the navigation");

        // The letter on the colour, chosen on purpose.
        UiHarness.Run(() => shell.OpenAccountSettingsCommand.ExecuteAsync(shell.CurrentAccount));
        dialog = Assert.IsType<AccountSettingsViewModel>(shell.Overlay);
        Assert.NotNull(dialog.PictureOptions.Single(o => o.Kind == AccountPictureKind.AccountPhoto).Image);
        dialog.ChoosePictureCommand.Execute(dialog.PictureOptions.Single(o => o.Kind == AccountPictureKind.Letter));
        Assert.Null(dialog.PreviewPicture);
        UiHarness.Run(() => dialog.SaveCommand.ExecuteAsync(null));
        UiHarness.WaitUntil(() => shell.CurrentAccount is { Picture: null }, "letter in the navigation");
        Assert.Equal(AccountPictureKind.Letter, UiHarness.Run(() => harness.Accounts.ListAsync(CancellationToken.None)).Single().Picture);
        window.Close();
    }

    /// <summary>The image replaced is destroyed: a list that still showed it could not be laid out any more.</summary>
    [AvaloniaFact]
    public void A_picture_renewed_while_the_accounts_are_listed_is_shown_there_too()
    {
        var (harness, shell, window) = Open(arrange: h => h.PictureSource.DomainIcon = SquarePng(Colors.SteelBlue));
        using var _ = harness;
        UiHarness.Run(() => shell.OpenAccountsCommand.ExecuteAsync(null));
        UiHarness.Settle();
        AssertListed();

        harness.PictureSource.DomainIcon = SquarePng(Colors.DarkOrange);
        UiHarness.Run(() => shell.RefreshAccountPicturesAsync(force: true, CancellationToken.None));
        window.Width += 40;
        UiHarness.Settle();
        AssertListed();
        window.Close();

        void AssertListed()
        {
            var listed = Assert.Single(window.GetVisualDescendantsOf<AccountsView>()).GetVisualDescendantsOf<AccountAvatar>();
            var avatar = Assert.Single(listed);
            Assert.NotNull(avatar.Picture);
            Assert.Same(shell.CurrentAccount!.Picture, avatar.Picture);
            Assert.True(avatar.Picture.Size.Width > 0);
            Assert.True(avatar.IsLogo);
        }
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void An_image_of_the_computer_is_cropped_then_shown_in_front_of_the_name(AppTheme theme)
    {
        var (harness, shell, window) = Open(theme, h => h.PictureSource.DomainIcon = SquarePng(Colors.SteelBlue));
        using var _ = harness;
        var suffix = theme.ToString().ToLowerInvariant();

        UiHarness.Run(() => shell.OpenAccountSettingsCommand.ExecuteAsync(shell.CurrentAccount));
        var dialog = Assert.IsType<AccountSettingsViewModel>(shell.Overlay);
        UiHarness.WaitUntil(() => dialog.PreviewPicture is not null, "previews read");
        UiHarness.Pump();
        Assert.True(UiHarness.Find<ItemsControl>(window, "PictureChoices").IsVisible);
        UiHarness.Capture(window, $"account-settings-picture-{suffix}");

        // A file that is not an image is refused.
        UiHarness.Run(() => dialog.OpenCropperAsync("not an image"u8.ToArray()));
        Assert.False(dialog.IsCropping);
        Assert.Equal(harness.Localizer["accountSettings.picture.unreadable"], dialog.StatusText);

        UiHarness.Run(() => dialog.OpenCropperAsync(SquarePng(Colors.MediumSeaGreen, 400)));
        Assert.True(dialog.IsCropping);
        UiHarness.Pump();
        var cropper = UiHarness.Find<ImageCropper>(window, "Cropper");
        Assert.True(cropper.IsVisible);
        cropper.Zoom = 1.3;
        UiHarness.Pump();
        UiHarness.Capture(window, $"account-settings-crop-{suffix}");

        UiHarness.Find<Button>(window, "CropApply").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.False(dialog.IsCropping);
        Assert.Equal(AccountPictureKind.CustomImage, dialog.PictureKind);
        Assert.NotNull(dialog.PreviewPicture);
        Assert.True(dialog.HasChanges);

        UiHarness.Run(() => dialog.SaveCommand.ExecuteAsync(null));
        Assert.Null(shell.Overlay);
        UiHarness.WaitUntil(() => shell.CurrentAccount is { Picture: not null, PictureIsLogo: false }, "custom image in the navigation");
        Assert.Contains(harness.PictureStore.Items, p => p.Key.StartsWith("custom-", StringComparison.Ordinal) && p.Value.Image.Length > 0);
        UiHarness.Pump();
        UiHarness.Capture(window, $"navigation-account-custom-image-{suffix}");
        window.Close();
    }
}
