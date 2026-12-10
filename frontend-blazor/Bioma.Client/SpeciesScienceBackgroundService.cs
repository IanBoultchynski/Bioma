using Bioma.Infrastructure.Services;

namespace Bioma.Client;

/// <summary>
/// US-12 &amp; US-64 : tâche de fond qui complète, petit à petit, les vraies données scientifiques des espèces
/// (description, poids moyen, milieu de vie). Elle traite 10 espèces toutes les 5 minutes, ce qui couvre
/// aussi les espèces ajoutées plus tard depuis l'Explorateur. Si le réseau est coupé, elle réessaie au tour suivant.
/// </summary>
public class SpeciesScienceBackgroundService : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);
    private const int SpeciesPerRound = 10;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<SpeciesScienceBackgroundService> _logger;

    public SpeciesScienceBackgroundService(IServiceScopeFactory scopeFactory, ILogger<SpeciesScienceBackgroundService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // On laisse l'application démarrer avant de solliciter les API
            await Task.Delay(StartupDelay, stoppingToken);

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var scope = _scopeFactory.CreateScope();
                    var enricher = scope.ServiceProvider.GetRequiredService<SpeciesScienceEnricher>();
                    int done = await enricher.EnrichMissingAsync(SpeciesPerRound, stoppingToken);
                    if (done > 0)
                    {
                        _logger.LogInformation("[Bioma] Données scientifiques complétées pour {Count} espèce(s).", done);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "[Bioma] Impossible de compléter les données scientifiques pour le moment.");
                }

                await Task.Delay(Interval, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Arrêt normal de l'application
        }
    }
}