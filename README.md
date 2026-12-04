# BIOMA — SAE S5.A.01 (Collection Scientifique & Biodiversité par IA)

Application complète de collection de cartes Polaroïd d'espèces réelles (**GBIF** & **iNaturalist**) développée selon l'architecture tri-applicative exigée :
1. **Back-Office C# (.NET 9 / ASP.NET Core / EF Core / SignalR)** : `backend-csharp/` — Logique métier, persistance relationnelle PostgreSQL (UUID `Guid`, `DateTimeOffset`, verrouillage optimiste `RowVersion`), Marché aux Enchères temps réel via WebSockets (`SignalR`), Quiz chronométré côté serveur (12s) et Batailles 1v1 scientifiques.
2. **Back-Office Python (FastAPI / Pandas / Scikit-Learn DBSCAN / PyTorch)** : `backend-python/` — Pipeline d'acquisition et nettoyage des données scientifiques, clustering spatial DBSCAN pour le Globe 3D, reconnaissance d'images (Capture IRL) et fusion générative au Laboratoire.
3. **Frontend Blazor (.NET 9 Interactive Razor Components)** : `frontend-blazor/Bioma.Client/` — Interface fidèle aux maquettes **Figma** du Cahier des Charges (Refuge, Tirages *Échos du vivant*, Vitrines 3D *Mes biomes*, Collection & Progression XP, Quiz Chronométré, Globe 3D d'Expéditions, Laboratoire IA et Marché aux Enchères).

---


COMMANDE POUR LANCER : 

Start-Process pwsh -ArgumentList "-NoExit","-Command","cd 'C:\Users\boultchi\Bioma'; `$env:HF_HUB_DISABLE_XET='1'; `$env:HF_HUB_DISABLE_SYMLINKS_WARNING='1'; python -m uvicorn app.main:app --app-dir .\backend-python --host 127.0.0.1 --port 8001"; `
Start-Process pwsh -ArgumentList "-NoExit","-Command","cd 'C:\Users\boultchi\Bioma'; `$env:ASPNETCORE_ENVIRONMENT='Development'; `$env:ASPNETCORE_URLS='http://localhost:5080'; `$env:BIOMA_SIGNING_KEY='BiomaLocalDevSigningKey2026CheatTestMode32Chars!'; `$env:PythonAiService__BaseUrl='http://127.0.0.1:8001'; dotnet run --project .\backend-csharp\Bioma.Api\Bioma.Api.csproj"; `
Start-Process pwsh -ArgumentList "-NoExit","-Command","cd 'C:\Users\boultchi\Bioma'; `$env:ASPNETCORE_ENVIRONMENT='Development'; `$env:ASPNETCORE_URLS='http://localhost:5000'; `$env:BIOMA_SIGNING_KEY='BiomaLocalDevSigningKey2026CheatTestMode32Chars!'; `$env:PythonAiService__BaseUrl='http://127.0.0.1:8001'; dotnet run --project .\frontend-blazor\Bioma.Client\Bioma.Client.csproj"




### Déploiement en ligne (Azure Container Apps)

| Service | Lien |
|---|---|
| **Frontend Blazor** | https://bioma-blazor.gentlebay-5dd53ad7.francecentral.azurecontainerapps.io |
| **Backend C# (.NET API — Healthcheck)** | https://bioma-api.gentlebay-5dd53ad7.francecentral.azurecontainerapps.io/health |
| **Backend Python (FastAPI — Swagger)** | https://bioma-python.gentlebay-5dd53ad7.francecentral.azurecontainerapps.io/docs |

> **Déploiement automatique (CI/CD)** : chaque `git push` sur `main` déclenche le workflow [`.github/workflows/deploy-azure.yml`](.github/workflows/deploy-azure.yml) qui reconstruit et publie les 3 images Docker sur `ghcr.io/ianboultchynski/bioma-*:latest`.

#### Mettre à jour Azure après un `git push`

**Option 1 — En local (sans ouvrir le portail Azure, utilise `az` ou Docker automatiquement) :**
```powershell
.\deploy-azure.ps1
```

**Option 2 — Depuis Azure Cloud Shell (Bash) :**
```bash
TS="$(date +%s)"
for app in bioma-python bioma-api bioma-blazor; do
  az containerapp update \
    --name $app \
    --resource-group rg-bioma \
    --image ghcr.io/ianboultchynski/$app:latest \
    --set-env-vars "DEPLOY_TS=$TS"
done
```

---


### Configuration des comptes et de la base

Les deux applications .NET utilisent la même base PostgreSQL. Configurez les secrets Azure Container Apps `bioma-postgres` (chaîne de connexion) et `bioma-signing-key` (clé aléatoire de 32 octets ou plus) sur les deux services. Renouvelez le mot de passe PostgreSQL précédemment publié avant le déploiement. Le changement de clé invalide les anciennes sessions. Pour Compose, fournissez `BIOMA_DB_PASSWORD`, `BIOMA_ADMIN_PASSWORD` et `BIOMA_SIGNING_KEY` dans votre environnement.

En développement local, définissez `ASPNETCORE_ENVIRONMENT=Development` pour utiliser SQLite. Pour tester les deux hôtes ensemble, fournissez la même `BIOMA_SIGNING_KEY`. Les comptes de démonstration locaux nécessitent un mot de passe `BIOMA_DEMO_PASSWORD` à leur création. Connectez-vous avec votre propre compte sur chaque appareil pour récupérer vos cartes et votre progression.

Les opérations privées de l’API exigent `Authorization: Bearer <jeton>`. Chaque nouveau tirage payant utilise un GUID dans l’en-tête `Idempotency-Key`. Réutilisez le même GUID en cas de nouvelle tentative.

### Lancer l'interface Blazor (avec données  pré-chargées)
```powershell
dotnet run --project .\frontend-blazor\Bioma.Client\Bioma.Client.csproj --urls "http://localhost:5000"
```

### Lancer le Back-Office C# (.NET API + SignalR)
```powershell
dotnet run --project .\backend-csharp\Bioma.Api\Bioma.Api.csproj --urls "http://localhost:5080"
```

### Lancer le Back-Office Python (FastAPI Data & AI)
```powershell
cd .\backend-python
pip install -r requirements.txt
uvicorn app.main:app --reload --port 8000
```

### Exécuter les Tests Unitaires (.NET xUnit)
```powershell
dotnet test .\Bioma.sln
```
