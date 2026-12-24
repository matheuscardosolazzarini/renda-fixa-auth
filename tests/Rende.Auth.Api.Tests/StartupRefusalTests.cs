namespace Rende.Auth.Api.Tests;

// RN-18, RN-17 e RN-16: cada linha da tabela de configuração, em cada forma de estar errada.
public sealed class StartupRefusalTests(StartupRefusals refusals) : IClassFixture<StartupRefusals>
{
    [Theory]
    [MemberData(nameof(StartupRefusals.Names), MemberType = typeof(StartupRefusals))]
    public async Task Configuracao_invalida_sai_com_codigo_1_sem_repetir_o_valor_e_sem_gerar_nada(string name)
    {
        // Arrange
        var expected = StartupRefusals.MessageOf(name);

        // Act
        var result = await refusals.ResultOf(name);

        // Assert: a saída de erro é só a mensagem, sem pilha e sem nome de tipo.
        Assert.True(result.ExitCode == 1, $"Código de saída: {result.ExitCode?.ToString() ?? "o serviço escutou"}.");
        Assert.Equal(expected, result.Error.TrimEnd());
        Assert.DoesNotContain("zq9", result.Output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("zq9", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Unhandled exception", result.Output);
        Assert.DoesNotContain("   at ", result.Output);
        // Nenhuma chave gerada, e a que existia continua igual.
        Assert.Equal(result.FilesBefore, result.FilesAfter);
    }
}
