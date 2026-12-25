using ContasMensais.API.Notifications;
using ContasMensais.API.Services;

namespace ContasMensais.API.Jobs;

// O banco conserva a janela de envio mesmo após deploy ou reinício de uma réplica.
internal sealed class EmailJob(IServiceScopeFactory scopes, TimeProvider clock, ILogger<EmailJob> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), clock);
        var reported = false;
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var sender = scope.ServiceProvider.GetRequiredService<IGmailSender>();
                if (!sender.Enabled || !sender.Configured)
                {
                    if (!reported) logger.LogWarning("Avisos por e-mail pausados. Confira a ativação e os parâmetros do Gmail.");
                    reported = true;
                    continue;
                }
                if (!reported) logger.LogInformation("Agendamento de vencimentos ativo.");
                reported = true;
                await scope.ServiceProvider.GetRequiredService<MailDispatcher>().RunAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception error)
            {
                // Não registrar mensagens de exceção, dados, endereços ou respostas do provedor.
                logger.LogError("Falha no ciclo dos avisos de vencimento ({Tipo}).", error.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
