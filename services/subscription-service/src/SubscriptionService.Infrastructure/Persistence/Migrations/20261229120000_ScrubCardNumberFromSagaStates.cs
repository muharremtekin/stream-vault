using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SubscriptionService.Infrastructure.Persistence.Migrations
{
    [DbContext(typeof(SubscriptionDbContext))]
    [Migration("20261229120000_ScrubCardNumberFromSagaStates")]
    public partial class ScrubCardNumberFromSagaStates : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE saga_states
                SET state_data = (state_data::jsonb - 'CardNumber')::text
                WHERE state_data LIKE '%"CardNumber"%';
                """);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Intentionally empty: the removed card numbers must not come back.
        }
    }
}
