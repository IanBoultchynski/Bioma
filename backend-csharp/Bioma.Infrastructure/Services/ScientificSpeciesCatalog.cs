using Bioma.Domain.Enums;

namespace Bioma.Infrastructure.Services;

public record SpeciesScientificMeta(
    string CommonNameFr,
    string Family,
    BiomeType Biome,
    Season PreferredSeason,
    double WeightKg,
    int DangerScore,
    string HabitatDescription,
    string BiologicalDescription,
    string DefaultPhotoUrl
);

/// <summary>
/// Référentiel scientifique véridique pour enrichir les fiches biologiques (US-12, US-57, US-64).
/// </summary>
public static class ScientificSpeciesCatalog
{
    private static readonly Dictionary<string, SpeciesScientificMeta> Entries = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Vulpes vulpes"] = new(
            "Renard roux", "Canidae", BiomeType.ForetTemperee, Season.Automne, 7.5, 25,
            "Forêts tempérées, lisières, bocages et clairières d'Eurasie et d'Amérique du Nord.",
            "Canidé opportuniste doté d'une ouïe directionnelle capable de repérer un rongeur sous 40 cm de neige en s'alignant sur le champ magnétique terrestre.",
            "https://images.unsplash.com/photo-1516934024742-b461fba47600?auto=format&fit=crop&w=800&q=80"),
        ["Panthera leo"] = new(
            "Lion d'Afrique", "Felidae", BiomeType.Savane, Season.Ete, 190.0, 88,
            "Savanes herbeuses et brousses ouvertes d'Afrique subsaharienne.",
            "Seul grand félin véritablement social vivant en troupe organisée ; son rugissement porte jusqu'à 8 kilomètres à travers la savane.",
            "https://images.unsplash.com/photo-1546182990-dffeafbe841d?auto=format&fit=crop&w=800&q=80"),
        ["Haliaeetus leucocephalus"] = new(
            "Pygargue à tête blanche", "Accipitridae", BiomeType.ForetTemperee, Season.Printemps, 5.2, 52,
            "Grands lacs, estuaires et forêts riveraines d'Amérique du Nord.",
            "Rapace pêcheur muni de spicules rugueux sous les serres pour retenir les poissons glissants et de deux fovéas par œil.",
            "https://images.unsplash.com/photo-1522069169874-c58ec4b76be5?auto=format&fit=crop&w=800&q=80"),
        ["Sciurus vulgaris"] = new(
            "Écureuil roux", "Sciuridae", BiomeType.ForetTemperee, Season.Automne, 0.33, 10,
            "Forêts de conifères et de feuillus d'Eurasie.",
            "Rongeur arboricole diurne contribuant à la régénération forestière en disséminant des milliers de graines et cônes enfouis.",
            "https://images.unsplash.com/photo-1507666405895-422eee7d517f?auto=format&fit=crop&w=800&q=80"),
        ["Anas platyrhynchos"] = new(
            "Canard colvert", "Anatidae", BiomeType.EauDouce, Season.Printemps, 1.15, 10,
            "Étangs, lacs, marais et rivières calmes de l'hémisphère Nord.",
            "Anatidé barboteur filtrant l'eau et les sédiments grâce aux fines lamelles cornées bordant son bec.",
            "https://images.unsplash.com/photo-1555852095-64e7428df0fa?auto=format&fit=crop&w=800&q=80"),
        ["Erinaceus europaeus"] = new(
            "Hérisson d'Europe", "Erinaceidae", BiomeType.ZoneUrbaine, Season.Printemps, 0.95, 14,
            "Haies champêtres, jardins périurbains et lisières boisées.",
            "Insectivore nocturne protégé par environ 6 000 piquants de kératine creux érigés par un puissant muscle orbiculaire.",
            "https://images.unsplash.com/photo-1584553421349-3557471bed79?auto=format&fit=crop&w=800&q=80"),
        ["Erithacus rubecula"] = new(
            "Rougegorge familier", "Muscicapidae", BiomeType.ForetTemperee, Season.Hiver, 0.018, 6,
            "Sous-bois humides, haies et parcs arborés d'Europe.",
            "Passereau territorial doté de photorécepteurs rétiniens sensibles à l'inclinaison géomagnétique lors de ses migrations.",
            "https://images.unsplash.com/photo-1522926193341-e9ffd686c60f?auto=format&fit=crop&w=800&q=80"),
        ["Capreolus capreolus"] = new(
            "Chevreuil européen", "Cervidae", BiomeType.ForetTemperee, Season.Printemps, 24.0, 20,
            "Forêts mixtes entrecoupées de clairières et prairies.",
            "Cervidé agile pratiquant la diapause embryonnaire, unique parmi les ongulés artiodactyles.",
            "https://images.unsplash.com/photo-1484406566174-9da000fda645?auto=format&fit=crop&w=800&q=80"),
        ["Meles meles"] = new(
            "Blaireau européen", "Mustelidae", BiomeType.ForetTemperee, Season.Ete, 13.0, 38,
            "Coteaux forestiers et talus meubles propices aux terriers.",
            "Mustélidé fouisseur creusant de vastes réseaux souterrains multigénérationnels appelés blaireautières.",
            "https://images.unsplash.com/photo-1507666405895-422eee7d517f?auto=format&fit=crop&w=800&q=80"),
        ["Alcedo atthis"] = new(
            "Martin-pêcheur d'Europe", "Alcedinidae", BiomeType.EauDouce, Season.Ete, 0.04, 12,
            "Rivières limpides, bras morts et berges escarpées.",
            "Oiseau plongeur dont le profil aérodynamique du bec a inspiré le nez du train à grande vitesse Shinkansen.",
            "https://images.unsplash.com/photo-1522926193341-e9ffd686c60f?auto=format&fit=crop&w=800&q=80"),
        ["Castor fiber"] = new(
            "Castor d'Eurasie", "Castoridae", BiomeType.EauDouce, Season.Automne, 24.0, 22,
            "Rivières lentes, zones humides et ripisylves.",
            "Espèce ingénieure des zones humides dont l'émail incisif orangé est enrichi en fer pour résister à l'abattage du bois.",
            "https://images.unsplash.com/photo-1602491453631-e2a5ad90a131?auto=format&fit=crop&w=800&q=80"),
        ["Lutra lutra"] = new(
            "Loutre d'Europe", "Mustelidae", BiomeType.EauDouce, Season.Printemps, 9.5, 30,
            "Cours d'eau oxygénés, lacs et estuaires poissonneux.",
            "Mustélidé semi-aquatique bio-indicateur doté de vibrisses hydrodynamiques détectant le sillage des poissons en eau trouble.",
            "https://images.unsplash.com/photo-1579380656108-f98e4df8ea62?auto=format&fit=crop&w=800&q=80"),
        ["Salamandra salamandra"] = new(
            "Salamandre tachetée", "Salamandridae", BiomeType.ZoneHumide, Season.Automne, 0.045, 18,
            "Hêtraies humides moussues et ruisseaux forestiers frais.",
            "Urodèle nocturne arborant une livrée aposématique jaune et noire signalant ses alcaloïdes cutanés défensifs.",
            "https://images.unsplash.com/photo-1559253664-ca249d4608c6?auto=format&fit=crop&w=800&q=80"),
        ["Rupicapra rupicapra"] = new(
            "Chamois", "Bovidae", BiomeType.Montagne, Season.Automne, 38.0, 28,
            "Pelouses alpines, éboulis et parois rocheuses d'altitude.",
            "Ongulé rupicole dont les sabots à sole souple et rebords tranchants adhèrent aux dalles calcaires glacées.",
            "https://images.unsplash.com/photo-1484406566174-9da000fda645?auto=format&fit=crop&w=800&q=80"),
        ["Bubo bubo"] = new(
            "Hibou grand-duc", "Strigidae", BiomeType.Montagne, Season.Hiver, 2.8, 44,
            "Falaises rocheuses, gorges sauvages et massifs forestiers.",
            "Plus grand rapace nocturne d'Europe, capable d'un vol silencieux grâce aux franges souples de ses rémiges primaires.",
            "https://images.unsplash.com/photo-1543549790-8b5f4a028cfb?auto=format&fit=crop&w=800&q=80"),
        ["Lynx lynx"] = new(
            "Lynx boréal", "Felidae", BiomeType.Taiga, Season.Hiver, 22.0, 58,
            "Grands massifs forestiers boréaux et montagnards d'Eurasie.",
            "Félin solitaire aux pinceaux auriculaires caractéristiques et aux larges coussinets servant de raquettes sur la neige.",
            "https://images.unsplash.com/photo-1612536057832-2ff7ead58194?auto=format&fit=crop&w=800&q=80"),
        ["Canis lupus"] = new(
            "Loup gris", "Canidae", BiomeType.Taiga, Season.Hiver, 45.0, 72,
            "Taïgas, forêts profondes et steppes d'Eurasie et d'Amérique du Nord.",
            "Superprédateur social régulateur des populations d'ongulés, capable de parcourir plus de 60 km en une seule nuit.",
            "https://images.unsplash.com/photo-1564349683136-77e08dba1ef7?auto=format&fit=crop&w=800&q=80"),
        ["Ursus arctos"] = new(
            "Ours brun", "Ursidae", BiomeType.Montagne, Season.Ete, 260.0, 85,
            "Massifs montagneux, forêts boréales et vallées sauvages.",
            "Grand plantigrade omnivore doté d'une bosse musculaire scapulaire puissante et d'une muqueuse olfactive hors pair.",
            "https://images.unsplash.com/photo-1589656966895-2f33e7653819?auto=format&fit=crop&w=800&q=80"),
        ["Ursus maritimus"] = new(
            "Ours polaire", "Ursidae", BiomeType.Toundra, Season.Hiver, 450.0, 95,
            "Banquise arctique et côtes glacées circumpolaires.",
            "Plus grand carnivore terrestre actuel ; sa fourrure translucide creuse piège la chaleur au-dessus d'un épiderme noir.",
            "https://images.unsplash.com/photo-1589656966895-2f33e7653819?auto=format&fit=crop&w=800&q=80"),
        ["Gulo gulo"] = new(
            "Glouton", "Mustelidae", BiomeType.Toundra, Season.Hiver, 15.0, 68,
            "Taïga nordique et toundra arctique isolée.",
            "Plus grand mustélidé terrestre, doté de molaires carnassières capables de broyer des os gelés.",
            "https://images.unsplash.com/photo-1564349683136-77e08dba1ef7?auto=format&fit=crop&w=800&q=80"),
        ["Panthera uncia"] = new(
            "Panthère des neiges", "Felidae", BiomeType.Montagne, Season.Hiver, 48.0, 78,
            "Crêtes rocheuses de Haute-Asie entre 3 000 et 5 400 m.",
            "Félin d'altitude aux larges cavités nasales réchauffant l'air glacé raréfié et à la longue queue stabilisatrice.",
            "https://images.unsplash.com/photo-1547721064-da6cfb341d50?auto=format&fit=crop&w=800&q=80"),
        ["Ailuropoda melanoleuca"] = new(
            "Panda géant", "Ursidae", BiomeType.Montagne, Season.Printemps, 110.0, 38,
            "Forêts tempérées humides de bambous d'altitude du Sichuan.",
            "Ursidé spécialisé dans le bambou, muni d'un sixième doigt opposable issu de l'allongement de l'os sésamoïde radial.",
            "https://images.unsplash.com/photo-1564349683136-77e08dba1ef7?auto=format&fit=crop&w=800&q=80"),
        ["Lynx pardinus"] = new(
            "Lynx pardelle", "Felidae", BiomeType.Savane, Season.Printemps, 12.5, 52,
            "Maquis méditerranéens et subéraies de la péninsule Ibérique.",
            "Félin le plus rare d'Europe, chasseur hautement spécialisé du lapin de garenne dans la garrigue ibérique.",
            "https://images.unsplash.com/photo-1612536057832-2ff7ead58194?auto=format&fit=crop&w=800&q=80"),
        ["Pongo abelii"] = new(
            "Orang-outan de Sumatra", "Hominidae", BiomeType.ForetTropicale, Season.Ete, 75.0, 55,
            "Canopée des forêts tropicales humides primaires de Sumatra.",
            "Grand singe arboricole façonnant des outils végétaux et transmettant une culture botanique sur plusieurs décennies.",
            "https://images.unsplash.com/photo-1540573133985-87b6da6d54a9?auto=format&fit=crop&w=800&q=80"),
        ["Tursiops truncatus"] = new(
            "Grand dauphin", "Delphinidae", BiomeType.MilieuMarin, Season.Ete, 280.0, 32,
            "Eaux côtières et océaniques tempérées et tropicales.",
            "Cétacé odontocète pratiquant l'écholocalisation haute fréquence et le sommeil unihémisphérique alterné.",
            "https://images.unsplash.com/photo-1607153333879-c1a0c326d9c6?auto=format&fit=crop&w=800&q=80"),
        ["Aptenodytes forsteri"] = new(
            "Manchot empereur", "Spheniscidae", BiomeType.Toundra, Season.Hiver, 32.0, 18,
            "Banquises antarctiques et eaux polaires australes.",
            "Oiseau marin plongeur capable d'atteindre 500 m de profondeur en apnée de 20 minutes dans des eaux à -1,8 °C.",
            "https://images.unsplash.com/photo-1551986782-d0169b3f8fa7?auto=format&fit=crop&w=800&q=80"),
        ["Camelus dromedarius"] = new(
            "Dromadaire", "Camelidae", BiomeType.Desert, Season.Ete, 480.0, 34,
            "Ergs désertiques et steppes arides d'Afrique du Nord et d'Arabie.",
            "Camélidé adapté à l'hyperthermie contrôlée et doté d'érythrocytes ovales résistant aux variations osmotiques extrêmes.",
            "https://images.unsplash.com/photo-1518709268805-4e9042af9f23?auto=format&fit=crop&w=800&q=80"),
    };

    public static SpeciesScientificMeta? Find(string? scientificName) =>
        !string.IsNullOrWhiteSpace(scientificName) && Entries.TryGetValue(scientificName.Trim(), out var meta)
            ? meta
            : null;
}
