using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using SubscriptionService.Infrastructure.Persistence;
using Xunit;

namespace SubscriptionService.UnitTests.Integration;

// Neither test opens a connection: both only build the model and the migration script.
public class MigrationTests
{
    [Fact]
    public void Snapshot_ComparedToModel_HasNoDifferences()
    {
        using var context = CreateContext();
        var snapshot = context.GetService<IMigrationsAssembly>().ModelSnapshot!.Model;
        var snapshotModel = context.GetService<IModelRuntimeInitializer>()
            .Initialize(((IMutableModel)snapshot).FinalizeModel(), designTime: true, validationLogger: null);

        var differences = context.GetService<IMigrationsModelDiffer>().GetDifferences(
            snapshotModel.GetRelationalModel(),
            context.GetService<IDesignTimeModel>().Model.GetRelationalModel());

        differences.Should().BeEmpty();
    }

    [Fact]
    public void Script_OpenSubscriptionIndex_IsCreatedAfterDuplicatesAreClosed()
    {
        using var context = CreateContext();

        var script = context.GetService<IMigrator>().GenerateScript();

        var pendingCleanup = script.IndexOf("WHERE status = 'PendingPayment'", StringComparison.Ordinal);
        var activeCleanup = script.IndexOf("PARTITION BY user_id", StringComparison.Ordinal);
        var index = script.IndexOf("CREATE UNIQUE INDEX idx_subscriptions_user_id_open", StringComparison.Ordinal);
        pendingCleanup.Should().BePositive();
        activeCleanup.Should().BePositive();
        index.Should().BeGreaterThan(pendingCleanup).And.BeGreaterThan(activeCleanup);
    }

    [Fact]
    public void Script_CancelledSubscriptions_AreRestoredOnePerUserWithoutAnOpenRow()
    {
        using var context = CreateContext();

        var script = context.GetService<IMigrator>()
            .GenerateScript(fromMigration: "20261230120000_AddDuplicateChargeGuards")
            .ReplaceLineEndings(" ");

        script.Should().Contain("SET status = 'Active', auto_renew = FALSE");
        script.Should().Contain("status = 'Cancelled' AND cancelled_at IS NOT NULL AND period_end > NOW()");
        script.Should().Contain("NOT EXISTS");
        script.Should().Contain("other.status IN ('Active','PendingPayment')");
        script.Should().Contain("PARTITION BY user_id ORDER BY created_at DESC");
        script.Should().Contain("row_num = 1");
    }

    private static SubscriptionDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<SubscriptionDbContext>()
            .UseNpgsql("Host=localhost;Database=unused")
            .Options;

        return new SubscriptionDbContext(options);
    }
}
