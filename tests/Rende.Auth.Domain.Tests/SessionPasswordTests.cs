using Rende.Auth.Domain.Entities;
using Rende.Auth.Domain.Enums;

namespace Rende.Auth.Domain.Tests;

// Como em SessionTests, os números são escritos aqui: mudar uma constante do domínio precisa quebrar o teste.
public class SessionPasswordTests
{
    private static readonly DateTimeOffset Login = new(2026, 1, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Instant = TimeSpan.FromMicroseconds(1);
    private static readonly TimeSpan SevenDays = TimeSpan.FromDays(7);
    private static readonly TimeSpan TenSeconds = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan FiveMinutes = TimeSpan.FromMinutes(5);

    // FindRefusal

    [Fact]
    public void Token_que_vale_nao_tem_recusa_e_a_conferencia_nao_muda_a_sessao()
    {
        // Arrange
        var session = StartSession();

        // Act
        var refusal = session.FindRefusal(Hash(1), Login + SevenDays - Instant);

        // Assert
        Assert.Null(refusal);
        Assert.Null(session.RevokedAt);
        Assert.Equal(Login, session.LastUsedAt);
        Assert.Null(Assert.Single(session.Tokens).ExchangedAt);
    }

    [Fact]
    public void Sessao_no_instante_do_vencimento_e_recusada_como_encerrada()
    {
        // Arrange
        var session = StartSession();

        // Act
        var refusal = session.FindRefusal(Hash(1), Login + SevenDays);

        // Assert
        Assert.Equal(TokenExchange.SessionEnded, refusal);
        Assert.Null(session.RevokedAt);
    }

    [Fact]
    public void Sessao_revogada_e_recusada_como_encerrada()
    {
        // Arrange
        var session = StartSession();
        session.Revoke(Login);

        // Act
        var refusal = session.FindRefusal(Hash(1), Login);

        // Assert
        Assert.Equal(TokenExchange.SessionEnded, refusal);
    }

    [Fact]
    public void Token_trocado_ha_10_segundos_e_recusado_sem_revogar()
    {
        // Arrange
        var session = StartSession();
        session.Exchange(Hash(1), Hash(2), Login);

        // Act
        var refusal = session.FindRefusal(Hash(1), Login + TenSeconds);

        // Assert
        Assert.Equal(TokenExchange.JustExchanged, refusal);
        Assert.Null(session.RevokedAt);
    }

    [Fact]
    public void Token_trocado_ha_um_instante_mais_de_10_segundos_e_recusado_e_revoga_a_sessao()
    {
        // Arrange
        var session = StartSession();
        session.Exchange(Hash(1), Hash(2), Login);
        var reuse = Login + TenSeconds + Instant;

        // Act
        var refusal = session.FindRefusal(Hash(1), reuse);

        // Assert
        Assert.Equal(TokenExchange.Reused, refusal);
        Assert.Equal(reuse, session.RevokedAt);
    }

    [Fact]
    public void Conferir_um_hash_que_a_sessao_nao_carregou_lanca_excecao()
    {
        // Arrange
        var session = StartSession();

        // Act
        var act = () => { session.FindRefusal(Hash(9), Login); };

        // Assert
        Assert.Throws<InvalidOperationException>(act);
    }

    // RN-22

    [Fact]
    public void Sessao_nova_nao_tem_erro_de_senha_nem_pausa()
    {
        // Arrange
        var userId = Guid.NewGuid();

        // Act
        var session = Session.Start(userId, Hash(1), Login);

        // Assert
        Assert.Equal(0, session.PasswordFailures);
        Assert.Null(session.PasswordPausedUntil);
        Assert.False(session.IsPasswordChangePaused(Login));
    }

    [Fact]
    public void Quarto_erro_seguido_ainda_nao_pausa_a_troca()
    {
        // Arrange
        var session = SessionWithFailures(3);

        // Act
        var attempt = session.AttemptPassword(matches: false, Login);

        // Assert
        Assert.Equal(PasswordAttempt.Wrong, attempt);
        Assert.Equal(4, session.PasswordFailures);
        Assert.Null(session.PasswordPausedUntil);
        Assert.False(session.IsPasswordChangePaused(Login));
    }

    [Fact]
    public void Quinto_erro_seguido_pausa_a_troca_por_5_minutos_e_zera_a_contagem()
    {
        // Arrange
        var session = SessionWithFailures(4);
        var fifth = Login + TimeSpan.FromMinutes(1);

        // Act
        var attempt = session.AttemptPassword(matches: false, fifth);

        // Assert
        Assert.Equal(PasswordAttempt.WrongAndPaused, attempt);
        Assert.Equal(fifth + FiveMinutes, session.PasswordPausedUntil);
        Assert.Equal(0, session.PasswordFailures);
        Assert.True(session.IsPasswordChangePaused(fifth));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Um_instante_antes_do_fim_da_pausa_a_tentativa_e_recusada_sem_contar_nem_estender(bool matches)
    {
        // Arrange
        var session = SessionWithFailures(5);
        var lastInstant = Login + FiveMinutes - Instant;

        // Act
        var paused = session.IsPasswordChangePaused(lastInstant);
        var attempt = session.AttemptPassword(matches, lastInstant);

        // Assert
        Assert.True(paused);
        Assert.Equal(PasswordAttempt.Paused, attempt);
        Assert.Equal(0, session.PasswordFailures);
        Assert.Equal(Login + FiveMinutes, session.PasswordPausedUntil);
    }

    [Fact]
    public void No_instante_em_que_a_pausa_completa_5_minutos_a_troca_ja_aceita_a_senha_certa()
    {
        // Arrange
        var session = SessionWithFailures(5);
        var end = Login + FiveMinutes;

        // Act
        var paused = session.IsPasswordChangePaused(end);
        var attempt = session.AttemptPassword(matches: true, end);

        // Assert
        Assert.False(paused);
        Assert.Equal(PasswordAttempt.Accepted, attempt);
    }

    [Fact]
    public void Depois_da_pausa_a_contagem_recomeca_de_zero()
    {
        // Arrange
        var session = SessionWithFailures(5);
        var end = Login + FiveMinutes;

        // Act
        PasswordAttempt[] attempts =
            [.. Enumerable.Range(0, 5).Select(_ => session.AttemptPassword(matches: false, end))];

        // Assert
        Assert.Equal(
            [
                PasswordAttempt.Wrong, PasswordAttempt.Wrong, PasswordAttempt.Wrong, PasswordAttempt.Wrong,
                PasswordAttempt.WrongAndPaused
            ],
            attempts);
        Assert.Equal(end + FiveMinutes, session.PasswordPausedUntil);
    }

    [Fact]
    public void Um_acerto_zera_a_contagem()
    {
        // Arrange
        var session = SessionWithFailures(4);

        // Act
        var attempt = session.AttemptPassword(matches: true, Login);

        // Assert
        Assert.Equal(PasswordAttempt.Accepted, attempt);
        Assert.Equal(0, session.PasswordFailures);
        Assert.Null(session.PasswordPausedUntil);
    }

    [Fact]
    public void Renovar_a_sessao_nao_zera_a_contagem()
    {
        // Arrange
        var session = SessionWithFailures(4);

        // Act
        session.Exchange(Hash(1), Hash(2), Login);
        var attempt = session.AttemptPassword(matches: false, Login);

        // Assert
        Assert.Equal(PasswordAttempt.WrongAndPaused, attempt);
    }

    [Fact]
    public void Sessao_com_a_troca_pausada_continua_renovando_e_segue_pausada()
    {
        // Arrange
        var session = SessionWithFailures(5);

        // Act
        var result = session.Exchange(Hash(1), Hash(2), Login);

        // Assert
        Assert.Equal(TokenExchange.Exchanged, result);
        Assert.Null(session.RevokedAt);
        Assert.True(session.IsPasswordChangePaused(Login));
    }

    [Fact]
    public void O_valor_padrao_do_resultado_da_tentativa_e_uma_recusa()
    {
        // Arrange
        PasswordAttempt attempt = default;

        // Act
        var name = attempt.ToString();

        // Assert
        Assert.Equal(nameof(PasswordAttempt.Paused), name);
    }

    private static Session StartSession() => Session.Start(Guid.NewGuid(), Hash(1), Login);

    private static Session SessionWithFailures(int failures)
    {
        var session = StartSession();

        for (var failure = 0; failure < failures; failure++)
        {
            session.AttemptPassword(matches: false, Login);
        }

        return session;
    }

    private static byte[] Hash(byte fill) => [.. Enumerable.Repeat(fill, 32)];
}
