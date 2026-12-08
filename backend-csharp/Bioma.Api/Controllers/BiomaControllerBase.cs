using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;

namespace Bioma.Api.Controllers;

/// <summary>
/// Classe de base partagée pour les contrôleurs API Bioma exposant l'identifiant du joueur authentifié.
/// </summary>
public abstract class BiomaControllerBase : ControllerBase
{
    protected Guid CurrentPlayerId =>
        Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    protected Guid? TryCurrentPlayerId =>
        Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
}
