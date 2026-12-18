using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Nexus.Application.Common;

namespace Nexus.Api.Support;

/// <summary>Converte exceções de domínio/aplicação em respostas ProblemDetails sem expor detalhes internos ou segredos.</summary>
public sealed class ExceptionHandlingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<ExceptionHandlingMiddleware> _logger;
    private readonly IHostEnvironment _env;

    public ExceptionHandlingMiddleware(RequestDelegate next, ILogger<ExceptionHandlingMiddleware> logger, IHostEnvironment env)
    {
        _next = next;
        _logger = logger;
        _env = env;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // Cliente desconectou.
        }
        catch (NexusException ex)
        {
            if (ex is not (ValidationException or NotFoundException or ConflictException or ContentPolicyException or BudgetExceededException))
                _logger.LogWarning(ex, "Erro de negócio em {Method} {Path}", context.Request.Method, context.Request.Path);
            await WriteProblemAsync(context, ex.StatusCode, TitleFor(ex), ex.Message, ex is ExternalServiceException ext ? ext.HttpStatus : null, retryable: ex.Retryable);
        }
        catch (BadHttpRequestException ex)
        {
            await WriteProblemAsync(context, 400, "Requisição inválida", "O corpo da requisição é inválido ou está em formato inesperado.", null, false, _env.IsDevelopment() ? ex.Message : null);
        }
        catch (JsonException)
        {
            await WriteProblemAsync(context, 400, "Requisição inválida", "Não foi possível interpretar o JSON enviado.", null, false);
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("DATABASE_URL", StringComparison.OrdinalIgnoreCase))
        {
            await WriteProblemAsync(context, 503, "Banco de dados indisponível", "A conexão com o Neon PostgreSQL não está configurada.", null, false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erro não tratado em {Method} {Path}", context.Request.Method, context.Request.Path);
            await WriteProblemAsync(context, 500, "Erro interno", "Ocorreu um erro inesperado ao processar a requisição.", null, false, _env.IsDevelopment() ? ex.Message : null);
        }
    }

    private static string TitleFor(NexusException ex) => ex switch
    {
        ValidationException => "Dados inválidos",
        NotFoundException => "Recurso não encontrado",
        ConflictException => "Conflito",
        BudgetExceededException => "Bloqueado por política de custo/limite",
        ContentPolicyException => "Bloqueado por política de conteúdo",
        ProviderNotConfiguredException => "Provedor não configurado",
        ExternalServiceException => "Falha em serviço externo",
        AgentDisabledException => "Agente desativado",
        _ => "Não foi possível concluir a operação"
    };

    private async Task WriteProblemAsync(HttpContext context, int status, string title, string detail, int? upstreamStatus, bool retryable, string? devDetail = null)
    {
        if (context.Response.HasStarted) return;
        context.Response.Clear();
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/problem+json; charset=utf-8";
        var problem = new ProblemDetails
        {
            Status = status,
            Title = title,
            Detail = detail,
            Instance = context.Request.Path
        };
        problem.Extensions["retryable"] = retryable;
        if (upstreamStatus is not null) problem.Extensions["upstreamStatus"] = upstreamStatus;
        if (!string.IsNullOrWhiteSpace(devDetail)) problem.Extensions["devDetail"] = devDetail;
        await context.Response.WriteAsync(JsonSerializer.Serialize(problem, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }
}
