using System.Reflection;
using Rende.Auth.Domain.Common;
using Rende.Auth.Domain.Entities;
using Rende.Auth.Domain.Enums;

namespace Rende.Auth.Domain.Tests;

// Os prazos aparecem aqui como números, e não pelas constantes do domínio: mudar uma constante precisa quebrar o teste.
public class SessionTests
{
    private static readonly DateTimeOffset Login = new(2026, 1, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Instant = TimeSpan.FromMicroseconds(1);
    private static readonly TimeSpan SevenDays = TimeSpan.FromDays(7);
    private static readonly TimeSpan ThirtyDays = TimeSpan.FromDays(30);
    private static readonly TimeSpan TenSeconds = TimeSpan.FromSeconds(10);

    [Fact]
    public void Sessao_nova_pertence_a_conta_e_tem_um_token_ainda_nao_trocado()
    {
        // Arrange
        var userId = Guid.NewGuid();

        // Act
        var session = Session.Start(userId, Hash(1), Login);

        // Assert
        Assert.NotEqual(Guid.Empty, session.Id);
        Assert.Equal(userId, session.UserId);
        Assert.Equal(Login, session.StartedAt);
        Assert.Equal(Login, session.LastUsedAt);
        Assert.Null(session.RevokedAt);

        var token = Assert.Single(session.Tokens);
        Assert.NotEqual(Guid.Empty, token.Id);
        Assert.Equal(session.Id, token.SessionId);
        Assert.Equal(Hash(1), token.TokenHash);
        Assert.Null(token.ExchangedAt);
    }

    [Fact]
    public void Sessao_nova_vence_7_dias_depois_do_login()
    {
        // Arrange
        var userId = Guid.NewGuid();

        // Act
        var session = Session.Start(userId, Hash(1), Login);

        // Assert
        Assert.Equal(Login + SevenDays, session.ExpiresAt);
    }

    [Fact]
    public void Sessao_sem_conta_e_recusada()
    {
        // Arrange
        var userId = Guid.Empty;

        // Act
        var act = () => Session.Start(userId, Hash(1), Login);

        // Assert
        Assert.Throws<DomainException>(act);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(31)]
    [InlineData(33)]
    public void Sessao_com_hash_que_nao_tem_32_bytes_e_recusada(int length)
    {
        // Arrange
        var tokenHash = new byte[length];

        // Act
        var act = () => Session.Start(Guid.NewGuid(), tokenHash, Login);

        // Assert
        Assert.Throws<DomainException>(act);
    }

    [Fact]
    public void Um_instante_antes_de_7_dias_sem_uso_a_sessao_ainda_vale()
    {
        // Arrange
        var session = StartSession();

        // Act
        var result = session.Exchange(Hash(1), Hash(2), Login + SevenDays - Instant);

        // Assert
        Assert.Equal(TokenExchange.Exchanged, result);
    }

    [Fact]
    public void No_instante_em_que_completa_7_dias_sem_uso_a_sessao_ja_nao_vale()
    {
        // Arrange
        var session = StartSession();

        // Act
        var result = session.Exchange(Hash(1), Hash(2), Login + SevenDays);

        // Assert
        Assert.Equal(TokenExchange.SessionEnded, result);
        Assert.Null(Assert.Single(session.Tokens).ExchangedAt);
        Assert.Equal(Login, session.LastUsedAt);
    }

    [Fact]
    public void Um_instante_antes_de_30_dias_do_login_a_sessao_ainda_vale()
    {
        // Arrange
        var session = SessionUsedUntilDay24();

        // Act
        var result = session.Exchange(Hash(5), Hash(6), Login + ThirtyDays - Instant);

        // Assert
        Assert.Equal(TokenExchange.Exchanged, result);
    }

    [Fact]
    public void No_instante_em_que_completa_30_dias_do_login_a_sessao_ja_nao_vale_mesmo_em_uso()
    {
        // Arrange
        var session = SessionUsedUntilDay24();

        // Act
        var result = session.Exchange(Hash(5), Hash(6), Login + ThirtyDays);

        // Assert
        Assert.Equal(TokenExchange.SessionEnded, result);
    }

    [Fact]
    public void A_troca_empurra_o_prazo_de_7_dias()
    {
        // Arrange
        var session = StartSession();
        var use = Login + TimeSpan.FromDays(3);

        // Act
        session.Exchange(Hash(1), Hash(2), use);

        // Assert
        Assert.Equal(use, session.LastUsedAt);
        Assert.Equal(use + SevenDays, session.ExpiresAt);
    }

    [Fact]
    public void A_troca_nao_empurra_o_teto_de_30_dias()
    {
        // Arrange
        var session = SessionUsedUntilDay24();

        // Act
        session.Exchange(Hash(5), Hash(6), Login + TimeSpan.FromDays(29));

        // Assert
        Assert.Equal(Login, session.StartedAt);
        Assert.Equal(Login + ThirtyDays, session.ExpiresAt);
    }

    [Fact]
    public void A_troca_marca_o_token_apresentado_e_cria_o_novo()
    {
        // Arrange
        var session = StartSession();
        var use = Login + TimeSpan.FromMinutes(15);

        // Act
        var result = session.Exchange(Hash(1), Hash(2), use);

        // Assert
        Assert.Equal(TokenExchange.Exchanged, result);
        Assert.Equal(2, session.Tokens.Count);
        Assert.Equal(use, TokenWith(session, Hash(1)).ExchangedAt);

        var next = TokenWith(session, Hash(2));
        Assert.Null(next.ExchangedAt);
        Assert.Equal(session.Id, next.SessionId);
        Assert.NotEqual(TokenWith(session, Hash(1)).Id, next.Id);
    }

    [Fact]
    public void O_token_novo_pode_ser_trocado_em_seguida()
    {
        // Arrange
        var session = StartSession();
        session.Exchange(Hash(1), Hash(2), Login);

        // Act
        var result = session.Exchange(Hash(2), Hash(3), Login);

        // Assert
        Assert.Equal(TokenExchange.Exchanged, result);
    }

    [Fact]
    public void Novo_hash_invalido_e_recusado_sem_mudar_a_sessao()
    {
        // Arrange
        var session = StartSession();

        // Act
        var act = () => { session.Exchange(Hash(1), new byte[31], Login + TimeSpan.FromDays(1)); };

        // Assert
        Assert.Throws<DomainException>(act);
        Assert.Null(Assert.Single(session.Tokens).ExchangedAt);
        Assert.Equal(Login, session.LastUsedAt);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(10_000_000L)]
    public void Token_trocado_ha_ate_10_segundos_responde_que_acabou_de_ser_trocado(long microsecondsLater)
    {
        // Arrange
        var session = StartSession();
        var exchange = Login + TimeSpan.FromDays(1);
        session.Exchange(Hash(1), Hash(2), exchange);

        // Act
        var result = session.Exchange(Hash(1), Hash(3), exchange + TimeSpan.FromMicroseconds(microsecondsLater));

        // Assert
        Assert.Equal(TokenExchange.JustExchanged, result);
        Assert.Null(session.RevokedAt);
        Assert.Equal(2, session.Tokens.Count);
        Assert.Equal(exchange, session.LastUsedAt);
        Assert.Equal(exchange, TokenWith(session, Hash(1)).ExchangedAt);
        Assert.Null(TokenWith(session, Hash(2)).ExchangedAt);
    }

    [Fact]
    public void Token_trocado_ha_um_instante_mais_de_10_segundos_revoga_a_sessao()
    {
        // Arrange
        var session = StartSession();
        var exchange = Login + TimeSpan.FromDays(1);
        var reuse = exchange + TenSeconds + Instant;
        session.Exchange(Hash(1), Hash(2), exchange);

        // Act
        var result = session.Exchange(Hash(1), Hash(3), reuse);

        // Assert
        Assert.Equal(TokenExchange.Reused, result);
        Assert.Equal(reuse, session.RevokedAt);
        Assert.Equal(2, session.Tokens.Count);
        Assert.Equal(exchange, session.LastUsedAt);
    }

    [Fact]
    public void Depois_do_reuso_o_token_mais_novo_deixa_de_valer()
    {
        // Arrange
        var session = StartSession();
        session.Exchange(Hash(1), Hash(2), Login);
        session.Exchange(Hash(1), Hash(3), Login + TimeSpan.FromMinutes(1));

        // Act
        var result = session.Exchange(Hash(2), Hash(4), Login + TimeSpan.FromMinutes(1));

        // Assert
        Assert.Equal(TokenExchange.SessionEnded, result);
    }

    [Fact]
    public void Relogio_atrasado_conta_como_troca_ha_pouco()
    {
        // Arrange
        var session = StartSession();
        var exchange = Login + TimeSpan.FromDays(1);
        session.Exchange(Hash(1), Hash(2), exchange);

        // Act
        var result = session.Exchange(Hash(1), Hash(3), exchange - TimeSpan.FromHours(1));

        // Assert
        Assert.Equal(TokenExchange.JustExchanged, result);
        Assert.Null(session.RevokedAt);
    }

    [Fact]
    public void Sessao_revogada_responde_encerrada_mesmo_dentro_dos_10_segundos()
    {
        // Arrange
        var session = StartSession();
        session.Exchange(Hash(1), Hash(2), Login);
        session.Revoke(Login);

        // Act
        var result = session.Exchange(Hash(1), Hash(3), Login + TimeSpan.FromSeconds(1));

        // Assert
        Assert.Equal(TokenExchange.SessionEnded, result);
    }

    [Fact]
    public void Sessao_vencida_responde_encerrada_mesmo_dentro_dos_10_segundos()
    {
        // Arrange
        var session = SessionUsedUntilDay24();
        session.Exchange(Hash(5), Hash(6), Login + ThirtyDays - TimeSpan.FromSeconds(5));

        // Act
        var result = session.Exchange(Hash(5), Hash(7), Login + ThirtyDays);

        // Assert
        Assert.Equal(TokenExchange.SessionEnded, result);
    }

    [Fact]
    public void Sessao_vencida_nao_e_revogada_por_token_ja_trocado()
    {
        // Arrange
        var session = StartSession();
        session.Exchange(Hash(1), Hash(2), Login);

        // Act
        var result = session.Exchange(Hash(1), Hash(3), Login + SevenDays);

        // Assert
        Assert.Equal(TokenExchange.SessionEnded, result);
        Assert.Null(session.RevokedAt);
    }

    // O repositório carrega só o token apresentado, e a resposta não pode depender dos outros.
    [Theory]
    [InlineData(1, 0, TokenExchange.JustExchanged)]
    [InlineData(1, 11, TokenExchange.Reused)]
    [InlineData(2, 11, TokenExchange.Exchanged)]
    public void So_com_o_token_apresentado_carregado_a_resposta_e_a_mesma(
        byte presented, int secondsLater, TokenExchange expected)
    {
        // Arrange
        var session = StartSession();
        session.Exchange(Hash(1), Hash(2), Login);
        KeepOnlyToken(session, Hash(presented));

        // Act
        var result = session.Exchange(Hash(presented), Hash(3), Login + TimeSpan.FromSeconds(secondsLater));

        // Assert
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Hash_que_a_sessao_nao_carregou_lanca_excecao_sem_repetir_o_hash(bool revoked)
    {
        // Arrange
        var session = StartSession();
        var unknown = Hash(0xAB);

        if (revoked)
        {
            session.Revoke(Login);
        }

        // Act
        var act = () => { session.Exchange(unknown, Hash(2), Login); };

        // Assert
        var exception = Assert.Throws<InvalidOperationException>(act);
        Assert.DoesNotContain(Convert.ToHexString(unknown), exception.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Convert.ToBase64String(unknown), exception.ToString(), StringComparison.Ordinal);
        Assert.Single(session.Tokens);
    }

    [Fact]
    public void Revogar_encerra_a_sessao()
    {
        // Arrange
        var session = StartSession();
        var logout = Login + TimeSpan.FromDays(1);

        // Act
        session.Revoke(logout);

        // Assert
        Assert.Equal(logout, session.RevokedAt);
        Assert.Equal(TokenExchange.SessionEnded, session.Exchange(Hash(1), Hash(2), logout));
    }

    [Fact]
    public void Revogar_de_novo_nao_muda_a_data_da_primeira_revogacao()
    {
        // Arrange
        var session = StartSession();
        var first = Login + TimeSpan.FromDays(1);
        session.Revoke(first);

        // Act
        session.Revoke(first + TimeSpan.FromDays(1));

        // Assert
        Assert.Equal(first, session.RevokedAt);
    }

    [Fact]
    public void O_valor_padrao_do_resultado_da_troca_e_uma_recusa()
    {
        // Arrange
        TokenExchange result = default;

        // Act
        var name = result.ToString();

        // Assert
        Assert.Equal(nameof(TokenExchange.SessionEnded), name);
    }

    private static Session StartSession() => Session.Start(Guid.NewGuid(), Hash(1), Login);

    // Um uso a cada 6 dias, para o prazo de 7 dias nunca vencer antes do teto. O token válido é o 5.
    private static Session SessionUsedUntilDay24()
    {
        var session = StartSession();

        for (byte use = 1; use <= 4; use++)
        {
            var result = session.Exchange(Hash(use), Hash((byte)(use + 1)), Login + TimeSpan.FromDays(6 * use));
            Assert.Equal(TokenExchange.Exchanged, result);
        }

        return session;
    }

    private static byte[] Hash(byte fill) => [.. Enumerable.Repeat(fill, 32)];

    private static RefreshToken TokenWith(Session session, byte[] hash) =>
        Assert.Single(session.Tokens, token => token.TokenHash.SequenceEqual(hash));

    // Imita a carga parcial do repositório, mexendo no mesmo campo de apoio que o EF Core preenche.
    private static void KeepOnlyToken(Session session, byte[] hash)
    {
        var field = typeof(Session).GetField("_tokens", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var tokens = (List<RefreshToken>)field.GetValue(session)!;
        tokens.RemoveAll(token => !token.TokenHash.SequenceEqual(hash));
    }
}
