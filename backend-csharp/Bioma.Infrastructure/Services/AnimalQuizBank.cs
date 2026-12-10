using System.Text.RegularExpressions;
using Bioma.Domain.Entities;
using Bioma.Domain.Enums;

namespace Bioma.Infrastructure.Services;

public sealed record AnimalQuizPrompt(
    string Category,
    string QuestionText,
    string CorrectAnswer,
    IReadOnlyList<string> Distractors,
    string ScientificExplanation
);

/// <summary>
/// Banque de questions zoologiques, éthologiques et écologiques directement liées aux animaux
/// du catalogue Bioma (complétée dynamiquement par les métadonnées SpeciesCard).
/// </summary>
public static class AnimalQuizBank
{
    private static readonly Dictionary<string, string> TaxonomicClassLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Mammalia"] = "Mammifères (Mammalia)",
        ["Aves"] = "Oiseaux (Aves)",
        ["Reptilia"] = "Reptiles (Reptilia)",
        ["Amphibia"] = "Amphibiens (Amphibia)",
        ["Actinopterygii"] = "Poissons osseux (Actinopterygii)",
        ["Chondrichthyes"] = "Requins et raies (Chondrichthyes)",
        ["Insecta"] = "Insectes (Insecta)",
        ["Arachnida"] = "Arachnides (Arachnida)",
        ["Mollusca"] = "Mollusques (Mollusca)"
    };

    private static readonly string[] FallbackFamilies =
    [
        "Canidae", "Felidae", "Ursidae", "Mustelidae", "Cervidae",
        "Anatidae", "Accipitridae", "Strigidae", "Delphinidae", "Camelidae"
    ];

    private static readonly Dictionary<string, IReadOnlyList<AnimalQuizPrompt>> CuratedByScientificName =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["Vulpes vulpes"] =
            [
                new("Éthologie & Chasse",
                    "Comment le Renard roux (Vulpes vulpes) repère-t-il un rongeur caché sous 40 cm de neige ?",
                    "Avec son ouïe directionnelle alignée sur le champ magnétique terrestre",
                    [
                        "Par écholocalisation ultrasonore émise depuis ses narines",
                        "Grâce à des récepteurs infrarouges situés sur son museau",
                        "En frappant le sol avec sa queue pour provoquer des vibrations"
                    ],
                    "Le Renard roux possède une ouïe d'une précision extrême et utilise l'inclinaison du champ magnétique terrestre comme viseur naturel lors de son bond de mulotage."),
                new("Régime & Adaptation",
                    "Quel type de régime alimentaire caractérise le Renard roux (Vulpes vulpes) selon les saisons ?",
                    "Omnivore opportuniste (rongeurs, insectes, baies, fruits)",
                    [
                        "Carnivore strict se nourrissant exclusivement de grands cervidés",
                        "Herbivore folivore dépendant des jeunes pousses de conifères",
                        "Insectivore strict hibernant pendant six mois"
                    ],
                    "Canidé très adaptable, le Renard roux ajuste son alimentation aux ressources disponibles : petits rongeurs, vers de terre, insectes, fruits et baies."),
            ],
            ["Panthera leo"] =
            [
                new("Vie Sociale",
                    "Quelle organisation sociale distingue le Lion d'Afrique (Panthera leo) des autres grands félins ?",
                    "C'est le seul grand félin vivant en troupe sociale organisée",
                    [
                        "Il vit strictement en couple monogame à vie",
                        "Il est exclusivement solitaire sauf pendant une semaine par an",
                        "Il forme des bancs migratoires de plusieurs centaines d'individus"
                    ],
                    "Contrairement aux tigres, léopards ou jaguars qui sont solitaires, le Lion d'Afrique vit en clan familial appelé troupe, facilitant la chasse et la défense du territoire."),
                new("Communication & Territoire",
                    "Jusqu'à quelle distance le rugissement d'un Lion d'Afrique peut-il porter à travers la savane ?",
                    "Jusqu'à 8 kilomètres",
                    [
                        "Environ 150 mètres au maximum",
                        "Plus de 50 kilomètres à travers le continent",
                        "Le lion ne rugit pas et ne communique que par miaulements"
                    ],
                    "L'os hyoïde partiellement ossifié du Lion d'Afrique amplifie les basses fréquences de son rugissement, audible jusqu'à 8 km pour marquer son territoire."),
            ],
            ["Haliaeetus leucocephalus"] =
            [
                new("Anatomie & Chasse",
                    "Quelle adaptation des serres aide le Pygargue à tête blanche à retenir les poissons glissants ?",
                    "Des spicules rugueux sous les doigts qui empêchent la proie de glisser",
                    [
                        "Des griffes rétractiles identiques à celles des félins",
                        "Une membrane palmée reliant totalement ses quatre doigts",
                        "Des glandes sécrétant une colle biologique sous les coussinets"
                    ],
                    "Sous ses serres, le Pygargue à tête blanche possède de petites excroissances cornées appelées spicules qui agrippent solidement les poissons hors de l'eau."),
                new("Vision & Anatomie",
                    "Combien de fovéas (zones de vision nette) possède chaque œil du Pygargue à tête blanche ?",
                    "Deux fovéas par œil (vision frontale et latérale simultanée)",
                    [
                        "Aucune fovéa, il chasse uniquement à l'odorat",
                        "Une seule fovéa dédiée à la vision nocturne monochrome",
                        "Quatre fovéas formant une vision infrarouge"
                    ],
                    "Ses deux fovéas par œil permettent au Pygargue à tête blanche d'observer simultanément vers l'avant et sur les côtés avec une acuité plusieurs fois supérieure à celle de l'humain."),
            ],
            ["Sciurus vulgaris"] =
            [
                new("Écologie Forestière",
                    "Quel rôle écologique majeur joue l'Écureuil roux (Sciurus vulgaris) dans les forêts ?",
                    "Il dissémine des graines et aide à la régénération des arbres",
                    [
                        "Il pollinise les fleurs nocturnes grâce à sa queue touffue",
                        "Il creuse des barrages pour ralentir les rivières forestières",
                        "Il élimine les grands prédateurs en dévorant leurs proies"
                    ],
                    "En enterrant des milliers de noisettes, glands et cônes pour l'hiver — dont une partie est oubliée — l'Écureuil roux replante activement la forêt."),
                new("Anatomie & Agilité",
                    "À quoi sert principalement la longue queue touffue de l'Écureuil roux ?",
                    "D'équilibreur en saut, de gouvernail et de couverture thermique",
                    [
                        "À stocker de l'eau pendant les sécheresses estivales",
                        "À frapper l'écorce pour déloger les insectes xylophages",
                        "À nager à contre-courant dans les torrents alpins"
                    ],
                    "La queue de l'Écureuil roux agit comme un balancier et un parachute lors des bonds de branche en branche, et l'enveloppe au chaud durant le repos hivernal."),
            ],
            ["Anas platyrhynchos"] =
            [
                new("Anatomie & Alimentation",
                    "Comment le Canard colvert (Anas platyrhynchos) filtre-t-il sa nourriture dans l'eau ?",
                    "Grâce aux fines lamelles cornées bordant son bec",
                    [
                        "À l'aide de véritables dents coniques sur sa mâchoire",
                        "En harponnant ses proies avec un bec en forme de poignard",
                        "En aspirant l'eau par ses narines puis en l'expulsant par les oreilles"
                    ],
                    "Anatidé barboteur, le Canard colvert tamise l'eau et la vase à travers les lamelles latérales de son bec pour retenir graines, larves et petits invertébrés."),
                new("Plumage & Dimorphisme",
                    "Comment reconnaît-on facilement le mâle Canard colvert en plumage nuptial ?",
                    "À sa tête vert émeraude brillant et son collier blanc",
                    [
                        "À sa crête rouge vif et ses pattes noires palmées",
                        "À son plumage entièrement blanc immaculé toute l'année",
                        "Il est impossible à distinguer de la femelle par le plumage"
                    ],
                    "Le Canard colvert présente un fort dimorphisme sexuel : le mâle arbore une tête vert métallique et un collier blanc, tandis que la femelle porte un plumage brun tacheté camouflant le nid."),
            ],
            ["Erinaceus europaeus"] =
            [
                new("Défense & Anatomie",
                    "De quoi sont constitués les quelque 6 000 piquants du Hérisson d'Europe (Erinaceus europaeus) ?",
                    "De kératine creuse (même matière que les poils et les ongles)",
                    [
                        "D'os calcifiés reliés directement à la colonne vertébrale",
                        "D'épines venimeuses injectant une neurotoxine",
                        "De plaques de chitine semblables à celles des insectes"
                    ],
                    "Les piquants du Hérisson d'Europe sont des poils modifiés faits de kératine creuse, légers et élastiques, redressés par un puissant muscle orbiculaire lorsqu'il se met en boule."),
                new("Rythme Biologique",
                    "Quel comportement adopte le Hérisson d'Europe durant les mois les plus froids de l'hiver ?",
                    "Il entre en hibernation en abaissant sa température corporelle",
                    [
                        "Il migre en vol plané vers l'Afrique du Nord",
                        "Il chasse activement sous la banquise gelée",
                        "Il change de couleur pour devenir blanc comme l'hermine"
                    ],
                    "Insectivore nocturne, le Hérisson d'Europe hiberne généralement d'octobre-novembre à mars-avril dans un nid de feuilles mortes, ralentissant fortement son rythme cardiaque."),
            ],
            ["Erithacus rubecula"] =
            [
                new("Migration & Navigation",
                    "Quel sens particulier aide le Rougegorge familier à s'orienter lors de ses migrations ?",
                    "Des photorécepteurs rétiniens sensibles au champ magnétique terrestre",
                    [
                        "Des antennes sensorielles cachées sous ses plumes caudales",
                        "La détection des courants marins profonds par ses pattes",
                        "Un sonar vocal identique à celui des chauves-souris"
                    ],
                    "Le Rougegorge familier possède une boussole quantique dans la rétine (cryptochromes) lui permettant littéralement de percevoir l'inclinaison du champ magnétique terrestre."),
                new("Comportement",
                    "Pourquoi le Rougegorge familier arbore-t-il une tache orange vif sur la poitrine ?",
                    "Pour signaler et défendre son territoire face aux rivaux",
                    [
                        "Pour imiter la couleur toxique des salamandres",
                        "Uniquement pour attirer les abeilles et guêpes dont il se nourrit",
                        "C'est un défaut de pigmentation propre aux individus malades"
                    ],
                    "Chez le Rougegorge familier, mâles et femelles défendent farouchement un territoire, même en hiver ; le plastron orangé sert de signal visuel d'avertissement."),
            ],
            ["Capreolus capreolus"] =
            [
                new("Reproduction",
                    "Quelle particularité reproductive rend le Chevreuil européen (Capreolus capreolus) unique chez les ongulés ?",
                    "La diapause embryonnaire (pause du développement de l'embryon)",
                    [
                        "Il pond des œufs dans des nids de mousse",
                        "La gestation ne dure que trois semaines",
                        "Les mâles portent les faons dans une poche ventrale"
                    ],
                    "Après le rut estival, l'embryon du Chevreuil reste en pause environ 4 à 5 mois avant de reprendre son développement en hiver, garantissant des naissances au printemps."),
                new("Anatomie",
                    "Que se passe-t-il chaque année avec les bois du brocard (Chevreuil mâle) ?",
                    "Ils tombent en automne puis repoussent entièrement au printemps",
                    [
                        "Ils restent permanents toute sa vie comme des cornes de chamois",
                        "Ils ne poussent que chez les femelles gestantes",
                        "Ils se détachent uniquement lorsqu'il atteint l'âge de dix ans"
                    ],
                    "Comme chez les autres cervidés, les bois osseux du Chevreuil mâle tombent chaque automne et repoussent sous un velours vascularisé au cours de l'hiver."),
            ],
            ["Meles meles"] =
            [
                new("Habitat & Architecture",
                    "Comment appelle-t-on le vaste réseau de galeries souterraines creusé par le Blaireau européen ?",
                    "Une blaireautière",
                    [
                        "Une hutte flottante",
                        "Une aire rupestre",
                        "Une frayère alluviale"
                    ],
                    "Animal fouisseur très propre, le Blaireau européen entretient des blaireautières parfois utilisées sur plusieurs générations, avec de multiples entrées et chambres tapissées de litière."),
                new("Régime Alimentaire",
                    "Quelle est l'une des principales proies du Blaireau européen lors de ses sorties nocturnes ?",
                    "Les vers de terre, complétés par insectes, baies et racines",
                    [
                        "Les grands poissons pélagiques chassés en haute mer",
                        "Les feuilles de bambou consommées à la cime des arbres",
                        "Uniquement des charognes de grands cétacés"
                    ],
                    "Mustélidé omnivore, le Blaireau européen peut consommer plusieurs centaines de vers de terre en une seule nuit humide."),
            ],
            ["Alcedo atthis"] =
            [
                new("Biomimétisme",
                    "Quelle réalisation technologique le bec effilé du Martin-pêcheur d'Europe (Alcedo atthis) a-t-il inspirée ?",
                    "Le nez aérodynamique du train à grande vitesse Shinkansen",
                    [
                        "La pale d'hélice des sous-marins nucléaires",
                        "Le revêtement solaire des satellites géostationnaires",
                        "La voilure articulée des planeurs stratosphériques"
                    ],
                    "Le profil du bec du Martin-pêcheur lui permet de pénétrer dans l'eau sans éclaboussure ni onde de choc, un principe repris par l'ingénieur Eiji Nakatsu pour le Shinkansen."),
                new("Technique de Chasse",
                    "Comment le Martin-pêcheur d'Europe capture-t-il les petits poissons ?",
                    "En plongeant à pic depuis un perchoir au-dessus de l'eau",
                    [
                        "En filtrant la vase avec ses pattes palmées",
                        "En chassant en meute la nuit sous les cascades",
                        "En tissant un filet végétal entre deux roseaux"
                    ],
                    "Posté à l'affût sur une branche, le Martin-pêcheur repère un poisson puis plonge comme une flèche dans la rivière avant de regagner son perchoir."),
            ],
            ["Castor fiber"] =
            [
                new("Anatomie & Chimie",
                    "Quel élément chimique donne sa couleur orangée et sa résistance exceptionnelle à l'émail des incisives du Castor ?",
                    "Le fer",
                    [
                        "Le mercure",
                        "L'azote liquide",
                        "Le calcium poreux uniquement"
                    ],
                    "La couche externe des incisives du Castor d'Eurasie est enrichie en fer, ce qui les rend plus dures que l'ivoire interne et auto-affûtées lors du rongement du bois."),
                new("Rôle Écologique",
                    "Pourquoi qualifie-t-on le Castor d'Eurasie d'« espèce ingénieure » ?",
                    "Ses barrages créent des zones humides riches en biodiversité",
                    [
                        "Il construit des nids en hauteur dans les falaises alpines",
                        "Il assèche volontairement les fleuves pour cultiver des roseaux",
                        "Il creuse des tunnels sous-marins reliant deux océans"
                    ],
                    "En ralentissant le débit des cours d'eau avec ses barrages, le Castor crée des mares favorables aux amphibiens, libellules, poissons et oiseaux d'eau."),
            ],
            ["Lutra lutra"] =
            [
                new("Sens & Hydrodynamisme",
                    "Quel organe sensoriel permet à la Loutre d'Europe de détecter les poissons dans une eau trouble ?",
                    "Ses longues vibrisses (moustaches) sensibles aux remous",
                    [
                        "Ses griffes électriques émettant des décharges",
                        "Un sonar acoustique identique à celui des dauphins",
                        "Sa queue écailleuse dépourvue de poils"
                    ],
                    "Les vibrisses de la Loutre d'Europe perçoivent les infimes turbulences laissées par le sillage d'un poisson, même sans visibilité."),
                new("Indicateur Écologique",
                    "Que révèle généralement la présence durable de la Loutre d'Europe sur une rivière ?",
                    "Une bonne qualité écologique du cours d'eau et des berges",
                    [
                        "Une pollution chimique élevée favorisant sa fourrure",
                        "L'absence totale de poissons dans le bassin",
                        "Une eau obligatoirement salée à plus de 30 g/L"
                    ],
                    "Située au sommet de la chaîne alimentaire aquatique, la Loutre d'Europe est un bio-indicateur reconnu de la santé des rivières et ripisylves."),
            ],
            ["Salamandra salamandra"] =
            [
                new("Défense Chimique",
                    "Que signale la livrée jaune vif et noire de la Salamandre tachetée (Salamandra salamandra) ?",
                    "Un avertissement contre ses alcaloïdes cutanés toxiques",
                    [
                        "Une capacité à changer de couleur comme le caméléon",
                        "Qu'elle ne vit qu'en plein désert brûlant",
                        "Qu'elle se nourrit exclusivement de pollen jaune"
                    ],
                    "Cette coloration aposématique dissuade les prédateurs en signalant la présence de glandes parotoïdes sécrétant des alcaloïdes défensifs (samandarine)."),
                new("Classification",
                    "À quel groupe de vertébrés appartient la Salamandre tachetée ?",
                    "Les amphibiens urodèles",
                    [
                        "Les reptiles squamates",
                        "Les mammifères insectivores",
                        "Les poissons cartilagineux"
                    ],
                    "Contrairement aux lézards qui sont des reptiles à écailles, la Salamandre tachetée est un amphibien à peau nue et humide conservant sa queue à l'âge adulte (urodèle)."),
            ],
            ["Rupicapra rupicapra"] =
            [
                new("Adaptation Montagnarde",
                    "Comment les sabots du Chamois (Rupicapra rupicapra) assurent-ils une adhérence sur les rochers glacés ?",
                    "Une sole souple entourée d'un rebord corné tranchant",
                    [
                        "Des ventouses humides sécrétant du mucus",
                        "Des griffes rétractiles longues de dix centimètres",
                        "Des coussinets emplumés comme ceux du lagopède"
                    ],
                    "Les deux onglons écartables du Chamois possèdent un centre élastique qui épouse la roche et une bordure dure qui s'ancre dans les moindres aspérités."),
                new("Anatomie",
                    "Qu'est-ce qui distingue les cornes du Chamois des bois d'un cerf ?",
                    "Elles sont permanentes et présentes chez les deux sexes",
                    [
                        "Elles tombent chaque hiver avant de repousser",
                        "Elles sont ramifiées en dix pointes chez les mâles âgés",
                        "Seuls les mâles en possèdent après l'âge de 5 ans"
                    ],
                    "Appartenant aux bovidés, le Chamois porte des étuis cornés creux et permanents recouvrant une cheville osseuse, aussi bien chez le bouc que chez la chèvre."),
            ],
            ["Bubo bubo"] =
            [
                new("Vol & Chasse Nocturne",
                    "Quelle structure sur les plumes du Hibou grand-duc (Bubo bubo) rend son vol silencieux ?",
                    "Des franges souples en peigne sur le bord d'attaque des rémiges",
                    [
                        "Une cire épaisse recouvrant entièrement ses ailes",
                        "Des ailes rigides dépourvues de duvet",
                        "Il ne bat jamais des ailes et plane uniquement"
                    ],
                    "Les dentelures souples du bord des plumes brisent les tourbillons d'air, étouffant le bruit aérodynamique pour surprendre ses proies dans l'obscurité."),
                new("Anatomie Sensorielle",
                    "Quelle amplitude de rotation du cou permet au Hibou grand-duc de compenser ses yeux fixes ?",
                    "Environ 270 degrés",
                    [
                        "À peine 45 degrés de chaque côté",
                        "720 degrés en rotation continue",
                        "Son cou est soudé et ne tourne pas du tout"
                    ],
                    "Ses yeux tubulaires étant immobiles dans les orbites, ses 14 vertèbres cervicales lui permettent de pivoter la tête jusqu'à 270° sans comprimer ses vaisseaux sanguins."),
            ],
            ["Lynx lynx"] =
            [
                new("Adaptation Hivernale",
                    "À quoi servent les larges pattes très poilues du Lynx boréal (Lynx lynx) en hiver ?",
                    "De raquettes naturelles pour marcher sans s'enfoncer dans la neige",
                    [
                        "À creuser des terriers profonds de cinq mètres sous la glace",
                        "À nager sous la banquise arctique sur de longues distances",
                        "À produire des sons d'alarme en frappant les rochers"
                    ],
                    "La grande surface portante des pattes du Lynx boréal répartit son poids sur la poudreuse, facilitant l'approche silencieuse de ses proies."),
                new("Anatomie",
                    "Quel trait physique caractéristique surmonte les oreilles du Lynx boréal ?",
                    "Des pinceaux de poils noirs dressés",
                    [
                        "Deux cornes osseuses recourbées",
                        "Une crête de plumes bleues irisées",
                        "Des oreilles totalement rondes et dépourvues de poils"
                    ],
                    "Ses pinceaux auriculaires noirs et sa queue courte à bout noir permettent d'identifier immédiatement le Lynx boréal parmi les félins d'Eurasie."),
            ],
            ["Canis lupus"] =
            [
                new("Endurance & Territoire",
                    "Quelle distance une meute de Loups gris (Canis lupus) peut-elle parcourir en une seule nuit ?",
                    "Plus de 60 kilomètres",
                    [
                        "Au maximum 500 mètres autour de la tanière",
                        "Exactement 300 kilomètres à la nage",
                        "Le loup est strictement sédentaire et diurne"
                    ],
                    "Endurant grâce à son trot économique, le Loup gris couvre d'immenses territoires forestiers ou steppiques pour patrouiller et chasser en meute."),
                new("Écologie Trophique",
                    "Quel rôle écologique clé joue le Loup gris en tant que superprédateur ?",
                    "Il régule les populations d'ongulés et favorise l'équilibre forestier",
                    [
                        "Il pollinise les conifères lors de ses déplacements",
                        "Il supprime totalement la régénération des arbustes",
                        "Il ne chasse que des poissons dans les estuaires"
                    ],
                    "Par la prédation sélective et l'effet sur le comportement des herbivores (cascade trophique), le Loup gris maintient la santé des écosystèmes forestiers."),
            ],
            ["Ursus arctos"] =
            [
                new("Anatomie & Force",
                    "À quoi correspond la bosse caractéristique au-dessus des épaules de l'Ours brun (Ursus arctos) ?",
                    "Une puissante masse musculaire dédiée au fouissage et à la frappe",
                    [
                        "Une réserve liquide similaire à une poche de chameau",
                        "Une carapace osseuse protégeant ses poumons",
                        "Un sac d'air destiné à amplifier son chant"
                    ],
                    "Cette bosse scapulaire ancre les muscles massifs des pattes antérieures, donnant à l'Ours brun une force remarquable pour retourner souches et rochers."),
                new("Physiologie Hivernale",
                    "Que fait l'Ours brun dans sa tanière durant la mauvaise saison ?",
                    "Une hivernation (somnolence prolongée sans chute thermique extrême)",
                    [
                        "Il reste éveillé et chasse sans interruption sous la neige",
                        "Il pond puis couve ses petits jusqu'au mois de juin",
                        "Il migre vers les récifs coralliens tropicaux"
                    ],
                    "Contrairement aux vrais hibernants comme la marmotte, l'Ours brun maintient sa température corporelle autour de 31–35 °C et peut se réveiller si on le dérange."),
            ],
            ["Ursus maritimus"] =
            [
                new("Thermorégulation",
                    "Quelle combinaison peau/pelage protège l'Ours polaire (Ursus maritimus) du froid arctique ?",
                    "Un épiderme noir sous des poils translucides creux",
                    [
                        "Une peau rose vif sous des plumes imperméables",
                        "Des écailles argentées réfléchissant les rayons lunaires",
                        "Une fourrure bleue dépourvue de couche de graisse"
                    ],
                    "Les poils creux et transparents de l'Ours polaire diffusent la lumière (apparence blanche) tout en guidant le rayonnement vers sa peau noire qui absorbe la chaleur."),
                new("Chasse sur la Banquise",
                    "Quelle est la proie principale qui fournit à l'Ours polaire la graisse essentielle à sa survie ?",
                    "Les phoques chassés sur la banquise",
                    [
                        "Les cactus et racines des ergs désertiques",
                        "Les bambous de haute altitude",
                        "Les manchots empereurs de l'Antarctique"
                    ],
                    "L'Ours polaire vit uniquement dans l'hémisphère Nord (Arctique) où il guette les phoques aux trous de respiration de la banquise."),
            ],
            ["Gulo gulo"] =
            [
                new("Anatomie & Mâchoire",
                    "Quelle prouesse la puissante mâchoire du Glouton (Gulo gulo) lui permet-elle d'accomplir ?",
                    "Broyer des os et déchirer de la viande entièrement gelée",
                    [
                        "Filtrer le plancton microscopique à la surface des lacs",
                        "Couper des troncs de séquoia comme le castor",
                        "Aspirer du nectar au fond des fleurs tropicales"
                    ],
                    "Plus grand mustélidé terrestre, le Glouton possède des molaires orientées et une musculature mandibulaire capables de briser les os gelés de carcasses en plein hiver."),
                new("Classification",
                    "De quelle famille zoologique le Glouton (Gulo gulo) est-il le plus grand représentant terrestre ?",
                    "Les Mustélidés (comme la loutre et le blaireau)",
                    [
                        "Les Félidés (comme le lynx et le lion)",
                        "Les Ursidés (comme l'ours brun et le panda)",
                        "Les Canidés (comme le loup et le renard)"
                    ],
                    "Malgré son allure trapue de petit ours, le Glouton appartient bien à la famille des Mustelidae."),
            ],
            ["Panthera uncia"] =
            [
                new("Adaptation à l'Altitude",
                    "À quoi sert la très longue queue touffue de la Panthère des neiges (Panthera uncia) ?",
                    "De balancier sur les parois escarpées et d'écharpe isolante",
                    [
                        "À propulser le félin sous l'eau des lacs glaciaires",
                        "À creuser des galeries de plusieurs centaines de mètres",
                        "À émettre des signaux lumineux dans la nuit"
                    ],
                    "Pouvant mesurer près d'un mètre, la queue de la Panthère des neiges stabilise ses bonds spectaculaires sur les crêtes rocheuses et protège son museau du gel au repos."),
                new("Physiologie Respiratoire",
                    "Quelle particularité anatomique aide la Panthère des neiges à respirer l'air glacial entre 3 000 et 5 400 m ?",
                    "De larges cavités nasales réchauffant et humidifiant l'air inspiré",
                    [
                        "Des branchies internes situées derrière ses oreilles",
                        "L'absence totale de besoin en oxygène pendant la course",
                        "Des poumons externes gonflables sous le pelage"
                    ],
                    "Ses cavités nasales élargies réchauffent l'air sec et glacé des sommets d'Asie centrale avant qu'il n'atteigne ses poumons."),
            ],
            ["Ailuropoda melanoleuca"] =
            [
                new("Anatomie & Régime",
                    "Quelle structure particulière sert de « sixième doigt » opposable au Panda géant pour tenir le bambou ?",
                    "Un os du poignet allongé (os sésamoïde radial)",
                    [
                        "Une griffe métallique rétractile au bout du coude",
                        "Une extension cartilagineuse de sa queue",
                        "Une paire de doigts supplémentaires poussant à l'âge adulte"
                    ],
                    "Ce « faux pouce » issu de l'os sésamoïde du poignet permet au Panda géant de saisir et d'effeuiller précisément les tiges de bambou."),
                new("Énergie & Digestion",
                    "Pourquoi le Panda géant doit-il consacrer plus de 10 heures par jour à manger du bambou ?",
                    "Son tube digestif de carnivore assimile peu la cellulose du bambou",
                    [
                        "Parce que le bambou est extrêmement toxique à faible dose",
                        "Pour stocker assez de graisse pour une migration aérienne",
                        "Il ne mange qu'un seul jour par mois"
                    ],
                    "Bien que son régime soit à 99 % végétal, le Panda géant conserve un intestin court d'ursidé, l'obligeant à ingérer de grandes quantités quotidiennes."),
            ],
            ["Lynx pardinus"] =
            [
                new("Alimentation & Conservation",
                    "De quelle proie le Lynx pardelle (Lynx pardinus) d'Espagne et du Portugal dépend-il très fortement ?",
                    "Le lapin de garenne",
                    [
                        "Le phoque annelé de l'Arctique",
                        "Le bison des plaines d'Amérique",
                        "Le saumon atlantique en migration"
                    ],
                    "Félin le plus menacé d'Europe, le Lynx pardelle est un chasseur spécialisé du lapin de garenne dans le maquis et les subéraies ibériques."),
                new("Différence Morphologique",
                    "Comment distingue-t-on le Lynx pardelle du Lynx boréal ?",
                    "Il est plus petit avec un pelage plus tacheté et des favoris marqués",
                    [
                        "Il pèse plus de 250 kg et porte une crinière",
                        "Il n'a ni pinceaux aux oreilles ni taches sur le corps",
                        "Il vit exclusivement en milieu marin"
                    ],
                    "Plus léger (~12,5 kg) que le Lynx boréal (~22 kg), le Lynx pardelle arbore des taches nettes et de longs favoris encadrant sa face."),
            ],
            ["Pongo abelii"] =
            [
                new("Intelligence & Outils",
                    "Quel comportement complexe démontre l'intelligence de l'Orang-outan de Sumatra (Pongo abelii) ?",
                    "La fabrication d'outils végétaux et la transmission culturelle",
                    [
                        "La construction de barrages hydroélectriques en pierre",
                        "La chasse en meute de grands cétacés marins",
                        "Une hibernation de neuf mois dans le pergélisol"
                    ],
                    "Les orangs-outans de Sumatra utilisent des brindilles façonnées pour extraire des insectes ou des graines nutritives et transmettent ces savoir-faire aux jeunes."),
                new("Mode de Vie",
                    "Où l'Orang-outan de Sumatra passe-t-il l'essentiel de son existence ?",
                    "En hauteur dans la canopée des forêts tropicales",
                    [
                        "Dans des terriers profonds des steppes désertiques",
                        "Sur la banquise polaire à proximité des pôles",
                        "Exclusivement dans les galeries souterraines calcaires"
                    ],
                    "Plus grand mammifère strictement arboricole, il construit chaque soir un nouveau nid de feuillage en haut des arbres de Sumatra."),
            ],
            ["Tursiops truncatus"] =
            [
                new("Physiologie du Sommeil",
                    "Comment le Grand dauphin (Tursiops truncatus) parvient-il à dormir tout en remontant respirer ?",
                    "Par sommeil unihémisphérique (un hémisphère cérébral reste éveillé)",
                    [
                        "Il respire sous l'eau grâce à des branchies cachées",
                        "Il ne dort jamais de toute sa vie",
                        "Il s'échoue volontairement sur le sable chaque nuit"
                    ],
                    "En mettant au repos une moitié de son cerveau à la fois, le Grand dauphin garde un œil ouvert et contrôle sa nage et sa respiration en surface."),
                new("Sens & Chasse",
                    "Quel système sensoriel le Grand dauphin utilise-t-il pour localiser ses proies par clics sonores ?",
                    "L'écholocalisation via son melon frontal",
                    [
                        "La détection magnétique grâce à ses nageoires dorsales",
                        "La bioluminescence produite par ses dents",
                        "L'odorat sous-marin développé dans sa queue"
                    ],
                    "Les clics haute fréquence émis et focalisés par le melon renvoient un écho précis indiquant la distance, la taille et la nature d'un poisson."),
            ],
            ["Aptenodytes forsteri"] =
            [
                new("Performances de Plongée",
                    "Quelle profondeur le Manchot empereur (Aptenodytes forsteri) peut-il atteindre lors de ses plongées ?",
                    "Plus de 500 mètres de profondeur",
                    [
                        "Au maximum 2 mètres juste sous la surface",
                        "Plus de 8 000 mètres dans les fosses abyssales",
                        "Le manchot empereur ne sait ni nager ni plonger"
                    ],
                    "Excellent oiseau plongeur, le Manchot empereur descend à plus de 500 m en ralentissant son rythme cardiaque pour économiser l'oxygène jusqu'à 20 minutes."),
                new("Reproduction Polaire",
                    "Comment le mâle Manchot empereur protège-t-il l'œuf unique du froid antarctique ?",
                    "En le gardant sur ses pattes sous un repli de peau chaude (poche incubatrice)",
                    [
                        "En l'enterrant à deux mètres dans le sable chaud",
                        "En construisant un nid de brindilles au sommet des sapins",
                        "En le confiant à un phoque pendant l'hiver"
                    ],
                    "Pendant le rude hiver austral, le mâle jeûne plusieurs semaines tout en gardant l'œuf bien au chaud contre son abdomen au-dessus de ses pattes."),
            ],
            ["Camelus dromedarius"] =
            [
                new("Physiologie Désertique",
                    "À quoi sert principalement la bosse du Dromadaire (Camelus dromedarius) ?",
                    "À stocker des réserves de graisse (source d'énergie et d'eau métabolique)",
                    [
                        "À contenir une grande citerne d'eau liquide pure",
                        "À abriter des poumons supplémentaires pour courir",
                        "À stocker du sable pour alourdir sa démarche"
                    ],
                    "Contrairement à une idée reçue, la bosse du Dromadaire contient du tissu adipeux concentré en un point pour limiter l'isolation thermique sur le reste du corps."),
                new("Adaptation Cellulaire",
                    "Quelle forme originale des globules rouges du Dromadaire évite leur éclatement quand il boit massivement ?",
                    "Une forme ovale très élastique",
                    [
                        "Une forme cubique rigide en silice",
                        "Il ne possède pas de globules rouges dans son sang",
                        "Une forme étoilée calcifiée"
                    ],
                    "Capable de boire plus de 100 litres d'eau en quelques minutes après déshydratation, le Dromadaire doit sa résistance osmotique à ses érythrocytes ovales."),
            ],
        };

    public static IReadOnlyList<AnimalQuizPrompt> GetCuratedPrompts(string? scientificName) =>
        !string.IsNullOrWhiteSpace(scientificName) && CuratedByScientificName.TryGetValue(scientificName.Trim(), out var list)
            ? list
            : Array.Empty<AnimalQuizPrompt>();

    public static List<AnimalQuizPrompt> BuildDynamicAnimalPrompts(SpeciesCard target, IReadOnlyList<SpeciesCard> catalogue)
    {
        var prompts = new List<AnimalQuizPrompt>();
        var meta = ScientificSpeciesCatalog.Find(target.ScientificName);

        string commonName = string.IsNullOrWhiteSpace(target.CommonName) ? target.ScientificName : target.CommonName;
        string sciName = target.ScientificName;
        string habitatText = !string.IsNullOrWhiteSpace(target.HabitatDescription)
            ? target.HabitatDescription
            : (meta?.HabitatDescription ?? $"Milieu naturel : {Showcase3DService.GetBiomeLabel(target.Biome)}.");
        string bioText = !string.IsNullOrWhiteSpace(target.BiologicalDescription)
            ? target.BiologicalDescription
            : (meta?.BiologicalDescription ?? string.Empty);

        // 1. Habitat & Biome réel de l'animal
        string targetBiomeLabel = Showcase3DService.GetBiomeLabel(target.Biome);
        var otherBiomes = Enum.GetValues<BiomeType>()
            .Where(b => b != target.Biome)
            .Select(Showcase3DService.GetBiomeLabel)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (otherBiomes.Count >= 3)
        {
            prompts.Add(new AnimalQuizPrompt(
                "Habitat & Biome Naturel",
                $"Dans quel grand milieu naturel évolue principalement « {commonName} » ({sciName}) ?",
                targetBiomeLabel,
                otherBiomes,
                $"{commonName} ({sciName}) vit principalement dans le biome « {targetBiomeLabel} ». {habitatText}"));
        }

        // 2. Classe ou Famille zoologique (distinction exacte entre classe iNaturalist et famille taxonomique)
        if (!string.IsNullOrWhiteSpace(target.Family) &&
            !target.Family.Equals("Animalia", StringComparison.OrdinalIgnoreCase) &&
            !target.Family.Equals("Plantae", StringComparison.OrdinalIgnoreCase))
        {
            if (TaxonomicClassLabels.TryGetValue(target.Family, out var classLabel))
            {
                var classDistractors = TaxonomicClassLabels
                    .Where(kv => !kv.Key.Equals(target.Family, StringComparison.OrdinalIgnoreCase))
                    .Select(kv => kv.Value)
                    .ToList();

                if (classDistractors.Count >= 3)
                {
                    prompts.Add(new AnimalQuizPrompt(
                        "Classification Zoologique",
                        $"À quelle grande classe zoologique appartient l'animal « {commonName} » ({sciName}) ?",
                        classLabel,
                        classDistractors,
                        $"{commonName} ({sciName}) appartient à la classe des {classLabel}. {bioText}".Trim()));
                }
            }
            else
            {
                var familyDistractors = catalogue
                    .Select(c => c.Family)
                    .Concat(FallbackFamilies)
                    .Where(f => !string.IsNullOrWhiteSpace(f)
                                && !f.Equals("Animalia", StringComparison.OrdinalIgnoreCase)
                                && !TaxonomicClassLabels.ContainsKey(f)
                                && !f.Equals(target.Family, StringComparison.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (familyDistractors.Count >= 3)
                {
                    prompts.Add(new AnimalQuizPrompt(
                        "Classification Zoologique",
                        $"À quelle famille biologique appartient l'animal « {commonName} » ({sciName}) ?",
                        target.Family,
                        familyDistractors,
                        $"{commonName} ({sciName}) appartient à la famille des {target.Family}. {bioText}".Trim()));
                }
            }
        }

        // 3. Gabarit & Poids moyen réel
        double weightKg = target.AverageWeightKg > 0 ? target.AverageWeightKg : (meta?.WeightKg ?? 0);
        if (weightKg > 0)
        {
            string weightLabel = FormatWeight(weightKg);
            var weightDistractors = BuildWeightDistractors(weightKg, weightLabel);
            if (weightDistractors.Count >= 3)
            {
                prompts.Add(new AnimalQuizPrompt(
                    "Morphologie & Gabarit",
                    $"Quel est l'ordre de grandeur du poids moyen d'un spécimen adulte de « {commonName} » ({sciName}) ?",
                    weightLabel,
                    weightDistractors,
                    $"Dans la nature, un individu adulte de {commonName} ({sciName}) pèse en moyenne autour de {weightLabel}. {bioText}".Trim()));
            }
        }

        // 4. Identification par indice biologique (sans donner le nom scientifique dans l'énoncé)
        var commonDistractors = catalogue
            .Where(c => !c.CommonName.Equals(commonName, StringComparison.OrdinalIgnoreCase))
            .Select(c => c.CommonName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (!string.IsNullOrWhiteSpace(bioText) &&
            !bioText.Contains("référencée sur iNaturalist", StringComparison.OrdinalIgnoreCase) &&
            commonDistractors.Count >= 3)
        {
            string maskedClue = MaskSpeciesNameInClue(bioText, commonName, sciName);
            if (!string.IsNullOrWhiteSpace(maskedClue) && maskedClue.Length >= 35)
            {
                string groupDesc = TaxonomicClassLabels.TryGetValue(target.Family, out var cls)
                    ? $"de la classe des {cls}"
                    : $"de la famille des {target.Family}";

                prompts.Add(new AnimalQuizPrompt(
                    "Biologie & Identification",
                    $"Quel animal correspond à cette caractéristique biologique : « {maskedClue} » ?",
                    commonName,
                    commonDistractors,
                    $"Il s'agit bien de {commonName} ({sciName}), {groupDesc}, vivant en milieu {targetBiomeLabel}."));
            }
        }

        // 5. Taxonomie (nom scientifique) si suffisamment de distracteurs
        var sciDistractors = catalogue
            .Where(c => !c.ScientificName.Equals(sciName, StringComparison.OrdinalIgnoreCase))
            .Select(c => c.ScientificName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (sciDistractors.Count >= 3)
        {
            prompts.Add(new AnimalQuizPrompt(
                "Taxonomie Animale",
                $"Quel est le nom scientifique binomial de l'animal « {commonName} » ?",
                sciName,
                sciDistractors,
                $"{commonName} porte le nom binomial {sciName} (famille {target.Family}). {bioText}".Trim()));
        }

        return prompts;
    }

    private static string MaskSpeciesNameInClue(string bioText, string commonName, string sciName)
    {
        string result = bioText;

        // Masque le nom scientifique complet et le genre s'il apparaît entre parenthèses ou en clair
        if (!string.IsNullOrWhiteSpace(sciName))
        {
            result = Regex.Replace(result, $@"\(\s*{Regex.Escape(sciName)}\s*\)", string.Empty, RegexOptions.IgnoreCase);
            result = Regex.Replace(result, Regex.Escape(sciName), "cette espèce", RegexOptions.IgnoreCase);
        }

        // Masque le nom commun complet
        if (!string.IsNullOrWhiteSpace(commonName))
        {
            result = Regex.Replace(result, Regex.Escape(commonName), "cet animal", RegexOptions.IgnoreCase);

            // Masque aussi les mots distinctifs du nom commun (>= 5 lettres, hors mots génériques)
            var tokens = commonName.Split([' ', '-', '\''], StringSplitOptions.RemoveEmptyEntries);
            foreach (var token in tokens)
            {
                if (token.Length >= 5 && !token.Equals("grand", StringComparison.OrdinalIgnoreCase)
                                      && !token.Equals("petit", StringComparison.OrdinalIgnoreCase)
                                      && !token.Equals("commun", StringComparison.OrdinalIgnoreCase)
                                      && !token.Equals("afrique", StringComparison.OrdinalIgnoreCase)
                                      && !token.Equals("europe", StringComparison.OrdinalIgnoreCase))
                {
                    result = Regex.Replace(result, $@"\b{Regex.Escape(token)}s?\b", "cet animal", RegexOptions.IgnoreCase);
                }
            }
        }

        // Nettoie les espaces multiples / doublons éventuels
        result = Regex.Replace(result, @"\s{2,}", " ").Trim();
        result = Regex.Replace(result, @"^(Le |La |L'|Les )?cet animal", "Cet animal", RegexOptions.IgnoreCase);
        return result;
    }

    public static string FormatWeight(double kg)
    {
        if (kg < 0.1) return $"{Math.Round(kg * 1000.0):N0} g";
        if (kg < 1.0) return $"{Math.Round(kg * 1000.0 / 10.0) * 10:N0} g";
        if (kg < 10.0) return $"{kg:0.#} kg";
        return $"{Math.Round(kg):N0} kg";
    }

    private static List<string> BuildWeightDistractors(double actualKg, string actualLabel)
    {
        double[] multipliers = actualKg < 1.0
            ? [0.25, 4.0, 18.0, 60.0]
            : actualKg < 25.0
                ? [0.12, 0.35, 3.8, 12.0]
                : [0.05, 0.25, 3.2, 8.0];

        return multipliers
            .Select(m => FormatWeight(Math.Max(0.01, actualKg * m)))
            .Where(label => !label.Equals(actualLabel, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
