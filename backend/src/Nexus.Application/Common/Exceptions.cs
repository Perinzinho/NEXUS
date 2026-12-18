namespace Nexus.Application.Common;

/// <summary>Exceção base com classificação de retentativa e código HTTP sugerido.</summary>
public class NexusException : Exception
{
    public bool Retryable { get; }
    public int StatusCode { get; }

    public NexusException(string message, bool retryable = false, int statusCode = 400, Exception? inner = null)
        : base(message, inner)
    {
        Retryable = retryable;
        StatusCode = statusCode;
    }
}

/// <summary>Provedor externo não configurado (credenciais ausentes). Não deve ser retentado.</summary>
public sealed class ProviderNotConfiguredException : NexusException
{
    public IReadOnlyList<string> MissingVariables { get; }

    public ProviderNotConfiguredException(string provider, IReadOnlyList<string> missing)
        : base($"O provedor '{provider}' não está configurado. Defina as variáveis de ambiente: {string.Join(", ", missing)}.", retryable: false, statusCode: 400)
    {
        MissingVariables = missing;
    }
}

/// <summary>Erro de serviço externo (HTTP, timeout, resposta inválida). Pode ser retentável.</summary>
public sealed class ExternalServiceException : NexusException
{
    public int? HttpStatus { get; }

    public ExternalServiceException(string message, bool retryable = true, int? httpStatus = null, Exception? inner = null)
        : base(message, retryable, 502, inner)
    {
        HttpStatus = httpStatus;
    }
}

public sealed class BudgetExceededException : NexusException
{
    public BudgetExceededException(string message) : base(message, retryable: false, statusCode: 409) { }
}

public sealed class ContentPolicyException : NexusException
{
    public ContentPolicyException(string message) : base(message, retryable: false, statusCode: 422) { }
}

public sealed class NotFoundException : NexusException
{
    public NotFoundException(string message) : base(message, retryable: false, statusCode: 404) { }
}

public sealed class ValidationException : NexusException
{
    public ValidationException(string message) : base(message, retryable: false, statusCode: 400) { }
}

public sealed class ConflictException : NexusException
{
    public ConflictException(string message) : base(message, retryable: false, statusCode: 409) { }
}

public sealed class AgentDisabledException : NexusException
{
    public AgentDisabledException(string agentName) : base($"O agente '{agentName}' está desativado nas configurações.", retryable: false, statusCode: 409) { }
}
