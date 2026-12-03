using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Superslice.Tests;

/// <summary>Runs only when SUPERSLICE_API_KEY and SUPERSLICE_BASE_URL are set; otherwise each test returns at once.</summary>
[Trait("Category", "Live")]
public class LiveSmokeTests
{
    private static SupersliceClient? Live()
    {
        var key = Environment.GetEnvironmentVariable("SUPERSLICE_API_KEY");
        var url = Environment.GetEnvironmentVariable("SUPERSLICE_BASE_URL");
        if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(url)) return null;
        return new SupersliceClient(key, new SupersliceClientOptions { BaseUrl = url });
    }

    [Fact]
    public async Task Catalogue_slices_and_create()
    {
        var c = Live();
        if (c == null) return;

        var engines = await c.Engines.ListAsync();
        Assert.NotEmpty(engines);
        // Orgs may allow only some releases: prefer the org's default for bambu-studio.
        var defaultRelease = (await c.Slicers.ListAsync()).FirstOrDefault(x => x.Name == Slicers.BambuStudio)?.DefaultEngineRelease;
        var engine = engines.First(e => e.Slicer == Slicers.BambuStudio && e.Status == "active" && (defaultRelease == null || e.Id == defaultRelease));

        var printers = await c.Engines.PrintersAsync(engine.Id);
        Assert.NotEmpty(printers);
        var printer = printers.First(p => p.DefaultProcess != null && p.DefaultFilament != null && p.Unsupported == null);

        var page = await c.Slices.ListAsync(new SliceListParams { Limit = 5 });
        Assert.NotNull(page.Data);

        await Assert.ThrowsAsync<NotFoundException>(() => c.Slices.GetAsync("job_does_not_exist"));

        var created = await c.Slices.CreateAsync(new SliceCreateParams
        {
            Slicer = Slicers.BambuStudio,
            EngineRelease = engine.Id,
            Printer = printer.Name,
            Process = printer.DefaultProcess!,
            Filament = printer.DefaultFilament!,
            PlateType = printer.PlateTypes?.FirstOrDefault(),
            File = SupersliceFile.FromPath(Path.Combine(AppContext.BaseDirectory, "cube.stl")),
        }, idempotencyKey: "dotnet-smoke-" + Guid.NewGuid());
        Assert.StartsWith("job_", created.Id);

        var got = await c.Slices.GetAsync(created.Id);
        Assert.Equal(created.Id, got.Id);
        Assert.Equal("cube.stl", got.Model.Filename);
    }
}
