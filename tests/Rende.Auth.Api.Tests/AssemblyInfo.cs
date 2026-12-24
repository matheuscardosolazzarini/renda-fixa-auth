using Rende.Auth.Tests.Shared;

// Um contêiner para o assembly inteiro, sem juntar as classes numa coleção: elas rodam em paralelo, e cada teste tem o
// próprio banco.
[assembly: AssemblyFixture(typeof(PostgreSqlFixture))]
