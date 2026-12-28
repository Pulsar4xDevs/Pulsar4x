using System.IO;
using ImGuiNET;
using Pulsar4X.Client.Interface.Widgets;
using Pulsar4X.Blueprints;
using Pulsar4X.Client.Host;
using Pulsar4X.Modding;

namespace Pulsar4X.Client.ModFileEditing;

public class ModFileEditor : UniquePulsarGuiWindow<ModFileEditor>
{
    private ModInfoUI _modInfoUI = null!;
    private TechBlueprintUI _techBlueprintUI = null!;
    private TechCatBlueprintUI _techCatBlueprintUI = null!;
    private ComponentBluprintUI _componentBluprintUI = null!;
    private CargoTypeBlueprintUI _cargoTypeBlueprintUI = null!;
    private ArmorBlueprintUI _armorBlueprintUI = null!;
    private ProcessedMaterialsUI _processedMaterialsUI = null!;
    private MineralBlueprintUI _mineralsBlueprintUI = null!;
    private ShipDesignBlueprintUI _shipDesignBlueprintUI = null!;

    private ModFileEditor()
    {

    }
    internal static ModFileEditor GetInstance()
    {
        ModFileEditor instance;
        if (!_uiState.WindowManager.UniqueWindows.ContainsKey(typeof(ModFileEditor)))
        {
            instance = new ModFileEditor();
            string? appDataDirectory = PulsarMainWindow.GetAppDataPath();
            string modPath = Path.Combine(appDataDirectory ?? "", PulsarMainWindow.ModsPath, "basemod/modInfo.json");
            var modDataStore = GameLifecycle.LoadModStore(new[] { modPath }, new[] { modPath });
            instance.Refresh(modDataStore);
        }
        else
        {
            instance = (ModFileEditor)_uiState.WindowManager.UniqueWindows[typeof(ModFileEditor)];
        }
        return instance;
    }

    public void Refresh(ModDataStore modDataStore)
    {
        _modInfoUI = new ModInfoUI(modDataStore);
        _techCatBlueprintUI = new TechCatBlueprintUI(modDataStore);
        _techBlueprintUI = new TechBlueprintUI(modDataStore);
        _componentBluprintUI = new ComponentBluprintUI(modDataStore);
        _cargoTypeBlueprintUI = new CargoTypeBlueprintUI(modDataStore);

        _armorBlueprintUI = new ArmorBlueprintUI(modDataStore);
        _processedMaterialsUI = new ProcessedMaterialsUI(modDataStore);
        _mineralsBlueprintUI = new MineralBlueprintUI(modDataStore);
        _shipDesignBlueprintUI = new ShipDesignBlueprintUI(modDataStore);
    }


    internal override void Display()
    {

        if (IsActive)
        {
            using (var w = Window.Scope("Editor", ref IsActive))
            {
                if (w.Visible)
                {
                    _modInfoUI.Display("Mod Info");
                    ImGui.NewLine();
                    _techCatBlueprintUI.Display("Tech Categorys");
                    ImGui.NewLine();
                    _techBlueprintUI.Display("Techs");
                    ImGui.NewLine();
                    _componentBluprintUI.Display("Components");
                    ImGui.NewLine();
                    _cargoTypeBlueprintUI.Display("Cargo Types");
                    ImGui.NewLine();
                    _armorBlueprintUI.Display("Armor");
                    ImGui.NewLine();
                    _processedMaterialsUI.Display("Processed Materials");
                    ImGui.NewLine();
                    _mineralsBlueprintUI.Display("Minerals");
                    ImGui.NewLine();
                    _shipDesignBlueprintUI.Display("Ship Designs");
                    ImGui.NewLine();
                }
            }
        }
    }
}