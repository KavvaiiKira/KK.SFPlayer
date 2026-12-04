using Avalonia;
using Avalonia.Media;
using KK.SFPlayer.Services;
using Xunit;

namespace KK.SFPlayer.Tests
{
    public sealed class ArtworkPaletteTests
    {
        [Fact]
        public void UsesTheDominantArtworkColor()
        {
            byte[] pixels = [40, 100, 220, 255, 40, 100, 220, 255, 40, 100, 220, 255, 220, 40, 40, 255];
            Assert.Equal(Color.FromRgb(220, 100, 40), ArtworkPalette.AnalyzePixels(pixels, new PixelSize(4, 1), 16));
        }

        [Fact]
        public void TransparentWhiteAndBlackPixelsDoNotWashOutTheAccent()
        {
            byte[] pixels = [0, 0, 0, 255, 255, 255, 255, 255, 200, 20, 40, 0, 80, 160, 40, 255];
            Assert.Equal(Color.FromRgb(40, 160, 80), ArtworkPalette.AnalyzePixels(pixels, new PixelSize(4, 1), 16));
        }

        [Fact]
        public void MissingAndNeutralArtworkHaveStableFallbacks()
        {
            Assert.Equal(Color.FromRgb(139, 92, 246), ArtworkPalette.GetAccent(null));
            Assert.Equal(Color.FromRgb(95, 98, 110), ArtworkPalette.AnalyzePixels([0, 0, 0, 255], new PixelSize(1, 1), 4));
        }
    }
}
