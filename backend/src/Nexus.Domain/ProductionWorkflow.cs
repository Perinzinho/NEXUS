using Nexus.Domain.Entities;

namespace Nexus.Domain;

/// <summary>
/// Máquina de estados do pipeline de produção.
/// Pending → Researching → ScriptGeneration → Storyboarding → AudioGeneration → VisualGeneration
/// → Rendering → QualityCheck → ReadyToPublish → Publishing → Published.
/// Falhas podem ser reprocessadas (Failed → Pending) até MaxRetries.
/// </summary>
public static class ProductionWorkflow
{
    public static readonly ProductionStatus[] PipelineSteps =
    [
        ProductionStatus.Researching,
        ProductionStatus.ScriptGeneration,
        ProductionStatus.Storyboarding,
        ProductionStatus.AudioGeneration,
        ProductionStatus.VisualGeneration,
        ProductionStatus.Rendering,
        ProductionStatus.QualityCheck,
        ProductionStatus.ReadyToPublish,
        ProductionStatus.Publishing,
        ProductionStatus.Published
    ];

    private static readonly Dictionary<ProductionStatus, int> ProgressByStatus = new()
    {
        [ProductionStatus.Pending] = 0,
        [ProductionStatus.Researching] = 8,
        [ProductionStatus.ScriptGeneration] = 20,
        [ProductionStatus.Storyboarding] = 32,
        [ProductionStatus.AudioGeneration] = 44,
        [ProductionStatus.VisualGeneration] = 58,
        [ProductionStatus.Rendering] = 74,
        [ProductionStatus.QualityCheck] = 86,
        [ProductionStatus.ReadyToPublish] = 95,
        [ProductionStatus.Publishing] = 97,
        [ProductionStatus.Published] = 100
    };

    public static int ProgressFor(ProductionStatus status) => ProgressByStatus.TryGetValue(status, out var value) ? value : 0;

    public static bool IsTerminal(ProductionStatus status) =>
        status is ProductionStatus.Published or ProductionStatus.Failed or ProductionStatus.Cancelled;

    /// <summary>Estados em que o processo pode ter sido interrompido por queda/reinicialização do servidor.</summary>
    public static bool IsInterruptible(ProductionStatus status) =>
        status is ProductionStatus.Researching or ProductionStatus.ScriptGeneration or ProductionStatus.Storyboarding
            or ProductionStatus.AudioGeneration or ProductionStatus.VisualGeneration or ProductionStatus.Rendering
            or ProductionStatus.QualityCheck or ProductionStatus.Publishing;

    public static bool CanTransition(ProductionStatus from, ProductionStatus to)
    {
        if (from == to) return true;
        if (from is ProductionStatus.Published or ProductionStatus.Cancelled) return false;
        if (to is ProductionStatus.Failed or ProductionStatus.Cancelled) return from != ProductionStatus.Published;
        return (from, to) switch
        {
            (ProductionStatus.Pending, ProductionStatus.Researching) => true,
            (ProductionStatus.Researching, ProductionStatus.ScriptGeneration) => true,
            (ProductionStatus.ScriptGeneration, ProductionStatus.Storyboarding) => true,
            (ProductionStatus.Storyboarding, ProductionStatus.AudioGeneration) => true,
            (ProductionStatus.AudioGeneration, ProductionStatus.VisualGeneration) => true,
            (ProductionStatus.VisualGeneration, ProductionStatus.Rendering) => true,
            (ProductionStatus.Rendering, ProductionStatus.QualityCheck) => true,
            (ProductionStatus.QualityCheck, ProductionStatus.ReadyToPublish) => true,
            // Correção automática limitada: o QC pode devolver etapas específicas para reprocessamento.
            (ProductionStatus.QualityCheck, ProductionStatus.VisualGeneration) => true,
            (ProductionStatus.QualityCheck, ProductionStatus.AudioGeneration) => true,
            (ProductionStatus.QualityCheck, ProductionStatus.Rendering) => true,
            (ProductionStatus.ReadyToPublish, ProductionStatus.Publishing) => true,
            (ProductionStatus.Publishing, ProductionStatus.Published) => true,
            (ProductionStatus.Failed, ProductionStatus.Pending) => true,
            _ => false
        };
    }

