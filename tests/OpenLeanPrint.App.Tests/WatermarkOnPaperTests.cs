using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenLeanPrint.Compose;
using OpenLeanPrint.Core;
using OpenLeanPrint.Core.Imposition;
using OpenLeanPrint.Print;
using PdfSharpCore.Pdf;
using Xunit;

namespace OpenLeanPrint.App.Tests;

/// <summary>Looks at the rendered sheet: the file alone does not show whether letters run off it.</summary>
public class WatermarkOnPaperTests
{
    [Theory]
    [InlineData("ENTWURF", false)]
    [InlineData("ENTWURF", true)]
    [InlineData("X", false)]
    [InlineData("Nur für den internen Gebrauch, bitte nicht weitergeben", false)]
    [InlineData("Nur für den internen Gebrauch, bitte nicht weitergeben", true)]
    public void Every_letter_is_on_the_sheet(string text, bool landscape)
    {
        var paper = landscape ? new PtSize(PaperSizes.A4.Height, PaperSizes.A4.Width) : PaperSizes.A4;
        var imposer = new PdfImposer { Watermark = new Watermark { Text = text, Opacity = 1, ColorHex = "#000000" } };
        byte[] png = PdfRasterizer.RenderPagePng(
            imposer.ImposeToPdf(BlankPage(), ImpositionSettings.NUp(1, 1) with { SheetSize = paper }), 0, 72);

        var image = new FormatConvertedBitmap(BitmapFrame.Create(new MemoryStream(png)), PixelFormats.Gray8, null, 0);
        var pixels = new byte[image.PixelWidth * image.PixelHeight];
        image.CopyPixels(pixels, image.PixelWidth, 0);
        var dark = Enumerable.Range(0, pixels.Length).Where(i => pixels[i] < 128)
            .Select(i => (X: i % image.PixelWidth, Y: i / image.PixelWidth)).ToList();

        Assert.NotEmpty(dark);
        // A blank strip all round means nothing was cut off.
        Assert.InRange(dark.Min(p => p.X), 3, image.PixelWidth);
        Assert.InRange(dark.Min(p => p.Y), 3, image.PixelHeight);
        Assert.InRange(dark.Max(p => p.X), 0, image.PixelWidth - 4);
        Assert.InRange(dark.Max(p => p.Y), 0, image.PixelHeight - 4);
        // And it still goes across the sheet instead of shrinking to nothing.
        if (text.Length > 1)
            Assert.True(dark.Max(p => p.X) - dark.Min(p => p.X) > Math.Min(image.PixelWidth, image.PixelHeight) * 0.7);
    }

    private static byte[] BlankPage()
    {
        using var document = new PdfDocument();
        document.AddPage();
        using var stream = new MemoryStream();
        document.Save(stream, false);
        return stream.ToArray();
    }
}
