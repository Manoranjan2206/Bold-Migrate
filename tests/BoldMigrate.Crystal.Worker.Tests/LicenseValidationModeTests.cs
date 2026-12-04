using Xunit;

namespace BoldReports.Convertor.CrystalReportToSSRS.ConsoleTests
{
    /// <summary>
    /// Whether a licence is validated offline or online. This is a speed decision as much as a
    /// correctness one: online validation is a network round-trip on <em>every</em> launch of
    /// BoldRender.exe, and one report's expression bisection launches it many times over. An operator
    /// who wrote a .env holding only BOLD_LICENSE_KEY used to pay for all of them without being told.
    /// </summary>
    public class LicenseValidationModeTests
    {
        [Fact]
        public void AnAbsentSettingMeansOffline()
        {
            // This is the case that mattered: the common .env has the key and nothing else.
            Assert.True(EnvFile.IsOfflineValidation(null));
            Assert.True(EnvFile.IsOfflineValidation(string.Empty));
        }

        [Theory]
        [InlineData("true")]
        [InlineData("TRUE")]
        [InlineData("yes")]
        [InlineData("1")]
        [InlineData("anything else")]
        public void AnythingThatIsNotAPlainNoMeansOffline(string written) =>
            Assert.True(EnvFile.IsOfflineValidation(written));

        [Theory]
        [InlineData("false")]
        [InlineData("False")]
        [InlineData("no")]
        [InlineData("0")]
        public void OnlyAnExplicitNoAsksForOnlineValidation(string written) =>
            Assert.False(EnvFile.IsOfflineValidation(written));

        [Fact]
        public void IsTrueIsStillStrictWhereItIsUsedForOtherFlags()
        {
            // IsOfflineValidation is deliberately not IsTrue: a missing flag means offline here, while
            // a missing flag means false everywhere else that reads a .env.
            Assert.False(EnvFile.IsTrue(null));
            Assert.False(EnvFile.IsTrue("anything else"));
            Assert.True(EnvFile.IsTrue("yes"));
        }
    }
}
