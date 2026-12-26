using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Orbit.Core;

namespace Orbit;

public sealed partial class TrackerPicture : UserControl
{
    // Load the installed HTC product image once on the UI thread. No web request
    // or HTC artwork in the distribution. The labels also work without the PNG.
    private static readonly Lazy<BitmapImage?> Photo = new(LoadPhoto);

    private static BitmapImage? LoadPhoto()
    {
        try
        {
            if (TrackerRuntime.ProductImage() is not string path) return null;
            using var file = File.OpenRead(path);
            if (file.Length is < 24 or > 4_194_304) return null;
            using var source = file.AsRandomAccessStream();
            var bitmap = new BitmapImage { DecodePixelWidth = 256 };
            bitmap.SetSource(source);
            return bitmap.PixelWidth > 0 ? bitmap : null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    public TrackerPicture() => InitializeComponent();

    internal void Render(TrackerState? tracker, PairingSlotKind kind = PairingSlotKind.Paired)
    {
        Product.Source = tracker == null ? null : Photo.Value;
        Product.Opacity = tracker?.Connected == true || tracker?.RadioConnected == true ? 1 : 0.48;
        bool searching = tracker == null && kind == PairingSlotKind.Searching;
        Searching.Visibility = searching ? Visibility.Visible : Visibility.Collapsed;
        Searching.IsActive = searching;
        Vacancy.Visibility = kind == PairingSlotKind.Empty ? Visibility.Visible : Visibility.Collapsed;
        Fallback.Visibility = Product.Source == null && !searching && kind != PairingSlotKind.Empty
            ? Visibility.Visible : Visibility.Collapsed;
        Fallback.Text = tracker == null ? "—" : (tracker.DisplayIndex + 1).ToString();
    }
}
