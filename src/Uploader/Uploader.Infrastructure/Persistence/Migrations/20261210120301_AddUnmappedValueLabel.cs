using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Uploader.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Moves the biobank's label out of the unmapped list's key and into a column of its own, a hint
    /// beside the key. The rows already listed are keyed on the label too, so the list is emptied
    /// rather than mix the two keys; the next clean run refills it, and <c>FirstSeenAt</c> starts over.
    /// Going back empties it for the same reason.
    /// </summary>
    public partial class AddUnmappedValueLabel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM unmapped_value;");

            migrationBuilder.AddColumn<string>(
                name: "Label",
                table: "unmapped_value",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM unmapped_value;");

            migrationBuilder.DropColumn(
                name: "Label",
                table: "unmapped_value");
        }
    }
}
