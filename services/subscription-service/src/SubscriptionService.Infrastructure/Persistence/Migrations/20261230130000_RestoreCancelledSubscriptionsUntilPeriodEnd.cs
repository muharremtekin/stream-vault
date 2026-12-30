using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SubscriptionService.Infrastructure.Persistence.Migrations
{
    [DbContext(typeof(SubscriptionDbContext))]
    [Migration("20261230130000_RestoreCancelledSubscriptionsUntilPeriodEnd")]
    public partial class RestoreCancelledSubscriptionsUntilPeriodEnd : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // A cancelled subscription now stays active until the period ends. Only one open row
            // per user is allowed, so users who already have one are skipped.
            migrationBuilder.Sql("""
                UPDATE subscriptions
                SET status = 'Active', auto_renew = FALSE, updated_at = NOW()
                WHERE id IN (
                    SELECT id
                    FROM (
                        SELECT id, ROW_NUMBER() OVER (PARTITION BY user_id ORDER BY created_at DESC, id DESC) AS row_num
                        FROM subscriptions AS cancelled
                        WHERE status = 'Cancelled' AND cancelled_at IS NOT NULL AND period_end > NOW()
                            AND NOT EXISTS (
                                SELECT 1
                                FROM subscriptions AS other
                                WHERE other.user_id = cancelled.user_id AND other.status IN ('Active','PendingPayment')
                            )
                    ) AS ranked
                    WHERE row_num = 1
                );
                """);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Intentionally empty: restored rows cannot be told apart from ones cancelled afterwards.
        }
    }
}
