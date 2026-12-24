namespace Rende.Auth.Api.Startup;

// A mensagem vai como está para a saída de erro (RN-18): diz a chave e o que fazer, e nunca repete o valor.
internal sealed class InvalidConfigurationException(string message) : Exception(message);
