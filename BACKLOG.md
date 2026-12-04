# Bioma — Suivi du Backlog des User Stories (US-01 à US-66)

Ce fichier reflète l'état vérifié du dépôt après la montée en puissance (Vision `TukeCS/animal-classifier`, Laboratoire CLIP, sécurité anti-concurrence SQL, Globe 3D & Expéditions, Arène 1v1 Elo et refonte responsive mobile-first).

## Épique 1 : Utilisateurs & Profil (#1 à #6)
- [x] **US-01 à US-06** : Authentification PBKDF2 + HMAC, création profil, deck actif (max 3), synchronisation cloud, avatar personnalisable, statistiques globales.

## Épique 2 : Capture IRL & Vision IA (#7 à #15)
- [x] **US-07** : Module « Instantané » (`/capture`) + caméra `getUserMedia` + import photo.
- [x] **US-08** : Géolocalisation GPS (`navigator.geolocation`) liée au biome réel.
- [x] **US-09** : Identification automatique via `TukeCS/animal-classifier` (438 espèces + `animal_names.txt`) -> déblocage carte.
- [x] **US-10** : Analyse optique netteté/luminosité + seuil de confiance -> alerte claire + reprise photo.
- [x] **US-11** : Marge d'ambiguïté Top-2 (`< 0.12`) -> demande de changement d'angle sans valider la capture.
- [x] **US-12** : Statistiques scientifiques réelles (poids kg, dangerosité, habitat, biologie).
- [x] **US-13** : Animation d'impression et développement style Polaroïd à l'obtention.
- [x] **US-14** : Récompense monnaie virtuelle + XP joueur & carte si doublon déjà possédé.
- [x] **US-15** : File d'attente locale hors-ligne (`localStorage` + `clientRequestId`) avec synchronisation idempotente à la reconnexion.

## Épique 3 : Expéditions Data & Globe 3D (#16 à #21)
- [x] **US-16** : Globe 3D interactif tactile (`/expeditions`, `globe3d.js`).
- [x] **US-17** : Hotspots lumineux pulsants calculés par clustering spatial DBSCAN.
- [x] **US-18** : Envoi de cartes animales disponibles vers des hotspots.
- [x] **US-19** : Vérification stricte de la saisonnalité réelle côté serveur (`Printemps`, `Été`, `Automne`, `Hiver`).
- [x] **US-20** : Résolution, récompenses crédits/XP et découverte d'espèces natives.
- [x] **US-21** : Annulation atomique d'une expédition en cours pour récupérer l'animal sans dupliquer les récompenses.

## Épiques 4 & 5 : Quiz Chronométré (#22 à #26) & Tirages Gacha (#27 à #31)
- [x] **US-22 à US-31** : Quiz chronométré côté serveur (transactionnel) et Tirages Polaroïd avec raretés réelles.

## Épique 6 : Progression (#32 à #36)
- [x] **US-32** : Gain d'XP des animaux via quiz, expéditions, duels et captures doublons.
- [x] **US-33** : Évolution Juvénile → Adulte au seuil de 100 XP (`ProgressionService`).
- [x] **US-34** : Boost unifié +25% ATK / DEF / VIT après évolution.
- [x] **US-35** : Finitions Polaroïd distinctes (`Standard`, `Bronze`, `Or`, `Holographique`).
- [x] **US-36** : Soins virtuels quotidiens (+35 XP, +10 énergie) avec cooldown quotidien strict.

## Épique 7 : Le Laboratoire CLIP (#37 à #46)
- [x] **US-37 à US-39** : Accès `/laboratoire`, 2 emplacements Adultes distincts, blocage UI & serveur de la fusion d'une même carte.
- [x] **US-40** : Vérification et dépense stricte de la monnaie (120 cr.) et de l'énergie (20 ⚡).
- [x] **US-41 & US-42** : Catalyseur Boost (+10%) + calcul équilibré des stats modulé par la synergie cosinus **CLIP**.
- [x] **US-43** : Génération d'un visuel hybride unique avec score de cohérence CLIP.
- [x] **US-44** : Rollback atomique garanti en cas de surcharge/timeout (restauration exacte crédits, énergie et statut des 2 parents + message d'excuse).
- [x] **US-45 & US-46** : Ajout définitif de l'hybride à l'inventaire et mise au repos temporisée (2h + option de réveil) des 2 parents avec nettoyage deck/vitrine/échanges.

## Épique 9 : Social & Échanges (#52 à #54)
- [x] **US-52 à US-54** : Amis, échanges sécurisés 1v1 et cadeaux directs protégés par verrouillage ordonné des 2 joueurs (`BeginPairAsync`) + idempotence.

## Épique 10 : Batailles 1v1 (#55 à #60)
- [x] **US-55 à US-60** : Matchmaking par Elo (`/batailles` / `/combat`), deck actif (max 3 cartes disponibles), résolution scientifique (poids, dangerosité, bonus biome +25%), score Elo (+/-), animation victoire/défaite et historique des matchs.

## Épique 11 : Vitrine 3D (#61 à #63)
- [x] **US-61 à US-63** : Terrarium 3D multi-touch (pinch-to-zoom, orbit, pan), placement sur 5 socles et mode visite sécurisé en lecture seule (`/vitrine/{playerId}`).

## Épiques 12 & 13 : Réalisme Data (#64, #65) & Paramètres (#66)
- [x] **US-64** : Descriptions biologiques véridiques et fiches bio consultables sur mobile/desktop.
- [x] **US-65** : Clichés d'expédition toujours cohérents avec le biome naturel de l'animal.
- [x] **US-66** : Activation/désactivation des notifications push (serveur + navigateur Web Notification API).
