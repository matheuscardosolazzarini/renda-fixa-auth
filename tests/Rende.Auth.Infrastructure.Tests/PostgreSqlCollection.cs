using Rende.Auth.Tests.Shared;

namespace Rende.Auth.Infrastructure.Tests;

// Fica aqui, e não no arquivo compartilhado: os testes da Api usam a fixture por assembly, para rodar em paralelo.
[CollectionDefinition("PostgreSQL")]
public class PostgreSqlCollection : ICollectionFixture<PostgreSqlFixture>
{
}
