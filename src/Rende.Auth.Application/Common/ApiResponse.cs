using System.Text.Json.Serialization;
using Rende.Auth.Domain.Common;

namespace Rende.Auth.Application.Common;

// Base sem os campos do envelope, para não mudar a ordem deles no JSON: existe só para o filtro da
// Api ler o detalhe de qualquer ApiResponse<T>.
public abstract class ApiResponse
{
    protected ApiResponse(string? logDetail, TimeSpan? retryAfter)
    {
        LogDetail = logDetail;
        RetryAfter = retryAfter;
    }

    [JsonIgnore]
    public string? LogDetail { get; }

    // Vai no cabeçalho Retry-After, e não no corpo.
    [JsonIgnore]
    public TimeSpan? RetryAfter { get; }
}

public class ApiResponse<T> : ApiResponse
{
    public int StatusCode { get; }
    public bool Success { get; }
    public string? Message { get; }
    public T? Data { get; }
    public IReadOnlyList<string> Fields { get; }

    private ApiResponse(
        int statusCode, bool success, string? message, T? data,
        string? logDetail = null, IReadOnlyList<string>? fields = null, TimeSpan? retryAfter = null)
        : base(logDetail, retryAfter)
    {
        StatusCode = statusCode;
        Success = success;
        Message = message;
        Data = data;
        Fields = fields ?? [];
    }

    // Nomeada Ok, e não Success, porque o envelope já tem a propriedade Success.
    public static ApiResponse<T> Ok(T data) => new(200, true, null, data);

    public static ApiResponse<T> Created(T data) => new(201, true, null, data);

    public static ApiResponse<T> NoContent() => new(204, true, null, default);

    public static ApiResponse<T> BadRequest(
        string message, string? logDetail = null, IReadOnlyList<string>? fields = null) =>
        Error(400, message, logDetail, fields);

    public static ApiResponse<T> BadRequest(DomainException exception) =>
        BadRequest(exception.Message, exception.Detail, exception.Fields);

    public static ApiResponse<T> NotFound(
        string message, string? logDetail = null, IReadOnlyList<string>? fields = null) =>
        Error(404, message, logDetail, fields);

    public static ApiResponse<T> Conflict(
        string message, string? logDetail = null, IReadOnlyList<string>? fields = null) =>
        Error(409, message, logDetail, fields);

    // Para os status sem fábrica própria, como 401 e 403, e para os erros que nascem no framework.
    public static ApiResponse<T> Error(
        int statusCode, string message, string? logDetail = null, IReadOnlyList<string>? fields = null) =>
        new(statusCode, false, message, default, logDetail, fields);

    public static ApiResponse<T> TooManyRequests(string message, TimeSpan retryAfter) =>
        new(429, false, message, default, retryAfter: retryAfter);

    public static ApiResponse<T> InternalError(string message) => Error(500, message);

    // Troca só os dados. É como o controller tira da resposta o que só pode ir no cookie.
    public ApiResponse<TResult> Map<TResult>(Func<T, TResult> map) =>
        new(StatusCode, Success, Message, Data is null ? default : map(Data), LogDetail, Fields, RetryAfter);
}
