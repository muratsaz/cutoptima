using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CutOptima.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPhase4WorkflowAndStockMovements : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "SourceCuttingJobId",
                table: "StockItems",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SourceStockItemId",
                table: "StockItems",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ApprovedAtUtc",
                table: "CuttingJobs",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ApprovedByUserId",
                table: "CuttingJobs",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ExecutedAtUtc",
                table: "CuttingJobs",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ExecutedByUserId",
                table: "CuttingJobs",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ProductionStatus",
                table: "CuttingJobs",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "StockMovements",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CuttingJobId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StockItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MovementType = table.Column<int>(type: "int", nullable: false),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    SourceStockItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    PerformedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Notes = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    OccurredAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StockMovements", x => x.Id);
                    table.ForeignKey(
                        name: "FK_StockMovements_CuttingJobs_CuttingJobId",
                        column: x => x.CuttingJobId,
                        principalTable: "CuttingJobs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_StockMovements_StockItems_SourceStockItemId",
                        column: x => x.SourceStockItemId,
                        principalTable: "StockItems",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_StockMovements_StockItems_StockItemId",
                        column: x => x.StockItemId,
                        principalTable: "StockItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StockMovements_Users_PerformedByUserId",
                        column: x => x.PerformedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "StockReservations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CuttingJobId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StockItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    ReservedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ConsumedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StockReservations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_StockReservations_CuttingJobs_CuttingJobId",
                        column: x => x.CuttingJobId,
                        principalTable: "CuttingJobs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_StockReservations_StockItems_StockItemId",
                        column: x => x.StockItemId,
                        principalTable: "StockItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_StockItems_SourceCuttingJobId",
                table: "StockItems",
                column: "SourceCuttingJobId");

            migrationBuilder.CreateIndex(
                name: "IX_StockItems_SourceStockItemId",
                table: "StockItems",
                column: "SourceStockItemId");

            migrationBuilder.CreateIndex(
                name: "IX_CuttingJobs_ApprovedByUserId",
                table: "CuttingJobs",
                column: "ApprovedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_CuttingJobs_ExecutedByUserId",
                table: "CuttingJobs",
                column: "ExecutedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_StockMovements_CuttingJobId",
                table: "StockMovements",
                column: "CuttingJobId");

            migrationBuilder.CreateIndex(
                name: "IX_StockMovements_PerformedByUserId",
                table: "StockMovements",
                column: "PerformedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_StockMovements_SourceStockItemId",
                table: "StockMovements",
                column: "SourceStockItemId");

            migrationBuilder.CreateIndex(
                name: "IX_StockMovements_StockItemId",
                table: "StockMovements",
                column: "StockItemId");

            migrationBuilder.CreateIndex(
                name: "IX_StockReservations_CuttingJobId_StockItemId",
                table: "StockReservations",
                columns: new[] { "CuttingJobId", "StockItemId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StockReservations_StockItemId",
                table: "StockReservations",
                column: "StockItemId");

            migrationBuilder.AddForeignKey(
                name: "FK_CuttingJobs_Users_ApprovedByUserId",
                table: "CuttingJobs",
                column: "ApprovedByUserId",
                principalTable: "Users",
                principalColumn: "Id");

            migrationBuilder.AddForeignKey(
                name: "FK_CuttingJobs_Users_ExecutedByUserId",
                table: "CuttingJobs",
                column: "ExecutedByUserId",
                principalTable: "Users",
                principalColumn: "Id");

            migrationBuilder.AddForeignKey(
                name: "FK_StockItems_CuttingJobs_SourceCuttingJobId",
                table: "StockItems",
                column: "SourceCuttingJobId",
                principalTable: "CuttingJobs",
                principalColumn: "Id");

            migrationBuilder.AddForeignKey(
                name: "FK_StockItems_StockItems_SourceStockItemId",
                table: "StockItems",
                column: "SourceStockItemId",
                principalTable: "StockItems",
                principalColumn: "Id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_CuttingJobs_Users_ApprovedByUserId",
                table: "CuttingJobs");

            migrationBuilder.DropForeignKey(
                name: "FK_CuttingJobs_Users_ExecutedByUserId",
                table: "CuttingJobs");

            migrationBuilder.DropForeignKey(
                name: "FK_StockItems_CuttingJobs_SourceCuttingJobId",
                table: "StockItems");

            migrationBuilder.DropForeignKey(
                name: "FK_StockItems_StockItems_SourceStockItemId",
                table: "StockItems");

            migrationBuilder.DropTable(
                name: "StockMovements");

            migrationBuilder.DropTable(
                name: "StockReservations");

            migrationBuilder.DropIndex(
                name: "IX_StockItems_SourceCuttingJobId",
                table: "StockItems");

            migrationBuilder.DropIndex(
                name: "IX_StockItems_SourceStockItemId",
                table: "StockItems");

            migrationBuilder.DropIndex(
                name: "IX_CuttingJobs_ApprovedByUserId",
                table: "CuttingJobs");

            migrationBuilder.DropIndex(
                name: "IX_CuttingJobs_ExecutedByUserId",
                table: "CuttingJobs");

            migrationBuilder.DropColumn(
                name: "SourceCuttingJobId",
                table: "StockItems");

            migrationBuilder.DropColumn(
                name: "SourceStockItemId",
                table: "StockItems");

            migrationBuilder.DropColumn(
                name: "ApprovedAtUtc",
                table: "CuttingJobs");

            migrationBuilder.DropColumn(
                name: "ApprovedByUserId",
                table: "CuttingJobs");

            migrationBuilder.DropColumn(
                name: "ExecutedAtUtc",
                table: "CuttingJobs");

            migrationBuilder.DropColumn(
                name: "ExecutedByUserId",
                table: "CuttingJobs");

            migrationBuilder.DropColumn(
                name: "ProductionStatus",
                table: "CuttingJobs");
        }
    }
}
