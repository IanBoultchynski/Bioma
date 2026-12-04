namespace Bioma.Client;

/// <summary>
/// État UI léger permettant au panneau Cheat Test de rafraîchir instantanément la page courante
/// dès qu'une action de test modifie la base de données.
/// </summary>
public class CheatTestUiState
{
    public int RenderVersion { get; private set; }
    public event Action? OnRefreshRequested;

    public void NotifyDataMutated()
    {
        RenderVersion++;
        OnRefreshRequested?.Invoke();
    }
}
