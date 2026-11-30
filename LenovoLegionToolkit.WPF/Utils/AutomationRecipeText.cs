using LenovoLegionToolkit.Lib.Automation;
using LenovoLegionToolkit.WPF.Resources;

namespace LenovoLegionToolkit.WPF.Utils;

/// <summary>The name and description of each ready-made automation (Round F8).</summary>
public static class AutomationRecipeText
{
    public static string Name(AutomationRecipe recipe) => recipe switch
    {
        AutomationRecipe.Travel => Resource.AutomationRecipes_Travel,
        AutomationRecipe.QuietNight => Resource.AutomationRecipes_QuietNight,
        AutomationRecipe.Gaming => Resource.AutomationRecipes_Gaming,
        _ => Resource.AutomationRecipes_BatterySaver,
    };

    public static string Description(AutomationRecipe recipe) => recipe switch
    {
        AutomationRecipe.Travel => Resource.AutomationRecipes_Travel_Description,
        AutomationRecipe.QuietNight => Resource.AutomationRecipes_QuietNight_Description,
        AutomationRecipe.Gaming => Resource.AutomationRecipes_Gaming_Description,
        _ => Resource.AutomationRecipes_BatterySaver_Description,
    };
}
