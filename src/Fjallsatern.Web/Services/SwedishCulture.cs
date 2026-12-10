using System.Globalization;
using Microsoft.Extensions.Localization;
using MudBlazor;

namespace Fjallsatern.Web.Services;

/// <summary>
/// The whole app runs in Swedish, with dates always written yyyy-MM-dd (Mikael's rule), whatever
/// language the visitor's browser or the server is set to.
/// </summary>
public static class SwedishCulture
{
    public static CultureInfo Culture { get; } = Create();

    private static CultureInfo Create()
    {
        var c = (CultureInfo)CultureInfo.GetCultureInfo("sv-SE").Clone();
        c.DateTimeFormat.ShortDatePattern = "yyyy-MM-dd";
        c.DateTimeFormat.DateSeparator = "-";
        return CultureInfo.ReadOnly(c);
    }

    public static void ApplyAsDefault()
    {
        CultureInfo.DefaultThreadCurrentCulture = Culture;
        CultureInfo.DefaultThreadCurrentUICulture = Culture;
        CultureInfo.CurrentCulture = Culture;
        CultureInfo.CurrentUICulture = Culture;
    }
}

/// <summary>Swedish texts for MudBlazor's built-in labels (table pager, filters, date picker and so on).</summary>
public sealed class SwedishMudLocalizer : MudLocalizer
{
    private static readonly Dictionary<string, string> Texts = new()
    {
        ["MudDataGrid_Apply"] = "Använd",
        ["MudDataGrid_Clear"] = "Rensa",
        ["MudDataGrid_AddFilter"] = "Lägg till filter",
        ["MudDataGrid_Cancel"] = "Avbryt",
        ["MudDataGrid_Loading"] = "Laddar…",
        ["MudDataGrid_Save"] = "Spara",
        ["MudDataGrid_HideAll"] = "Dölj alla",
        ["MudDataGrid_ShowAll"] = "Visa alla",
        ["MudDataGrid_Columns"] = "Kolumner",
        ["MudDataGrid_ExpandAllGroups"] = "Fäll ut alla grupper",
        ["MudDataGrid_CollapseAllGroups"] = "Fäll ihop alla grupper",
        ["MudDataGrid_RefreshData"] = "Uppdatera",
        ["MudDataGrid_True"] = "ja",
        ["MudDataGrid_False"] = "nej",
        ["MudDataGrid_Unsort"] = "Ta bort sortering",
        ["MudDataGrid_Filter"] = "Filter",
        ["MudDataGrid_Hide"] = "Dölj",
        ["MudDataGrid_Ungroup"] = "Sluta gruppera",
        ["MudDataGrid_CollapseGroup"] = "Fäll ihop grupp",
        ["MudDataGrid_ExpandGroup"] = "Fäll ut grupp",
        ["MudDataGrid_Group"] = "Gruppera",
        ["MudDataGrid_FilterValue"] = "Filtervärde",
        ["MudDataGrid_Contains"] = "innehåller",
        ["MudDataGrid_NotContains"] = "innehåller inte",
        ["MudDataGrid_Equals"] = "är lika med",
        ["MudDataGrid_NotEquals"] = "är inte lika med",
        ["MudDataGrid_StartsWith"] = "börjar med",
        ["MudDataGrid_EndsWith"] = "slutar med",
        ["MudDataGrid_IsEmpty"] = "är tom",
        ["MudDataGrid_IsNotEmpty"] = "är inte tom",
        ["MudDataGrid_Is"] = "är",
        ["MudDataGrid_IsNot"] = "är inte",
        ["MudDataGrid_IsAnyOf"] = "är någon av",
        ["MudDataGrid_IsAfter"] = "är efter",
        ["MudDataGrid_IsOnOrAfter"] = "är på eller efter",
        ["MudDataGrid_IsBefore"] = "är före",
        ["MudDataGrid_IsOnOrBefore"] = "är på eller före",
        ["MudDataGrid_Column"] = "Kolumn",
        ["MudDataGrid_Operator"] = "Villkor",
        ["MudDataGrid_Value"] = "Värde",
        ["MudDataGrid_MoveDown"] = "Flytta ned",
        ["MudDataGrid_MoveUp"] = "Flytta upp",
        ["MudDataGrid_Sort"] = "Sortera",
        ["MudDataGrid_ClearFilter"] = "Rensa filter",
        ["MudDataGrid_OpenFilters"] = "Öppna filter",
        ["MudDataGrid_ToggleGroupExpansion"] = "Fäll ut/ihop grupp",
        ["MudDataGrid_RemoveFilter"] = "Ta bort filter",
        ["MudDataGrid_SelectRow"] = "Välj rad",
        ["MudDataGrid_SelectAllRows"] = "Välj alla rader",
        ["MudDataGrid_ShowColumnOptions"] = "Kolumnval",
        ["MudDataGrid_ReorderColumn"] = "Flytta kolumn",
        ["MudDataGridPager_RowsPerPage"] = "Rader per sida:",
        ["MudDataGridPager_AllItems"] = "Alla",
        ["MudDataGridPager_InfoFormat"] = "{0}–{1} av {2}",
        ["MudDataGridPager_FirstPage"] = "Första sidan",
        ["MudDataGridPager_PreviousPage"] = "Föregående sida",
        ["MudDataGridPager_NextPage"] = "Nästa sida",
        ["MudDataGridPager_LastPage"] = "Sista sidan",
        ["MudTable_SelectRow"] = "Välj rad",
        ["MudTable_SelectAllRows"] = "Välj alla rader",
        ["MudTable_Loading"] = "Laddar…",
        ["MudTablePager_FirstPage"] = "Första sidan",
        ["MudTablePager_LastPage"] = "Sista sidan",
        ["MudTablePager_NextPage"] = "Nästa sida",
        ["MudTablePager_PreviousPage"] = "Föregående sida",
        ["MudPagination_CurrentPage"] = "Sida {0}, aktuell",
        ["MudPagination_FirstPage"] = "Första sidan",
        ["MudPagination_LastPage"] = "Sista sidan",
        ["MudPagination_NextPage"] = "Nästa sida",
        ["MudPagination_PageIndex"] = "Sida {0}",
        ["MudPagination_PreviousPage"] = "Föregående sida",
        ["MudBaseDatePicker_PrevYear"] = "Föregående år {0}",
        ["MudBaseDatePicker_NextYear"] = "Nästa år {0}",
        ["MudBaseDatePicker_PrevMonth"] = "Föregående månad {0}",
        ["MudBaseDatePicker_NextMonth"] = "Nästa månad {0}",
        ["MudBaseDatePicker_Year"] = "År",
        ["MudBaseDatePicker_Open"] = "Öppna",
        ["MudDateRangePicker_Start"] = "Startdatum",
        ["MudDateRangePicker_End"] = "Slutdatum",
        ["MudTimePicker_Open"] = "Öppna",
        ["MudFormComponent_Required"] = "Obligatoriskt",
        ["MudSelect_SelectAll"] = "Välj alla",
        ["MudAlert_Close"] = "Stäng",
        ["MudChip_Close"] = "Stäng",
        ["MudDialog_Close"] = "Stäng",
        ["MudSnackbar_Close"] = "Stäng",
        ["MudInput_Clear"] = "Rensa",
        ["MudInput_Decrement"] = "Minska",
        ["MudInput_Increment"] = "Öka",
        ["MudNavGroup_ToggleExpand"] = "Fäll ut/ihop {0}",
        ["MudTabs_CloseTab"] = "Stäng flik",
        ["MudTreeView_ExpandItem"] = "Fäll ut",
        ["MudTreeView_CollapseItem"] = "Fäll ihop",
        ["MudFileUpload_DragAndDrop"] = "Dra filer hit eller klicka för att välja",
        ["MudFileUpload_Button"] = "Välj filer",
        ["MudExitPrompt_Title"] = "Lämna sidan?",
        ["MudExitPrompt_Text"] = "Ändringar du har gjort kanske inte sparas.",
        ["MudExitPrompt_Exit"] = "Lämna",
        ["MudExitPrompt_Cancel"] = "Avbryt",
        ["Converter_InvalidNumber"] = "Inte ett giltigt tal",
        ["Converter_InvalidDateTime"] = "Inte ett giltigt datum",
        ["Converter_InvalidBoolean"] = "Inte ett giltigt ja/nej-värde",
    };

    public override LocalizedString this[string key] =>
        Texts.TryGetValue(key, out var text) ? new(key, text) : base[key];
}
