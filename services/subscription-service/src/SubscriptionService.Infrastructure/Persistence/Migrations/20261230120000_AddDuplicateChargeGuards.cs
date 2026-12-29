using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SubscriptionService.Infrastructure.Persistence.Migrations
{
    [DbContext(typeof(SubscriptionDbContext))]
    [Migration("20261230120000_AddDuplicateChargeGuards")]
    public partial class AddDuplicateChargeGuards : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Existing rows must satisfy the unique index before it is created.
            migrationBuilder.Sql("""
                UPDATE subscriptions
                SET status = 'Failed', updated_at = NOW()
                WHERE status = 'PendingPayment';
                """);

            // Keep the newest active subscription of each user.
            migrationBuilder.Sql("""
                UPDATE subscriptions
                SET status = 'Cancelled', cancelled_at = NOW(), auto_renew = FALSE, updated_at = NOW()
                WHERE id IN (
                    SELECT id
                    FROM (
                        SELECT id, ROW_NUMBER() OVER (PARTITION BY user_id ORDER BY created_at DESC, id DESC) AS row_num
                        FROM subscriptions
                        WHERE status = 'Active'
                    ) AS ranked
                    WHERE row_num > 1
                );
                """);

            migrationBuilder.AddColumn<string>(
                name: "idempotency_key",
                table: "saga_states",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "idx_saga_states_idempotency_key",
                table: "saga_states",
                column: "idempotency_key",
                unique: true,
                filter: "idempotency_key IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "idx_subscriptions_user_id_open",
                table: "subscriptions",
                column: "user_id",
                unique: true,
                filter: "status IN ('Active','PendingPayment')");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The closed duplicate subscriptions stay closed.
            migrationBuilder.DropIndex(
                name: "idx_subscriptions_user_id_open",
                table: "subscriptions");

            migrationBuilder.DropIndex(
                name: "idx_saga_states_idempotency_key",
                table: "saga_states");

            migrationBuilder.DropColumn(
                name: "idempotency_key",
                table: "saga_states");
        }
    }
}
