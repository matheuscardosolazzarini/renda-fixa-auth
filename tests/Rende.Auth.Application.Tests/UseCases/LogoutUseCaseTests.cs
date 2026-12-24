using Microsoft.Extensions.Logging;
using Rende.Auth.Application.Common;

namespace Rende.Auth.Application.Tests.UseCases;

// RN-11
public sealed class LogoutUseCaseTests : UseCaseTestBase
{
    private readonly Guid _userId = Guid.NewGuid();

    [Fact]
    public async Task Saida_revoga_a_sessao_do_cookie_e_responde_204()
    {
        // Arrange
        var (session, token) = SeedSession(_userId);
        var (other, _) = SeedSession(_userId);
        Clock.Now = Start + TimeSpan.FromHours(1);

        // Act
        var response = await Logout().ExecuteAsync(token);

        // Assert
        AssertNoContent(response);
        Assert.Equal(Clock.Now, session.RevokedAt);
        Assert.Null(other.RevokedAt);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("token-que-ninguem-tem")]
    [InlineData("%%%;=\"\0 é 🙂")]
    [InlineData("\uD800")]
    public async Task Sem_cookie_ou_com_token_desconhecido_responde_204(string? cookie)
    {
        // Arrange
        var (session, _) = SeedSession(_userId);

        // Act
        var response = await Logout().ExecuteAsync(cookie);

        // Assert
        AssertNoContent(response);
        Assert.Null(session.RevokedAt);
        Assert.Empty(Logs);
    }

    [Fact]
    public async Task Saida_repetida_responde_204_e_nao_muda_a_revogacao()
    {
        // Arrange
        var (session, token) = SeedSession(_userId);
        await Logout().ExecuteAsync(token);
        Clock.Now = Start + TimeSpan.FromHours(1);

        // Act
        var response = await Logout().ExecuteAsync(token);

        // Assert
        AssertNoContent(response);
        Assert.Equal(Start, session.RevokedAt);
    }

    [Fact]
    public async Task Token_ja_trocado_tambem_encerra_a_sessao()
    {
        // Arrange
        var (session, token) = SeedSession(_userId);
        ExchangeNow(session, token);

        // Act
        var response = await Logout().ExecuteAsync(token);

        // Assert
        AssertNoContent(response);
        Assert.NotNull(session.RevokedAt);
    }

    // RN-20

    [Fact]
    public async Task Saida_vai_para_o_log_com_o_id_e_sem_o_token()
    {
        // Arrange
        var (_, token) = SeedSession(_userId);

        // Act
        await Logout().ExecuteAsync(token);

        // Assert
        var entry = Assert.Single(Logs);
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Contains("Saída", entry.Message);
        Assert.Contains(_userId.ToString(), entry.Message);
        AssertDoesNotContain(entry.Text, token);
    }

    private static void AssertNoContent(ApiResponse<object> response)
    {
        Assert.Equal(204, response.StatusCode);
        Assert.True(response.Success);
        Assert.Null(response.Message);
        Assert.Null(response.Data);
        Assert.Empty(response.Fields);
    }
}
