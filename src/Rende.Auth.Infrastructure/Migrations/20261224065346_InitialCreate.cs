using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rende.Auth.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "USERS",
                columns: table => new
                {
                    ID = table.Column<Guid>(type: "uuid", nullable: false),
                    USER_NAME = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    NORMALIZED_USER_NAME = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    EMAIL = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    NORMALIZED_EMAIL = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    EMAIL_CONFIRMED = table.Column<bool>(type: "boolean", nullable: false),
                    PASSWORD_HASH = table.Column<string>(type: "text", nullable: true),
                    SECURITY_STAMP = table.Column<string>(type: "text", nullable: true),
                    CONCURRENCY_STAMP = table.Column<string>(type: "text", nullable: true),
                    PHONE_NUMBER = table.Column<string>(type: "text", nullable: true),
                    PHONE_NUMBER_CONFIRMED = table.Column<bool>(type: "boolean", nullable: false),
                    TWO_FACTOR_ENABLED = table.Column<bool>(type: "boolean", nullable: false),
                    LOCKOUT_END = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LOCKOUT_ENABLED = table.Column<bool>(type: "boolean", nullable: false),
                    ACCESS_FAILED_COUNT = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_USERS", x => x.ID);
                });

            migrationBuilder.CreateTable(
                name: "SESSIONS",
                columns: table => new
                {
                    ID = table.Column<Guid>(type: "uuid", nullable: false),
                    USER_ID = table.Column<Guid>(type: "uuid", nullable: false),
                    STARTED_AT = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LAST_USED_AT = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    REVOKED_AT = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SESSIONS", x => x.ID);
                    table.ForeignKey(
                        name: "FK_SESSIONS_USERS_USER_ID",
                        column: x => x.USER_ID,
                        principalTable: "USERS",
                        principalColumn: "ID",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "USER_LOGINS",
                columns: table => new
                {
                    LOGIN_PROVIDER = table.Column<string>(type: "text", nullable: false),
                    PROVIDER_KEY = table.Column<string>(type: "text", nullable: false),
                    PROVIDER_DISPLAY_NAME = table.Column<string>(type: "text", nullable: true),
                    USER_ID = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_USER_LOGINS", x => new { x.LOGIN_PROVIDER, x.PROVIDER_KEY });
                    table.ForeignKey(
                        name: "FK_USER_LOGINS_USERS_USER_ID",
                        column: x => x.USER_ID,
                        principalTable: "USERS",
                        principalColumn: "ID",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "REFRESH_TOKENS",
                columns: table => new
                {
                    ID = table.Column<Guid>(type: "uuid", nullable: false),
                    SESSION_ID = table.Column<Guid>(type: "uuid", nullable: false),
                    TOKEN_HASH = table.Column<byte[]>(type: "bytea", nullable: false),
                    EXCHANGED_AT = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_REFRESH_TOKENS", x => x.ID);
                    table.ForeignKey(
                        name: "FK_REFRESH_TOKENS_SESSIONS_SESSION_ID",
                        column: x => x.SESSION_ID,
                        principalTable: "SESSIONS",
                        principalColumn: "ID",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_REFRESH_TOKENS_SESSION_ID",
                table: "REFRESH_TOKENS",
                column: "SESSION_ID",
                unique: true,
                filter: "\"EXCHANGED_AT\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_REFRESH_TOKENS_TOKEN_HASH",
                table: "REFRESH_TOKENS",
                column: "TOKEN_HASH",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SESSIONS_USER_ID",
                table: "SESSIONS",
                column: "USER_ID");

            migrationBuilder.CreateIndex(
                name: "IX_USER_LOGINS_USER_ID",
                table: "USER_LOGINS",
                column: "USER_ID");

            migrationBuilder.CreateIndex(
                name: "IX_USERS_NORMALIZED_EMAIL",
                table: "USERS",
                column: "NORMALIZED_EMAIL",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_USERS_NORMALIZED_USER_NAME",
                table: "USERS",
                column: "NORMALIZED_USER_NAME",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "REFRESH_TOKENS");

            migrationBuilder.DropTable(
                name: "USER_LOGINS");

            migrationBuilder.DropTable(
                name: "SESSIONS");

            migrationBuilder.DropTable(
                name: "USERS");
        }
    }
}
