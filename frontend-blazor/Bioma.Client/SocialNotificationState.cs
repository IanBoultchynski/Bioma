namespace Bioma.Client;

/// <summary>
/// Fait le lien entre la pastille du menu « Amis &amp; Échanges » et la page Social (une instance par onglet).
/// - RequestRefresh : la page Social demande à la pastille de se recalculer tout de suite (après une action).
/// - SummaryChanged : la pastille prévient que quelque chose de nouveau est arrivé (la page Social se recharge alors).
/// </summary>
public class SocialNotificationState
{
    public event Action? RefreshRequested;
    public event Action? SummaryChanged;

    public void RequestRefresh() => RefreshRequested?.Invoke();

    public void NotifySummaryChanged() => SummaryChanged?.Invoke();
}