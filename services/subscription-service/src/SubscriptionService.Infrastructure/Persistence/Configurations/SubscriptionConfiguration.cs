using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SubscriptionService.Domain.Entities;

namespace SubscriptionService.Infrastructure.Persistence.Configurations;

public class SubscriptionConfiguration : IEntityTypeConfiguration<Subscription>
{
    public const string OpenSubscriptionIndex = "idx_subscriptions_user_id_open";

    public void Configure(EntityTypeBuilder<Subscription> builder)
    {
        builder.ToTable("subscriptions");

        builder.HasKey(s => s.Id)
            .HasName("pk_subscriptions");

        builder.Property(s => s.Id)
            .HasColumnName("id")
            .ValueGeneratedNever();

        builder.Property(s => s.UserId)
            .HasColumnName("user_id")
            .IsRequired();

        builder.HasIndex(s => s.UserId)
            .HasDatabaseName("idx_subscriptions_user_id");

        // One open subscription per user, also for requests that run in parallel.
        builder.HasIndex(s => s.UserId, OpenSubscriptionIndex)
            .IsUnique()
            .HasFilter("status IN ('Active','PendingPayment')");

        builder.Property(s => s.PlanId)
            .HasColumnName("plan_id")
            .IsRequired();

        builder.Property(s => s.Status)
            .HasColumnName("status")
            .HasConversion<string>()
            .HasMaxLength(50)
            .IsRequired();

        builder.HasIndex(s => s.Status)
            .HasDatabaseName("idx_subscriptions_status");

        builder.HasIndex(s => new { s.UserId, s.Status })
            .HasDatabaseName("idx_subscriptions_user_status");

        builder.HasIndex(s => new { s.Status, s.PeriodEnd })
            .HasDatabaseName("idx_subscriptions_status_period_end");

        builder.Property(s => s.PeriodStart)
            .HasColumnName("period_start")
            .IsRequired();

        builder.Property(s => s.PeriodEnd)
            .HasColumnName("period_end")
            .IsRequired();

        builder.Property(s => s.AutoRenew)
            .HasColumnName("auto_renew")
            .IsRequired();

        // A save that read the row before it was cancelled must not renew or change it.
        builder.Property(s => s.CancelledAt)
            .HasColumnName("cancelled_at")
            .IsConcurrencyToken();

        builder.Property(s => s.CreatedAt)
            .HasColumnName("created_at")
            .IsRequired();

        builder.Property(s => s.UpdatedAt)
            .HasColumnName("updated_at")
            .IsRequired();

        builder.HasMany(s => s.Payments)
            .WithOne(p => p.Subscription)
            .HasForeignKey(p => p.SubscriptionId)
            .HasConstraintName("fk_payments_subscription_id")
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(s => s.Invoices)
            .WithOne(i => i.Subscription)
            .HasForeignKey(i => i.SubscriptionId)
            .HasConstraintName("fk_invoices_subscription_id")
            .OnDelete(DeleteBehavior.Cascade);
    }
}