    public static string StepName(ProductionStatus status) => status.ToString();
}

public static class ProductionStateMachine
{
    /// <summary>Avança a produção para a próxima etapa, validando a transição.</summary>
    public static void Transition(this Production production, ProductionStatus next, DateTime? utcNow = null)
    {
        var now = utcNow ?? DateTime.UtcNow;
        if (!ProductionWorkflow.CanTransition(production.Status, next))
            throw new InvalidOperationException($"Transição inválida de produção: {production.Status} → {next}.");

        if (production.Status != next)
        {
            production.PreviousStatus = production.Status;
            production.Status = next;
        }

        if (next is not (ProductionStatus.Failed or ProductionStatus.Cancelled))
            production.Progress = Math.Max(production.Progress, ProductionWorkflow.ProgressFor(next));

        production.LastHeartbeatAt = now;
        production.UpdatedAt = now;

        if (next == ProductionStatus.Publishing || next == ProductionStatus.Researching)
            production.StartedAt ??= now;

        if (next is ProductionStatus.Published)
            production.CompletedAt = now;

        production.CancelRequested = next == ProductionStatus.Cancelled;
    }

    public static void Fail(this Production production, string step, string error, DateTime? utcNow = null)
    {
        var now = utcNow ?? DateTime.UtcNow;
        if (!ProductionWorkflow.CanTransition(production.Status, ProductionStatus.Failed))
            throw new InvalidOperationException($"Não é possível falhar uma produção no estado {production.Status}.");

        production.PreviousStatus = production.Status;
        production.Status = ProductionStatus.Failed;
        production.FailedStep = step;
        production.ErrorMessage = TextAnalysis.Truncate(error, 2000);
        production.CompletedAt = now;
        production.UpdatedAt = now;
        production.LastHeartbeatAt = now;
    }

    /// <summary>Reprocessa uma produção que falhou, respeitando o limite de tentativas.</summary>
    public static bool TryRetry(this Production production, DateTime? utcNow = null)
    {
        if (production.Status != ProductionStatus.Failed || production.RetryCount >= production.MaxRetries)
            return false;

        var now = utcNow ?? DateTime.UtcNow;
        production.RetryCount++;
        production.PreviousStatus = production.Status;
        production.Status = ProductionStatus.Pending;
        production.ErrorMessage = null;
        production.FailedStep = null;
        production.CompletedAt = null;
        production.NextAttemptAt = now;
        production.CancelRequested = false;
        production.UpdatedAt = now;
        return true;
    }

    /// <summary>Devolve o status para a fila após uma queda/interrupção (recuperação na inicialização).</summary>
    public static bool RecoverToQueue(this Production production, DateTime? utcNow = null)
    {
        if (!ProductionWorkflow.IsInterruptible(production.Status)) return false;

        var now = utcNow ?? DateTime.UtcNow;
        production.RetryCount++;
        production.PreviousStatus = production.Status;
        production.Status = ProductionStatus.Pending;
        production.NextAttemptAt = now;
        production.UpdatedAt = now;
        production.LastHeartbeatAt = now;
        return true;
    }

    public static bool Cancel(this Production production, DateTime? utcNow = null)
    {
        if (ProductionWorkflow.IsTerminal(production.Status)) return false;
        var now = utcNow ?? DateTime.UtcNow;
        production.PreviousStatus = production.Status;
        production.Status = ProductionStatus.Cancelled;
        production.CancelRequested = true;
        production.CompletedAt = now;
        production.UpdatedAt = now;
        return true;
    }
}
