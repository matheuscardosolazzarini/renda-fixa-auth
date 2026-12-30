using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rende.Auth.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPasswordChangePause : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "PASSWORD_FAILED_COUNT",
                table: "SESSIONS",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PASSWORD_PAUSED_UNTIL",
                table: "SESSIONS",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PASSWORD_FAILED_COUNT",
                table: "SESSIONS");

            migrationBuilder.DropColumn(
                name: "PASSWORD_PAUSED_UNTIL",
                table: "SESSIONS");
        }
    }
}
