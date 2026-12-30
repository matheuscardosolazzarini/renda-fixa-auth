using Rende.Auth.Application.UseCases;

namespace Rende.Auth.Api.Startup;

internal static class DemoUserStartup
{
    private const string Failure =
        "Não foi possível criar o usuário de demonstração: o banco não respondeu ou recusou o pedido. Confira "
        + "ConnectionStrings:DefaultConnection, se o banco está no ar e se a migração foi aplicada.";

    // Cria o usuário de demonstração (RN-16). False: a partida não pode continuar, e a saída de erro já diz por quê.
    public static async Task<bool> TryCreateDemoUserAsync(this WebApplication app, DemoUserSettings demoUser)
    {
        try
        {
            await using var scope = app.Services.CreateAsyncScope();
            var response = await scope.ServiceProvider.GetRequiredService<IEnsureDemoUserUseCase>()
                .ExecuteAsync(demoUser.Email.Value, demoUser.Password);

            if (response.Success)
            {
                return true;
            }

            // A configuração já foi conferida: chegar aqui é a regra do caso de uso ter divergido da checagem.
            Console.Error.WriteLine($"DemoUser:Email e DemoUser:Password foram recusadas. {response.Message}");
            return false;
        }
        catch (Exception exception)
        {
            // O detalhe vai para o log. Na saída de erro, só o texto: a exceção do banco cita o servidor e o usuário.
            app.Logger.LogError(exception, "O usuário de demonstração não foi criado.");
            Console.Error.WriteLine(Failure);

            return false;
        }
    }
}
