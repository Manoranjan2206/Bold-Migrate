using BoldMigrate.Core;
using Xunit;

namespace BoldMigrate.Core.Tests;

public class ErrorCatalogueTests
{
    [Fact]
    public void ErrorCatalogue_AllExpectedCodes_ExistAndHaveMessages()
    {
        var expectedCodes = new[]
        {
            ErrorCatalogue.Src001, ErrorCatalogue.Src002, ErrorCatalogue.Src003, ErrorCatalogue.Src004,
            ErrorCatalogue.Dst001, ErrorCatalogue.Dst002, ErrorCatalogue.Dst003, ErrorCatalogue.Dst004,
            ErrorCatalogue.Cred001, ErrorCatalogue.Cred002, ErrorCatalogue.Cred003,
            ErrorCatalogue.Xfrm001, ErrorCatalogue.Xfrm002, ErrorCatalogue.Xfrm003, ErrorCatalogue.Xfrm004,
            ErrorCatalogue.Vald001, ErrorCatalogue.Vald002, ErrorCatalogue.Vald003, ErrorCatalogue.Vald004, ErrorCatalogue.Vald005,
            ErrorCatalogue.Sys001, ErrorCatalogue.Sys002, ErrorCatalogue.Sys003, ErrorCatalogue.Sys004,
            ErrorCatalogue.Src010,
            ErrorCatalogue.Cry001, ErrorCatalogue.Cry002, ErrorCatalogue.Cry003, ErrorCatalogue.Cry004,
            ErrorCatalogue.Lic001
        };

        foreach (var code in expectedCodes)
        {
            var def = ErrorCatalogue.GetDefinition(code);
            Assert.NotNull(def);
            Assert.False(string.IsNullOrWhiteSpace(def.MessageTemplate));
            Assert.False(string.IsNullOrWhiteSpace(def.Category));
        }
    }

    [Fact]
    public void EventCodes_AllCrystalAndOperationalCodes_AreCatalogued()
    {
        var codes = new[]
        {
            EventCodes.ConvStart, EventCodes.ConvDone, EventCodes.ConvPassthrough, EventCodes.ConvGaps,
            EventCodes.ConvFail, EventCodes.ConvTimeout, EventCodes.ConvPreflight, EventCodes.ConvAiAttempt,
            EventCodes.FidRecorded,
            EventCodes.DiscPartial, EventCodes.DiscError, EventCodes.XfrmError,
            EventCodes.UpldPaused, EventCodes.UpldGateSkip, EventCodes.UpldError,
            EventCodes.ValdStart, EventCodes.ValdNoStagedFile, EventCodes.ValdNoSourceRender,
            EventCodes.ValdNoDestRender, EventCodes.ValdStagedRenderErr, EventCodes.ValdError,
            EventCodes.CutDeltaEdit, EventCodes.RetryError
        };

        foreach (var code in codes)
        {
            var def = EventCodes.GetDefinition(code);
            Assert.NotNull(def);
            Assert.Equal(code, def.Code);
            Assert.False(string.IsNullOrWhiteSpace(def.Level));
            Assert.False(string.IsNullOrWhiteSpace(def.Description));
        }
    }

    [Fact]
    public void FormatMessage_WithPlaceholders_SubstitutesValuesCorrectly()
    {
        var msg = ErrorCatalogue.FormatMessage(ErrorCatalogue.Dst003, new Dictionary<string, string>
        {
            ["serverMessage"] = "Schema element invalid"
        });

        Assert.Contains("Schema element invalid", msg);
    }
}
