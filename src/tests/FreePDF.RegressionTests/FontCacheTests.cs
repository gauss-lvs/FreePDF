// Original synthetic font and concurrency tests. MIT; see LICENSE.
using System.Reflection;
using MigraDoc.DocumentObjectModel;
using MigraDoc.Rendering;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace FreePDF.RegressionTests;

static class TestFonts
{
    /// <summary>
    /// Makes the synthetic fonts answer every font request. If another resolver or none is set, a test that ran before
    /// may already have resolved a font, and the resolver cannot change after that: the font management then starts
    /// again from its first state.
    /// </summary>
    public static void Initialize()
    {
        if (GlobalFontSettings.FontResolver is SyntheticResolver)
            return;
        GlobalFontSettings.ResetFontManagement();
        GlobalFontSettings.FontResolver = new SyntheticResolver();
    }

    /// <summary>
    /// Sets the synthetic resolver again after a test reset the font management.
    /// </summary>
    public static void Reinstall() => GlobalFontSettings.FontResolver = new SyntheticResolver();

    sealed class SyntheticResolver : IFontResolver
    {
        // "FreePDF Supplementary" has glyphs beyond U+FFFF and 150 distinct Latin Extended glyphs; any other family
        // is the synthetic box font.
        public FontResolverInfo ResolveTypeface(string familyName, bool bold, bool italic)
            => new(familyName == "FreePDF Supplementary" ? "supplementary" : "synthetic", bold, italic);

        public byte[] GetFont(string faceName)
        {
            using var input = typeof(TestFonts).Assembly.GetManifestResourceStream($"FreePDF.RegressionTests.Assets.{faceName}.ttf")!;
            using var output = new MemoryStream();
            input.CopyTo(output);
            return output.ToArray();
        }
    }
}

public class TestFontsTests
{
    // xunit runs the test classes in a random order. A class that runs first can resolve a font with another resolver
    // (on Windows, the installed fonts answer when no resolver is set), and the resolver cannot change after that.
    [Fact]
    public void The_test_fonts_are_set_up_after_a_test_used_another_font_resolver()
    {
        GlobalFontSettings.ResetFontManagement();
        GlobalFontSettings.FontResolver = new OtherResolver();
        _ = new XFont("FreePDF Synthetic", 10);

        TestFonts.Initialize();

        Assert.Equal("synthetic", GlobalFontSettings.FontResolver!.ResolveTypeface("FreePDF Synthetic", false, false)!.FaceName);
    }

    sealed class OtherResolver : IFontResolver
    {
        public FontResolverInfo ResolveTypeface(string familyName, bool bold, bool italic) => new("other", bold, italic);

        public byte[] GetFont(string faceName)
        {
            using var input = typeof(TestFonts).Assembly.GetManifestResourceStream("FreePDF.RegressionTests.Assets.synthetic.ttf")!;
            using var output = new MemoryStream();
            input.CopyTo(output);
            return output.ToArray();
        }
    }
}

public class FontCacheTests
{
    static readonly Func<Font, XFont> ConvertFont = (Func<Font, XFont>)Delegate.CreateDelegate(typeof(Func<Font, XFont>),
        typeof(DocumentRenderer).Assembly.GetType("MigraDoc.Rendering.FontHandler")!
            .GetMethod("FontToXFont", BindingFlags.Static | BindingFlags.NonPublic)!);

    public FontCacheTests() => TestFonts.Initialize();

    [Fact]
    public void Mutating_a_font_invalidates_the_cached_conversion()
    {
        var font = new Font("FreePDF Synthetic", 12);
        Assert.Equal(12, ConvertFont(font).Size);
        font.Size = 24;
        font.Bold = true;
        var converted = ConvertFont(font);
        Assert.Equal(24, converted.Size);
        Assert.True(converted.Bold);
    }

    [Fact]
    public void Parallel_conversions_never_return_another_documents_font()
    {
        Parallel.For(0, 8, worker =>
        {
            var size = 9 + worker * 3;
            var font = new Font("FreePDF Synthetic", size);
            for (var i = 0; i < 5000; i++)
                Assert.Equal(size, ConvertFont(font).Size);
        });
    }
}
