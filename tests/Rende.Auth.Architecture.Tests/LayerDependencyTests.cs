using System.Reflection;
using NetArchTest.Rules;
using Rende.Auth.Domain.Common;

namespace Rende.Auth.Architecture.Tests;

// Regras de camada do CLAUDE.md: Api -> Application -> Domain, com Infrastructure
// implementando as interfaces da Application.
public class LayerDependencyTests
{
    private const string ApplicationNamespace = "Rende.Auth.Application";
    private const string InfrastructureNamespace = "Rende.Auth.Infrastructure";
    private const string ApiNamespace = "Rende.Auth.Api";
    private const string ControllersNamespace = "Rende.Auth.Api.Controllers";

    private static readonly Assembly DomainAssembly = typeof(BaseEntity).Assembly;
    private static readonly Assembly ApplicationAssembly = typeof(Rende.Auth.Application.DependencyInjection).Assembly;
    private static readonly Assembly ApiAssembly = typeof(Program).Assembly;

    [Fact]
    public void Domain_nao_depende_de_outras_camadas_nem_de_pacotes_de_infraestrutura()
    {
        // Arrange
        string[] forbidden =
        [
            ApplicationNamespace,
            InfrastructureNamespace,
            ApiNamespace,
            "Microsoft.EntityFrameworkCore",
            "Microsoft.AspNetCore",
            "Microsoft.Extensions",
            "Microsoft.IdentityModel",
            "Npgsql"
        ];

        // Act
        var result = Types.InAssembly(DomainAssembly)
            .ShouldNot()
            .HaveDependencyOnAny(forbidden)
            .GetResult();

        // Assert
        Assert.True(result.IsSuccessful, DescribeViolations("Domain", result));
    }

    [Fact]
    public void Domain_referencia_apenas_assemblies_do_framework()
    {
        // Arrange
        // Limitação: o compilador omite do metadata uma ProjectReference sem uso, então
        // este teste não a enxerga; a conferência por `dotnet list reference` é da revisão.
        static bool IsFramework(string name) =>
            name == "netstandard" || name == "mscorlib" || name.StartsWith("System.", StringComparison.Ordinal)
            || name == "System";

        // Act
        var outsiders = DomainAssembly.GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .Where(name => !IsFramework(name))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        // Assert
        Assert.True(
            outsiders.Count == 0,
            $"O Domain referencia assemblies fora do framework: {string.Join(", ", outsiders)}");
    }

    [Fact]
    public void Application_nao_depende_de_infrastructure_api_nem_de_pacotes_web_e_de_dados()
    {
        // Arrange
        string[] forbidden =
        [
            InfrastructureNamespace,
            ApiNamespace,
            "Microsoft.EntityFrameworkCore",
            "Microsoft.AspNetCore",
            "Npgsql"
        ];

        // Act
        var result = Types.InAssembly(ApplicationAssembly)
            .ShouldNot()
            .HaveDependencyOnAny(forbidden)
            .GetResult();

        // Assert
        Assert.True(result.IsSuccessful, DescribeViolations("Application", result));
    }

    [Fact]
    public void Application_nao_depende_do_identity_nem_do_microsoft_identitymodel()
    {
        // Arrange
        // A Application declara interfaces; o Identity e a assinatura de JWT ficam atrás delas, na Infrastructure.
        string[] forbidden =
        [
            "Microsoft.AspNetCore.Identity",
            "Microsoft.IdentityModel"
        ];

        // Act
        var result = Types.InAssembly(ApplicationAssembly)
            .ShouldNot()
            .HaveDependencyOnAny(forbidden)
            .GetResult();

        // Assert
        Assert.True(result.IsSuccessful, DescribeViolations("Application", result));
    }

    [Fact]
    public void Controllers_nao_dependem_de_infrastructure_nem_do_ef_core()
    {
        // Arrange
        // Mais amplo que "não acessam o DbContext": o DbContext mora na Infrastructure e o
        // controller só chama o caso de uso.
        string[] forbidden = [InfrastructureNamespace, "Microsoft.EntityFrameworkCore"];

        // Act
        var result = Types.InAssembly(ApiAssembly)
            .That()
            .ResideInNamespace(ControllersNamespace)
            .ShouldNot()
            .HaveDependencyOnAny(forbidden)
            .GetResult();

        // Assert
        Assert.True(result.IsSuccessful, DescribeViolations("Controllers", result));
    }

    [Fact]
    public void Nenhum_tipo_fora_da_infrastructure_depende_do_dbcontext_nem_do_npgsql()
    {
        // Arrange
        // Só a Infrastructure fala com o banco; os demais tipos chegam a ele pelas interfaces da Application.
        string[] forbidden =
        [
            "Microsoft.EntityFrameworkCore.DbContext",
            "Rende.Auth.Infrastructure.Identity",
            "Npgsql"
        ];

        // Act
        var result = Types.InAssemblies([DomainAssembly, ApplicationAssembly, ApiAssembly])
            .ShouldNot()
            .HaveDependencyOnAny(forbidden)
            .GetResult();

        // Assert
        Assert.True(result.IsSuccessful, DescribeViolations("Tipos fora da Infrastructure", result));
    }

    // NetArchTest passa em silêncio quando o filtro não casa com nada; os testes abaixo
    // garantem que cada regra avalia um conjunto real de tipos.

    [Fact]
    public void Assembly_do_domain_tem_tipos_para_avaliar()
    {
        // Arrange
        var domainTypes = Types.InAssembly(DomainAssembly);

        // Act
        var count = domainTypes.GetTypes().Count();

        // Assert
        Assert.True(count > 0, "Nenhum tipo encontrado no assembly do Domain.");
    }

    [Fact]
    public void Assembly_da_application_tem_tipos_para_avaliar()
    {
        // Arrange
        var applicationTypes = Types.InAssembly(ApplicationAssembly);

        // Act
        var count = applicationTypes.GetTypes().Count();

        // Assert
        Assert.True(count > 0, "Nenhum tipo encontrado no assembly da Application.");
    }

    [Fact]
    public void Assembly_da_api_tem_tipos_para_avaliar()
    {
        // Arrange
        var apiTypes = Types.InAssembly(ApiAssembly);

        // Act
        var count = apiTypes.GetTypes().Count();

        // Assert
        Assert.True(count > 0, "Nenhum tipo encontrado no assembly da Api.");
    }

    [Fact]
    public void Namespace_dos_controllers_tem_tipos_para_avaliar()
    {
        // Arrange
        var controllerTypes = Types.InAssembly(ApiAssembly)
            .That()
            .ResideInNamespace(ControllersNamespace);

        // Act
        var count = controllerTypes.GetTypes().Count();

        // Assert
        Assert.True(count > 0, $"Nenhum tipo encontrado no namespace {ControllersNamespace}.");
    }

    private static string DescribeViolations(string layer, NetArchTest.Rules.TestResult result)
    {
        var names = result.FailingTypeNames ?? [];
        return $"{layer} viola a regra de dependência. Tipos: {string.Join(", ", names)}";
    }
}
