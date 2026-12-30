using System.Text.Json;
using Rende.Auth.Application.Common;
using Rende.Auth.Domain.Common;

namespace Rende.Auth.Application.Tests;

public class ApiResponseTests
{
    // As mesmas opções que o ASP.NET Core usa para escrever o corpo da resposta.
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    [Fact]
    public void O_json_de_sucesso_tem_os_campos_do_envelope_da_api_na_mesma_ordem()
    {
        // Arrange
        var response = ApiResponse<string>.Ok("valor");

        // Act
        var json = JsonSerializer.Serialize(response, Web);

        // Assert
        Assert.Equal("""{"statusCode":200,"success":true,"message":null,"data":"valor","fields":[]}""", json);
    }

    [Fact]
    public void O_json_de_erro_nao_leva_o_detalhe_do_log()
    {
        // Arrange
        var response = ApiResponse<string>.BadRequest("Confira os dados.", "detalhe interno", ["email"]);

        // Act
        var json = JsonSerializer.Serialize(response, Web);

        // Assert
        Assert.Equal(
            """{"statusCode":400,"success":false,"message":"Confira os dados.","data":null,"fields":["email"]}""",
            json);
        Assert.Equal("detalhe interno", response.LogDetail);
    }

    [Fact]
    public void Cada_resposta_de_sucesso_tem_o_seu_status()
    {
        // Arrange
        const string data = "valor";

        // Act
        var ok = ApiResponse<string>.Ok(data);
        var created = ApiResponse<string>.Created(data);
        var noContent = ApiResponse<string>.NoContent();

        // Assert
        Assert.Equal((200, true, data), (ok.StatusCode, ok.Success, ok.Data));
        Assert.Equal((201, true, data), (created.StatusCode, created.Success, created.Data));
        Assert.Equal((204, true, null), (noContent.StatusCode, noContent.Success, noContent.Data));
    }

    [Fact]
    public void Cada_resposta_de_erro_tem_o_seu_status_e_nao_tem_dados()
    {
        // Arrange
        const string message = "Algo deu errado.";

        // Act
        ApiResponse<string>[] responses =
        [
            ApiResponse<string>.BadRequest(message),
            ApiResponse<string>.NotFound(message),
            ApiResponse<string>.Conflict(message),
            ApiResponse<string>.Error(401, message),
            ApiResponse<string>.InternalError(message)
        ];

        // Assert
        Assert.Equal([400, 404, 409, 401, 500], responses.Select(response => response.StatusCode));
        Assert.All(responses, response =>
        {
            Assert.False(response.Success);
            Assert.Equal(message, response.Message);
            Assert.Null(response.Data);
            Assert.Empty(response.Fields);
        });
    }

    [Fact]
    public void Erro_de_dominio_vira_400_com_texto_detalhe_e_campos()
    {
        // Arrange
        var exception = new DomainException("Confira os dados.", "detalhe interno", ["password"]);

        // Act
        var response = ApiResponse<string>.BadRequest(exception);

        // Assert
        Assert.Equal(400, response.StatusCode);
        Assert.Equal("Confira os dados.", response.Message);
        Assert.Equal("detalhe interno", response.LogDetail);
        Assert.Equal(["password"], response.Fields);
    }

    [Fact]
    public void Map_troca_so_os_dados_de_uma_resposta_de_sucesso()
    {
        // Arrange
        var response = ApiResponse<string>.Created("valor");

        // Act
        var mapped = response.Map(value => value.Length);

        // Assert
        Assert.Equal(201, mapped.StatusCode);
        Assert.True(mapped.Success);
        Assert.Null(mapped.Message);
        Assert.Equal(5, mapped.Data);
        Assert.Empty(mapped.Fields);
    }

    [Fact]
    public void Map_preserva_uma_resposta_de_erro_sem_dados_e_nao_chama_a_conversao()
    {
        // Arrange
        var response = ApiResponse<string>.Conflict("Já existe.", "detalhe interno", ["email"]);
        var calls = 0;

        // Act
        var mapped = response.Map(value =>
        {
            calls++;
            return new Uri(value);
        });

        // Assert
        Assert.Equal(0, calls);
        Assert.Equal(409, mapped.StatusCode);
        Assert.False(mapped.Success);
        Assert.Equal("Já existe.", mapped.Message);
        Assert.Equal("detalhe interno", mapped.LogDetail);
        Assert.Equal(["email"], mapped.Fields);
        Assert.Null(mapped.Data);
    }

    // D-22: o tempo que falta vai no cabeçalho Retry-After, e não no corpo.

    [Fact]
    public void O_429_leva_o_tempo_que_falta_sem_mudar_o_json()
    {
        // Arrange
        var retryAfter = TimeSpan.FromMinutes(5);

        // Act
        var response = ApiResponse<string>.TooManyRequests("Espere um pouco.", retryAfter);

        // Assert
        Assert.Equal((429, false), (response.StatusCode, response.Success));
        Assert.Equal(retryAfter, response.RetryAfter);
        Assert.Equal(
            """{"statusCode":429,"success":false,"message":"Espere um pouco.","data":null,"fields":[]}""",
            JsonSerializer.Serialize(response, Web));
    }

    [Fact]
    public void Map_conserva_o_tempo_que_falta()
    {
        // Arrange
        var response = ApiResponse<string>.TooManyRequests("Espere um pouco.", TimeSpan.FromSeconds(30));

        // Act
        var mapped = response.Map(value => value.Length);

        // Assert
        Assert.Equal(TimeSpan.FromSeconds(30), mapped.RetryAfter);
    }

    [Fact]
    public void As_outras_respostas_nao_tem_tempo_de_espera()
    {
        // Arrange
        const string message = "Algo deu errado.";

        // Act
        ApiResponse<string>[] responses =
        [
            ApiResponse<string>.Ok(message),
            ApiResponse<string>.BadRequest(message),
            ApiResponse<string>.Conflict(message),
            ApiResponse<string>.Error(429, message)
        ];

        // Assert
        Assert.All(responses, response => Assert.Null(response.RetryAfter));
    }
}
