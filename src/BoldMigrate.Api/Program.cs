using BoldMigrate.Api.Hosting;

// Web / container entry point. The host itself is composed in BoldMigrateServer so that the
// Windows desktop shell (src/BoldMigrate.Desktop) builds the identical service graph, middleware
// order and SQLite schema guards — see ADR-009. Behaviour here is unchanged: the same
// configuration sources, the same data directory resolution, and the same non-loopback bind guard.
var app = await BoldMigrateServer.BuildAsync(new BoldMigrateStartOptions
{
    Args = args
});

app.Run();

public partial class Program { }
