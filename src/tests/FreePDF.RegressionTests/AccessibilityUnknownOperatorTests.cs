// The accessibility scanner reads content with the operators it does not know (ISO 32000-1 7.8.2 allows them between
// BX and EX), and its parser met a null operator for one of them. Found on 7.20.0. Original fixtures; MIT.
using System.Text;
using Xunit;

namespace FreePDF.RegressionTests;

public partial class AccessibilityScannerTests
{
    [Theory]
    [InlineData("BX 1 vendor_op EX")]
    [InlineData("BX /Artifact BMC 1 2 vendorop EMC EX")]
    public void Content_with_an_unknown_operator_scans_as_without_it(string content)
    {
        var plain = Scan(Fixture());
        var withUnknown = Scan(Fixture(d => d.Pages[0].Contents.AppendContent().CreateStream(Encoding.ASCII.GetBytes(content))));

        Assert.Equal(plain.Status, withUnknown.Status);
        Assert.Equal(plain.Checks.Select(c => $"{c.Id}:{c.Status}"), withUnknown.Checks.Select(c => $"{c.Id}:{c.Status}"));
    }
}
