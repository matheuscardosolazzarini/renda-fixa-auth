using System.Net.Sockets;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Rende.Auth.Infrastructure.Identity;

// Depois de o banco reiniciar, o pool entrega conexões que o servidor já encerrou. Só isso se repete: uma conexão
// derrubada pelo servidor ou pela rede. Nunca tempo esgotado (com o banco travado, cada tentativa esperaria o prazo
// outra vez), recusa do banco nem conexão que ele não aceita. O Npgsql esvazia o pool na primeira falha, e por isso a
// repetição já pega uma conexão nova.
public sealed class DroppedConnectionExecutionStrategy(ExecutionStrategyDependencies dependencies)
    : ExecutionStrategy(dependencies, MaxRetries, MaxDelay)
{
    private const int MaxRetries = 2;

    // A primeira repetição é imediata; a segunda espera isto.
    private static readonly TimeSpan MaxDelay = TimeSpan.FromMilliseconds(200);

    protected override bool ShouldRetryOn(Exception exception) => exception switch
    {
        PostgresException postgres => postgres.SqlState
            is PostgresErrorCodes.AdminShutdown
            or PostgresErrorCodes.CrashShutdown
            or PostgresErrorCodes.IdleSessionTimeout,
        // Fim do fluxo ou erro de leitura e escrita. Prazo esgotado fica de fora: na leitura e na escrita comuns o
        // Npgsql já o entrega como TimeoutException, mas no aperto de mão TLS e na escrita direta o SocketException
        // TimedOut chega dentro do IOException (NpgsqlConnector.cs e NpgsqlWriteBuffer.cs do Npgsql 10.0.4).
        NpgsqlException { InnerException: IOException network } =>
            network.InnerException is not SocketException { SocketErrorCode: SocketError.TimedOut },
        _ => false,
    };
}
