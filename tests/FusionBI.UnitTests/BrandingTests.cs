using FusionBI.Domain.Settings;
using Xunit;

namespace FusionBI.UnitTests;

public class BrandingTests
{
    private const string Png = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    [Fact]
    public void Defaults_and_presets_are_valid()
    {
        Assert.Empty(BrandingRules.Validate(new BrandingSettings()));
        foreach (var icon in BrandingRules.PresetIcons)
            Assert.Empty(BrandingRules.Validate(new BrandingSettings { Name = "營運平台", Icon = icon }));
        Assert.Equal("FusionBI", BrandingRules.Normalize("   "));
        Assert.Equal("台灣 營運 平台", BrandingRules.Normalize("  台灣  營運\t平台 "));
    }

    [Fact]
    public void Invalid_branding_is_rejected()
    {
        Assert.NotEmpty(BrandingRules.Validate(new BrandingSettings { Name = new string('名', 41) }));
        Assert.NotEmpty(BrandingRules.Validate(new BrandingSettings { Icon = "rocket" }));
        Assert.NotEmpty(BrandingRules.Validate(new BrandingSettings { Icon = "custom" }));
        Assert.NotEmpty(BrandingRules.Validate(new BrandingSettings { Icon = "custom", CustomLogo = "data:text/html;base64,PHNjcmlwdD4=" }));
        Assert.NotEmpty(BrandingRules.Validate(new BrandingSettings { Icon = "custom", CustomLogo = "https://evil.example/logo.png" }));
        Assert.NotEmpty(BrandingRules.Validate(new BrandingSettings { Icon = "custom", CustomLogo = "data:image/png;base64," + new string('A', BrandingRules.MaxLogoLength) }));
    }

    [Fact]
    public void Uploaded_logo_is_decoded()
    {
        Assert.Empty(BrandingRules.Validate(new BrandingSettings { Icon = "custom", CustomLogo = Png }));
        var logo = BrandingRules.Decode(Png);
        Assert.NotNull(logo);
        Assert.Equal("image/png", logo!.Value.ContentType);
        Assert.Equal(0x89, logo.Value.Bytes[0]);
        Assert.Null(BrandingRules.Decode("data:image/png;base64,***"));
        Assert.Null(BrandingRules.Decode(null));
    }

    [Fact]
    public void Snapshot_watermark_text_is_validated()
    {
        Assert.Null(new SnapshotSettings().Watermark);
        Assert.Equal(SnapshotSettings.DefaultWatermark, new SnapshotSettings().EffectiveWatermark());
        Assert.Contains("{site}", SnapshotSettings.DefaultWatermark);
        Assert.Empty(SnapshotSettings.Validate(new SnapshotSettings { Watermark = "" }));
        Assert.Empty(SnapshotSettings.Validate(new SnapshotSettings { Watermark = "機密 · {report} · {user} · {time}", WatermarkSize = 24 }));
        Assert.NotEmpty(SnapshotSettings.Validate(new SnapshotSettings { Watermark = new string('密', 81) }));
        Assert.NotEmpty(SnapshotSettings.Validate(new SnapshotSettings { Watermark = "第一行\n第二行" }));
        Assert.NotEmpty(SnapshotSettings.Validate(new SnapshotSettings { WatermarkSize = 9 }));
        Assert.NotEmpty(SnapshotSettings.Validate(new SnapshotSettings { WatermarkSize = 41 }));
    }
}
