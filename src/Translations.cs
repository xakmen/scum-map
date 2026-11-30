using System;
using System.Collections.Generic;

namespace ScumMap;

/// <summary>Ukrainian names for the marker sections and categories, which arrive in English.</summary>
public static class Translations
{
    /// <summary>The Ukrainian name, or the original when there is no translation for it.</summary>
    public static string Of(string english) => Names.TryGetValue(english, out string? name) ? name : english;

    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        // Sections
        ["Buildings"] = "Будівлі",
        ["Bunkers"] = "Бункери",
        ["Construction materials"] = "Будматеріали",
        ["Crops"] = "Врожай",
        ["Loot containers"] = "Контейнери з лутом",
        ["Outposts"] = "Аванпости",
        ["Points of interest"] = "Цікаві місця",
        ["Quests"] = "Квести",
        ["Radiation"] = "Радіація",
        ["Vehicles"] = "Транспорт",
        ["Water sources"] = "Джерела води",
        ["Other"] = "Інше",

        // Bunkers
        ["Abandoned bunkers"] = "Покинуті бункери",
        ["Bunker Hatch Doors"] = "Люки бункерів",
        ["Killboxes"] = "Кілбокси",
        ["Research Facilities"] = "Дослідницькі комплекси",
        ["Secret Bunkers"] = "Секретні бункери",
        ["WW2 bunkers"] = "Бункери Другої світової",

        // Vehicles
        ["Aircraft spawns"] = "Літаки",
        ["Boat spawns"] = "Човни",
        ["Motorbike & bicycle spawns"] = "Мотоцикли й велосипеди",
        ["Paddle spawns"] = "Весла",
        ["RIB spawns"] = "Надувні човни (RIB)",
        ["Vehicle spawns"] = "Автомобілі",
        ["Wheelbarrow spawns"] = "Тачки",

        // No section
        ["Animal feeders"] = "Годівниці для тварин",
        ["ATM"] = "Банкомати",
        ["Big Shipwrecks"] = "Великі затонулі кораблі",
        ["Small Shipwrecks"] = "Малі затонулі кораблі",
        ["Bookshelves"] = "Книжкові полиці",
        ["Caves"] = "Печери",
        ["Underwater Caves"] = "Підводні печери",
        ["Decorative fountains"] = "Декоративні фонтани",
        ["Drill press / Lathe"] = "Свердлильний / токарний верстат",
        ["Fig trees"] = "Інжир",
        ["Olive trees"] = "Оливи",
        ["Fishing spots"] = "Місця для риболовлі",
        ["Sardines"] = "Сардини",
        ["Hunting Camps"] = "Мисливські табори",
        ["Propane Tank"] = "Балони з пропаном",
        ["Red Toolboxes"] = "Червоні ящики з інструментами",
        ["Rose hip / dog rose"] = "Шипшина",
        ["Small Docks"] = "Малі причали",

        // Crops
        ["Apple trees"] = "Яблуні",
        ["Pear trees"] = "Груші",
        ["Cherry trees"] = "Вишні",
        ["Broccoli"] = "Броколі",
        ["Cabbages"] = "Капуста",
        ["Carrots"] = "Морква",
        ["Parsnip"] = "Пастернак",
        ["Corn fields"] = "Кукурудзяні поля",
        ["Cucumbers"] = "Огірки",
        ["Date palms"] = "Фінікові пальми",
        ["Grapevines"] = "Виноград",
        ["Onions"] = "Цибуля",
        ["Potatoes"] = "Картопля",
        ["Strawberries"] = "Полуниця",
        ["Sunflower fields"] = "Соняшникові поля",
        ["Watermelons"] = "Кавуни",

        // Outposts
        ["Armory"] = "Збройова",
        ["Fishing Supplies"] = "Рибальські товари",
        ["General Goods"] = "Крамниця",
        ["Hairdresser"] = "Перукар",
        ["Hospital"] = "Лікарня",
        ["Hunter's Grotto"] = "Мисливська лавка",
        ["Mechanic"] = "Механік",
        ["Saloon"] = "Салун",

        // Buildings
        ["Bars"] = "Бари",
        ["Pubs"] = "Паби",
        ["Restaurants"] = "Ресторани",
        ["Clubs"] = "Клуби",
        ["Car garages"] = "Автогаражі",
        ["Vehicle repair shops"] = "Автомайстерні",
        ["Churches"] = "Церкви",
        ["Food Shop"] = "Продуктові магазини",
        ["Gas stations"] = "Заправки",
        ["Gun Shops"] = "Збройові магазини",
        ["Hunting Shops"] = "Мисливські магазини",
        ["Hunting Towers"] = "Мисливські вежі",
        ["Industrial storage silos"] = "Промислові силоси",
        ["Lighthouses"] = "Маяки",
        ["Log Cabin"] = "Зруби",
        ["Storage shed"] = "Сараї",
        ["Military Hangars"] = "Військові ангари",
        ["Military Warehouses"] = "Військові склади",
        ["Warehouses"] = "Склади",
        ["Mine entrances"] = "Входи в шахти",
        ["Pharmacies"] = "Аптеки",
        ["Police stations"] = "Поліцейські відділки",
        ["Schools"] = "Школи",
        ["Workshops"] = "Майстерні",

        // Construction materials
        ["Bricks"] = "Цегла",
        ["Cement bags"] = "Мішки з цементом",
        ["Gravel bags"] = "Мішки з гравієм",
        ["Logs"] = "Колоди",
        ["Pile of planks"] = "Штабелі дощок",

        // Radiation
        ["Depleted Uranium Crates"] = "Ящики зі збідненим ураном",
        ["Graphite"] = "Графіт",
        ["Hazmat Suit Lockers"] = "Шафки з костюмами хімзахисту",
        ["Radiation Equipment Lockers"] = "Шафки з протирадіаційним спорядженням",

        // Water sources
        ["Fountains"] = "Фонтани",
        ["Hand water pumps"] = "Ручні колонки",
        ["Natural springs"] = "Природні джерела",
        ["Water dispensers"] = "Кулери з водою",
        ["Wells"] = "Колодязі",

        // Points of interest
        ["Krsko POIs"] = "Кршко: цікаві місця",
        ["Novigrad POIs"] = "Новіград: цікаві місця",
        ["Samobor POIs"] = "Самобор: цікаві місця",
        ["Villages"] = "Села",

        // Loot containers
        ["Lockers"] = "Шафки",
        ["Medical Containers"] = "Медичні контейнери",

        // Quests
        ["Phone Booths"] = "Телефонні будки",
        ["Quest Boards"] = "Дошки завдань",
        ["Quest books"] = "Квестові книги",
        ["Quest Mailboxes"] = "Квестові поштові скриньки",
    };
}
