using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using MdModManager.Services;
using MdModManager.ViewModels;
using SkiaSharp;

namespace MdModManager.Views;

public partial class AccountSignInView : UserControl
{
    public AccountSignInView() => InitializeComponent();

    internal static async Task<Bitmap?> SelectAvatarAsync(TopLevel top)
    {
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = I18nService.Instance["Auth_Avatar"],
            FileTypeFilter = [new FilePickerFileType("PNG / JPEG") { Patterns = ["*.png", "*.jpg", "*.jpeg"] }]
        });
        if (files.Count == 0) return null;
        await using var stream = await files[0].OpenReadAsync();
        if (stream.Length is <= 0 or > 5242880) throw new InvalidDataException();
        return await Task.Run(() =>
        {
            using var codec = SKCodec.Create(stream);
            if (codec == null || codec.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg) ||
                codec.Info.Width is < 1 or > 4096 || codec.Info.Height is < 1 or > 4096) throw new InvalidDataException();
            using var image = SKBitmap.Decode(codec) ?? throw new InvalidDataException();
            using var target = new SKBitmap(160, 160);
            using var canvas = new SKCanvas(target);
            float r = Math.Min(image.Width, image.Height) / 2f;
            float x = image.Width / 2f, y = image.Height / 2f;
            canvas.DrawBitmap(image, new SKRect(x-r, y-r, x+r, y+r), new SKRect(0,0,160,160));
            using var png = target.Encode(SKEncodedImageFormat.Png, 100);
            using var source = png.AsStream();
            return new Bitmap(source);
        });
    }

    private async void PickAvatar(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not UploadPaneViewModel vm || TopLevel.GetTopLevel(this) is not { } top) return;
        try
        {
            var avatar = await SelectAvatarAsync(top);
            if (avatar == null) return;
            if (!IsLoaded || DataContext != vm || !vm.IsSetup || !vm.Registering || vm.Busy) avatar.Dispose();
            else { vm.SetAvatar(avatar); vm.AccountStatus = ""; }
        }
        catch (Exception) { vm.AccountStatus = I18nService.Instance["Auth_InvalidImage"]; }
    }
}
