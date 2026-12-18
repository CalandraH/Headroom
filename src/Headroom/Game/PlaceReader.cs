using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;

namespace Headroom.Game;

/// <summary>Where you are, as a place that can have its own settings.</summary>
/// <param name="Key">"house:" and the house id in hex inside a house or apartment, otherwise "zone:" and the zone id.</param>
/// <param name="Name">For the window, like "Mist, Ward 5, Plot 12 (Phoenix)" or "Limsa Lominsa Lower Decks".</param>
internal readonly record struct PlaceHere(string Key, string Name, bool IsHouse);

/// <summary>
/// Reads the current place. Only reads game memory, never writes it; framework thread only.
/// Where it comes from: the zone is <c>IClientState.TerritoryType</c> (Dalamud), names come from the TerritoryType and
/// World sheets. Inside a house, <c>HousingManager.IsInside()</c> and <c>GetCurrentIndoorHouseId()</c>
/// (FFXIVClientStructs); the id holds world, district, ward, plot and room.
/// </summary>
internal static unsafe class PlaceReader
{
    /// <summary>TerritoryIntendedUse of the rooms of houses and apartments (13 are the housing districts outside).</summary>
    private const uint HousingRoomUse = 14;

    /// <summary>The place you are at, or null while it isn't known yet (a house right after the loading screen).</summary>
    public static PlaceHere? Read(uint territory, IDataManager data)
    {
        if (territory == 0)
            return null;
        var manager = HousingManager.Instance();
        if (manager != null && manager->IndoorTerritory != null && manager->IsInside())
        {
            var id = manager->GetCurrentIndoorHouseId();
            // ClientStructs has no "none" value; a real house always names its district and world.
            if (id.TerritoryTypeId is not (0 or ushort.MaxValue) && id.WorldId is not (0 or ushort.MaxValue))
                return new PlaceHere($"house:{id.Id:X16}", Describe(id, data), true);
        }
        var row = data.GetExcelSheet<TerritoryType>().GetRowOrDefault(territory);
        if (row?.TerritoryIntendedUse.RowId == HousingRoomUse)
            return null;
        return Zone(territory, data);
    }

    /// <summary>The whole zone as the place, whatever house you may be in.</summary>
    public static PlaceHere Zone(uint territory, IDataManager data) => new($"zone:{territory}", ZoneName(territory, data), false);

    public static string ZoneName(uint territory, IDataManager data)
    {
        var name = data.GetExcelSheet<TerritoryType>().GetRowOrDefault(territory)?.PlaceName.ValueNullable?.Name.ExtractText();
        return string.IsNullOrWhiteSpace(name) ? $"Zone {territory}" : name;
    }

    private static string Describe(HouseId id, IDataManager data)
    {
        var district = ZoneName(id.TerritoryTypeId, data);
        var world = data.GetExcelSheet<World>().GetRowOrDefault(id.WorldId)?.Name.ExtractText();
        var where = id.IsApartment
            ? $"{district}, Ward {id.WardIndex + 1}{(id.ApartmentDivision == 1 ? " (Subdivision)" : string.Empty)}, Apartment {id.RoomNumber}"
            : id.IsWorkshop
                ? $"{district}, Ward {id.WardIndex + 1}, Plot {id.PlotIndex + 1}, Workshop"
            : id.RoomNumber > 0
                ? $"{district}, Ward {id.WardIndex + 1}, Plot {id.PlotIndex + 1}, Room {id.RoomNumber}"
                : $"{district}, Ward {id.WardIndex + 1}, Plot {id.PlotIndex + 1}";
        return string.IsNullOrWhiteSpace(world) ? where : $"{where} ({world})";
    }
}
