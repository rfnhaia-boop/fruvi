using Fruvi.Infrastructure.Persistence;

namespace Fruvi.Api.Research;

/// <summary>Acorda a tarefa quando chega um arquivo, para a pessoa não esperar a próxima volta.</summary>
public sealed class ResearchSignal
{
    private readonly SemaphoreSlim _bell = new(0, 1);
    public void Ring() { try { _bell.Release(); } catch (SemaphoreFullException) { /* já tocou */ } }
    public Task<bool> WaitAsync(TimeSpan every, CancellationToken ct) => _bell.WaitAsync(every, ct);
}

/// <summary>
/// Confere arquivos recebidos e vence pedidos parados. Não chama IA, serviço externo nem página da internet.
/// Falha aqui fica aqui: loja, pedido e pagamento não passam por esta tarefa.
/// </summary>
public sealed class ResearchWorker(IServiceScopeFactory scopes, ResearchSignal signal, IConfiguration config, ILogger<ResearchWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (!config.GetValue("Research:Worker", true)) return;
        var every = TimeSpan.FromSeconds(Math.Clamp(config.GetValue("Research:PollSeconds", 20), 1, 600));
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await signal.WaitAsync(every, stop);
                using var scope = scopes.CreateScope();
                await ResearchService.SweepAsync(scope.ServiceProvider.GetRequiredService<FruviDbContext>(), log, stop);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { log.LogError(ex, "Falha na conferência de pesquisas."); }
        }
    }
}
