using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Papst.EventStore.EntityFrameworkCore.Migrations
{
    /// <inheritdoc />
    public partial class V73_ChronologicalIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_Documents_Time_StreamId_Version",
                table: "Documents",
                columns: new[] { "Time", "StreamId", "Version" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Documents_Time_StreamId_Version",
                table: "Documents");
        }
    }
}
