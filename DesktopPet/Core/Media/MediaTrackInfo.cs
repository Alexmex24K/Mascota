using Avalonia.Media.Imaging;

namespace DesktopPet.Core.Media;

/// <summary>A snapshot of whatever track the system reports as currently playing.</summary>
public sealed record MediaTrackInfo(string Title, string Artist, string Album, Bitmap? Thumbnail);
