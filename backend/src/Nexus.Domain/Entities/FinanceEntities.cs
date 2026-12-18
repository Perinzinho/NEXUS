namespace Nexus.Domain.Entities;

public class Cost
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public CostCategory Category { get; set; }
    public string Provider { get; set; } = string.Empty;
    public string? Model { get; set; }
    public string Description { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public string Unit { get; set; } = "unit";
    public decimal UnitCostUsd { get; set; }
    public decimal AmountUsd { get; set; }
    public Guid? ProductionId { get; set; }
    public Guid? AgentExecutionId { get; set; }
    public Guid? ChannelId { get; set; }
    /// <summary>Verdadeiro quando o custo é simulado (modo demonstração, sem gasto real).</summary>
    public bool IsDemo { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public Production? Production { get; set; }
    public AgentExecution? AgentExecution { get; set; }
}

public class Revenue
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? ChannelId { get; set; }
    public Guid? VideoId { get; set; }
    public Guid? PublicationId { get; set; }
    public Platform? Platform { get; set; }
    public RevenueSource Source { get; set; } = RevenueSource.Other;
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "BRL";
    public string Description { get; set; } = string.Empty;
    public DateTime ReceivedAt { get; set; } = DateTime.UtcNow;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public Channel? Channel { get; set; }
    public Video? Video { get; set; }
    public Publication? Publication { get; set; }
}
